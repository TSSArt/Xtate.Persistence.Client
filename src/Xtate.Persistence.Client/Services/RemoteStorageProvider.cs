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

using Xtate.IoC;
using Xtate.Persistence.Client.Internal;
using Xtate.Persistence.Protocol;

namespace Xtate.Persistence.Client.Services;

/// <summary>
///     Keeps what the state machines store on the persistence server. What the host itself stores goes to the partition the
///     options name for it; without one it is refused: hosts that do not say who they are would share it.
/// </summary>
[InstantiatedByIoC]
internal sealed class RemoteStorageProvider : IStorageProvider
{
	/// <summary>The partition of a tree of state machines is this and the session of its root.</summary>
	private const string StateMachinePrefix = @"sm-";

	/// <summary>The partition the engine asks for when the host itself stores something.</summary>
	private const string EngineHostPartition = @"host";

	private readonly string? _hostPartition;

	/// <summary>A wrong partition of the host fails its start.</summary>
	public required PersistenceClientOptions Options
	{
		[SetByIoC]
		init
		{
			if (value.HostPartition is { } hostPartition && (!PersistenceConnection.IsName(hostPartition) || hostPartition.StartsWith(StateMachinePrefix, StringComparison.Ordinal)))
			{
				throw new InvalidOperationException(Res.Format(Resources.Exception_HostPartitionIsNotValid, PersistenceConnection.MaxNameLength, StateMachinePrefix));
			}

			_hostPartition = value.HostPartition;
		}
	}

	public required PersistenceConnection Connection { private get; [SetByIoC] init; }

	public required PendingRemovals Removals { private get; [SetByIoC] init; }

	public required Func<StorageId, ValueTask<RemoteStorage>> StorageFactory { private get; [SetByIoC] init; }

#region Interface IStorageProvider

	public async ValueTask<ITransactionalStorage> GetTransactionalStorage(string? partition, string? section, string key)
	{
		partition = PartitionOnServer(partition);

		await Removals.Finish(partition, section).ConfigureAwait(false);

		var id = new StorageId { Partition = partition, Key = key };

		if (section is not null)
		{
			id.Section = section;
		}

		return await StorageFactory(id).ConfigureAwait(false);
	}

	public async ValueTask RemoveTransactionalStorage(string? partition, string? section, string key)
	{
		partition = PartitionOnServer(partition);

		var request = new RemoveRequest { Partition = partition, Key = key };

		if (section is not null)
		{
			request.Section = section;
		}

		await Connection.Ask(operation: @"Remove", partition, async attempt => await Connection.Client.RemoveAsync(request, Connection.Call(attempt.Token)).ConfigureAwait(false)).ConfigureAwait(false);
	}

	public ValueTask RemoveAllTransactionalStorage(string? partition, string? section) => Removals.Remove(PartitionOnServer(partition), section);

#endregion

	/// <exception cref="NotSupportedException">It is of no state machine, and the options name none for the host.</exception>
	private string PartitionOnServer(string? partition) =>
		partition switch
		{
			null or EngineHostPartition when _hostPartition is not null                                                                      => _hostPartition,
			not null when partition.Length > StateMachinePrefix.Length && partition.StartsWith(StateMachinePrefix, StringComparison.Ordinal) => partition,
			_                                                                                                                                => throw new NotSupportedException(Res.Format(Resources.Exception_PartitionIsNotKept, partition))
		};
}
