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
using Xtate.Persistence.Protocol;

namespace Xtate.Persistence.Client.Internal;

/// <summary>
///     A check point on its way to the server. Its changes are sent while the state machine still makes them; without the
///     commit the server writes nothing, so it may be dropped at any time.
/// </summary>
internal sealed class CheckPointUpload : IDisposable
{
	/// <summary>About how much one part has.</summary>
	public const int PartSize = 64 * 1024;

	private readonly AsyncClientStreamingCall<WritePart, Done> _call;

	private PersistenceAttempt? _attempt;

	private Task _sending;

	/// <summary>The size of the changes, sent or still on their way.</summary>
	private long _size;

	public CheckPointUpload(PersistenceConnection connection, StorageId storage)
	{
		_call = connection.Client.Write(connection.Call(connection.DisposedToken));
		_sending = _call.RequestStream.WriteAsync(new WritePart { Start = storage });
	}

	/// <summary>Nothing more can be sent: the check point has to be sent anew.</summary>
	public bool HasFailed => _sending.IsFaulted || _sending.IsCanceled || _call.ResponseAsync.IsCompleted;

#region Interface IDisposable

	public void Dispose()
	{
		_call.Dispose();

		// Nobody waits for what is dropped: its failure is no news.
		_sending.ContinueWith(static task => task.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
		_call.ResponseAsync.ContinueWith(static task => task.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
	}

#endregion

	/// <summary>Sends changes after those before them. Nobody waits: a failure is met by the <see cref="Commit" />.</summary>
	public void Send(IEnumerable<Change> changes)
	{
		var part = new Changes();
		var size = 0;

		foreach (var change in changes)
		{
			part.Items.Add(change);
			size += change.CalculateSize();

			if (size >= PartSize)
			{
				Send(part, size);
				part = new Changes();
				size = 0;
			}
		}

		if (size > 0)
		{
			Send(part, size);
		}
	}

	/// <summary>Has the server write what was sent. Returns when it is durable.</summary>
	/// <param name="checkPoint">The id of the check point.</param>
	/// <param name="after">The check points it may follow.</param>
	/// <param name="attempt">Limits the time.</param>
	public async Task Commit(Guid checkPoint, IEnumerable<Guid> after, PersistenceAttempt attempt)
	{
		_attempt = attempt;
		attempt.Progress(_size);

		// The call lives longer than an attempt while it is sent ahead; from now on it ends with this one.
		await using var registration = attempt.Token.Register(_call.Dispose).ConfigureAwait(false);

		try
		{
			_sending = SendAfter(_sending, new WritePart { Commit = new Commit { CheckPoint = ToBytes(checkPoint), After = { after.Select(ToBytes) } } });

			await _sending.ConfigureAwait(false);
			await _call.RequestStream.CompleteAsync().ConfigureAwait(false);
			await _call.ResponseAsync.ConfigureAwait(false);
		}
		catch (Exception ex) when (ex is not RpcException && !attempt.Token.IsCancellationRequested)
		{
			// The server ended the call while something was sent: its status says why.
			await _call.ResponseAsync.ConfigureAwait(false);

			throw;
		}
	}

	/// <summary>An empty one: nothing was ever written.</summary>
	private static ByteString ToBytes(Guid checkPoint) => checkPoint == Guid.Empty ? ByteString.Empty : ByteString.CopyFrom(checkPoint.ToByteArray(bigEndian: true));

	private void Send(Changes part, int size)
	{
		_size += size;
		_sending = SendAfter(_sending, new WritePart { Changes = part });
	}

	private async Task SendAfter(Task before, WritePart part)
	{
		await before.ConfigureAwait(false);
		await _call.RequestStream.WriteAsync(part).ConfigureAwait(false);

		_attempt?.Progress(_size);
	}
}
