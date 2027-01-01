// Copyright © 2019-2026 Sergii Artemenko
// 
// This file is part of the Xtate project. <https://xtate.net/>
// 
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU Affero General Public License as published
// by the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.
// 
// This program is distributed in the hope that it will be useful,
// but WITHOUT ANY WARRANTY; without even the implied warranty of
// MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
// GNU Affero General Public License for more details.
// 
// You should have received a copy of the GNU Affero General Public License
// along with this program.  If not, see <https://www.gnu.org/licenses/>.

using Google.Protobuf;
using Grpc.Core;
using Xtate.IoC;
using Xtate.Logging;
using Xtate.Persistence.Client.Internal;
using Xtate.Persistence.Protocol;
using Xtate.Persistence.Services;

namespace Xtate.Persistence.Client.Services;

/// <summary>
///     A storage of a state machine on the persistence server. All its pairs are read when it is opened, and from then on
///     it is read from memory only. The changes are collected; a full buffer of them is sent ahead, and a check point
///     sends the rest and has the server write them all.
///     <para>
///         A check point that got no answer may be written or not. So every attempt has an id of its own, and the next
///         one names all of them: the server writes when its last check point is one of these. Any other one means that
///         somebody else wrote.
///     </para>
/// </summary>
/// <param name="id">The partition of the tree, the section of an invoked state machine, and the key of the storage.</param>
[InstantiatedByIoC]
internal sealed class RemoteStorage(StorageId id) : ITransactionalStorage, IAsyncInitialization
{
	private const int SentAnewEventId = 35201;

	private const int LockedEventId = 35202;

	private readonly List<Change> _changes = [];

	/// <summary>The size of the data <see cref="_storage" /> was created with: it is not in its log.</summary>
	private int _baselineSize;

	/// <summary>
	///     The check points the storage on the server may have now: the last known one, empty when nothing was ever
	///     written, and the attempts without an answer.
	/// </summary>
	private List<ByteString> _possibleCheckPoints = [];

	/// <summary>How many of the changes the upload has.</summary>
	private int _sentCount;

	private InMemoryStorage _storage = null!;

	private int _unsentSize;

	private CheckPointUpload? _upload;

	public required PersistenceConnection Connection { private get; [SetByIoC] init; }

	public required ILogger<RemoteStorage> Logger { private get; [SetByIoC] init; }

#region Interface IAsyncDisposable

	public ValueTask DisposeAsync()
	{
		Dispose();

		return default;
	}

#endregion

#region Interface IAsyncInitialization

	public async ValueTask InitializeAsync() => _storage = await Connection.Ask(operation: @"Read", id.Partition, Read).ConfigureAwait(false);

#endregion

#region Interface IDisposable

	public void Dispose()
	{
		DropUpload();
		_storage?.Dispose();
	}

#endregion

#region Interface IStorage

	/// <remarks>The memory is valid until the next <see cref="Shrink" />, which gives it back: read it before.</remarks>
	public ReadOnlyMemory<byte> Get(ReadOnlySpan<byte> key) => _storage.Get(key);

	public void Set(ReadOnlySpan<byte> key, ReadOnlySpan<byte> value)
	{
		_storage.Set(key, value);
		Add(new Change { Set = new Pair { Name = ByteString.CopyFrom(key), Value = ByteString.CopyFrom(value) } });
	}

	/// <remarks>An empty value is none: the server removes the pair.</remarks>
	public void Remove(ReadOnlySpan<byte> key) => Set(key, []);

	public void RemoveAll(ReadOnlySpan<byte> prefix)
	{
		_storage.RemoveAll(prefix);
		Add(new Change { RemoveAll = ByteString.CopyFrom(prefix) });
	}

#endregion

#region Interface ITransactionalStorage

	public async ValueTask CheckPoint(int level)
	{
		if (_changes.Count == 0)
		{
			return;
		}

		try
		{
			_possibleCheckPoints = [await Connection.Ask(operation: @"Write", id.Partition, Write).ConfigureAwait(false)];
		}
		catch (StorageLockedException ex)
		{
			await Logger.Write(
							Level.Warning, LockedEventId,
							$@"Storage may not be written by this host any more: nothing is written. Partition: [{id.Partition:@partition}], Section: [{id.Section:@section}], Key: [{id.Key:@key}].",
							ex)
						.ConfigureAwait(false);

			throw;
		}

		_changes.Clear();
	}

	/// <remarks>
	///     The server keeps no overwritten and removed values, only the memory of this object does. It is rebuilt when
	///     they take at least as many bytes as the current data.
	/// </remarks>
	public ValueTask Shrink()
	{
		var dataSize = _storage.GetDataSize();
		var garbage = _baselineSize + _storage.GetTransactionLogSize() - dataSize;

		if (garbage > 0 && garbage >= dataSize)
		{
			var data = new byte[dataSize];
			_storage.WriteDataToSpan(data);
			_storage.Dispose();
			_storage = new InMemoryStorage(data);
			_baselineSize = dataSize;
		}

		return default;
	}

#endregion

	private void Add(Change change)
	{
		_changes.Add(change);
		_unsentSize += change.CalculateSize();

		// After a failure everything is sent anew at the check point.
		if (PersistenceConnection.CanSendAhead && _unsentSize >= CheckPointUpload.PartSize && _upload is not { HasFailed: true })
		{
			SendChanges();
		}
	}

	private void SendChanges()
	{
		_upload ??= new CheckPointUpload(Connection, id);
		_upload.Send(_changes.GetRange(_sentCount, _changes.Count - _sentCount));
		_sentCount = _changes.Count;
		_unsentSize = 0;
	}

	private void DropUpload()
	{
		_upload?.Dispose();
		_upload = null;
		_sentCount = 0;
	}

	/// <returns>The id of the check point that is written.</returns>
	private async Task<ByteString> Write(PersistenceAttempt attempt)
	{
		if (_upload is { HasFailed: true })
		{
			DropUpload();

			await Logger.Write(
							Level.Debug, SentAnewEventId,
							$@"Changes that were sent ahead did not stay: they are sent anew. Partition: [{id.Partition:@partition}], Section: [{id.Section:@section}], Key: [{id.Key:@key}].")
						.ConfigureAwait(false);
		}

		SendChanges();

		var checkPoint = ByteString.CopyFrom(Guid.NewGuid().ToByteArray());
		var after = _possibleCheckPoints.ToArray();

		// From here on it may be written, whatever is heard of it.
		_possibleCheckPoints.Add(checkPoint);

		try
		{
			await _upload!.Commit(checkPoint, after, attempt).ConfigureAwait(false);
		}
		finally
		{
			DropUpload();
		}

		return checkPoint;
	}

	private async Task<InMemoryStorage> Read(PersistenceAttempt attempt)
	{
		using var call = Connection.Client.Read(id, Connection.Call(attempt.Token));
		var storage = new InMemoryStorage(writeOnly: false);

		try
		{
			var isFirst = true;

			await foreach (var part in call.ResponseStream.ReadAllAsync(attempt.Token).ConfigureAwait(false))
			{
				attempt.Progress();

				if (isFirst)
				{
					_possibleCheckPoints = [part.CheckPoint];
					isFirst = false;
				}

				foreach (var pair in part.Pairs)
				{
					storage.Set(pair.Name.Span, pair.Value.Span);
				}
			}

			return storage;
		}
		catch
		{
			storage.Dispose();

			throw;
		}
	}
}
