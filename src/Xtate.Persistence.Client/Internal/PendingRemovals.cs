// Copyright © 2019-2027 Sergii Artemenko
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

using Xtate.Logging;
using Xtate.Persistence.Protocol;

namespace Xtate.Persistence.Client.Internal;

/// <summary>
///     Removes what ended state machines kept. When the server is away, the state machine has ended all the same: the
///     removal is repeated while the application lives, and is finished before a storage it is about is opened.
/// </summary>
[InstantiatedByIoC]
internal sealed class PendingRemovals
{
	private const int RemovalPostponedEventId = 35101;

	private const int RemovedAtLastEventId = 35102;

	private const int RemovalRefusedEventId = 35103;

	private static readonly TimeSpan RepeatDelay = TimeSpan.FromSeconds(10);

	private readonly HashSet<(string Partition, string? Section)> _pending = [];

	/// <summary>Held while a removal is repeated: nobody opens the storage meanwhile.</summary>
	private readonly SemaphoreSlim _turn = new(initialCount: 1);

	/// <summary>Guarded by the lock of <see cref="_pending" />, as the set is.</summary>
	private bool _isRepeating;

	public required PersistenceConnection Connection { private get; [SetByIoC] init; }

	public required TimeProvider TimeProvider { private get; [SetByIoC] init; }

	public required ILogger<PendingRemovals> Logger { private get; [SetByIoC] init; }

	/// <summary>
	///     Removes all of the section, or of the partition when there is none, now or as soon as the server answers.
	/// </summary>
	/// <exception cref="StorageLockedException">Another host has the state machine.</exception>
	public async ValueTask Remove(string partition, string? section)
	{
		try
		{
			await Send(partition, section).ConfigureAwait(false);
		}
		catch (PersistenceException ex) when (ex is not StorageLockedException && PersistenceConnection.MayPass(ex.InnerException))
		{
			bool isRepeating;

			lock (_pending)
			{
				_pending.Add((partition, section));
				isRepeating = _isRepeating;
				_isRepeating = true;
			}

			await Logger.Write(
							Level.Warning, RemovalPostponedEventId,
							$@"What an ended state machine kept is not removed yet: that is tried again while the application runs, and stays undone when it stops before. Partition: [{partition:@partition}], Section: [{section:@section}].",
							ex)
						.ConfigureAwait(false);

			if (!isRepeating)
			{
				_ = Repeat();
			}
		}
	}

	/// <summary>Finishes the removals of earlier state machines that are about the section, or its whole partition.</summary>
	/// <exception cref="PersistenceException">It cannot be finished now.</exception>
	public async ValueTask Finish(string partition, string? section)
	{
		if (PendingFor(partition, section).Length == 0)
		{
			return;
		}

		await _turn.WaitAsync(Connection.DisposedToken).ConfigureAwait(false);

		try
		{
			foreach (var pending in PendingFor(partition, section))
			{
				await Send(pending.Partition, pending.Section).ConfigureAwait(false);
				await Done(pending.Partition, pending.Section).ConfigureAwait(false);
			}
		}
		finally
		{
			_turn.Release();
		}
	}

	private async Task Repeat()
	{
		try
		{
			while (true)
			{
				await Task.Delay(RepeatDelay, TimeProvider, Connection.DisposedToken).ConfigureAwait(false);

				(string Partition, string? Section)[] pending;

				lock (_pending)
				{
					pending = [.. _pending];
				}

				foreach (var (partition, section) in pending)
				{
					try
					{
						await Finish(partition, section).ConfigureAwait(false);
					}
					catch (StorageLockedException ex)
					{
						Forget(partition, section);

						await Logger.Write(
										Level.Warning, RemovalRefusedEventId,
										$@"What an ended state machine kept is not removed: this host has no state machine with its session any more. Unless another host has one, it stays until a new root starts with the session. Partition: [{partition:@partition}], Section: [{section:@section}].",
										ex)
									.ConfigureAwait(false);
					}
					catch (PersistenceException)
					{
						// The next time: it is said already that it is not done.
						break;
					}
				}

				lock (_pending)
				{
					if (_pending.Count == 0)
					{
						_isRepeating = false;

						return;
					}
				}
			}
		}
		catch (OperationCanceledException)
		{
			// The application is gone.
		}
	}

	private async ValueTask Done(string partition, string? section)
	{
		Forget(partition, section);

		await Logger.Write(Level.Info, RemovedAtLastEventId, $@"What an ended state machine kept is removed at last. Partition: [{partition:@partition}], Section: [{section:@section}].")
					.ConfigureAwait(false);
	}

	/// <summary>The removals that would take what the section keeps from now on: its own, and that of the partition.</summary>
	private (string Partition, string? Section)[] PendingFor(string partition, string? section)
	{
		lock (_pending)
		{
			return [.. _pending.Where(pending => pending.Partition == partition && (pending.Section is null || pending.Section == section))];
		}
	}

	private void Forget(string partition, string? section)
	{
		lock (_pending)
		{
			_pending.Remove((partition, section));
		}
	}

	private async ValueTask Send(string partition, string? section)
	{
		var request = new RemoveRequest { Partition = partition };

		if (section is not null)
		{
			request.Section = section;
		}

		await Connection.Ask(
							operation: @"Remove", partition, async attempt => await Connection.Client.RemoveAsync(request, Connection.Call(attempt.Token)).ConfigureAwait(false))
						.ConfigureAwait(false);
	}
}
