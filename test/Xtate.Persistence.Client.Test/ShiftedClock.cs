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

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Xtate.Persistence.Client.Test;

/// <summary>
///     The clock of the system, which the test may move forward: the timers that would have fired meanwhile fire at once.
///     So nothing waits for the test, and the test waits for no long time.
/// </summary>
internal sealed class ShiftedClock : TimeProvider
{
	private readonly HashSet<ShiftedTimer> _timers = [];

	private TimeSpan _shift;

	public override long TimestampFrequency => TimeSpan.TicksPerSecond;

	public override DateTimeOffset GetUtcNow()
	{
		lock (_timers)
		{
			return System.GetUtcNow() + _shift;
		}
	}

	public override long GetTimestamp()
	{
		lock (_timers)
		{
			return System.GetElapsedTime(startingTimestamp: 0).Ticks + _shift.Ticks;
		}
	}

	public void Advance(TimeSpan time)
	{
		lock (_timers)
		{
			_shift += time;

			foreach (var timer in _timers)
			{
				timer.Restart();
			}
		}
	}

	public override ITimer CreateTimer(TimerCallback callback,
									   object? state,
									   TimeSpan dueTime,
									   TimeSpan period)
	{
		var timer = new ShiftedTimer(this, callback, state);
		timer.Change(dueTime, period);

		return timer;
	}

	private sealed class ShiftedTimer : ITimer
	{
		private readonly ShiftedClock _clock;

		private readonly ITimer _timer;

		private long? _dueAt;

		private TimeSpan _period;

		public ShiftedTimer(ShiftedClock clock, TimerCallback callback, object? state)
		{
			_clock = clock;
			_timer = System.CreateTimer(
				_ =>
				{
					Fired();
					callback(state);
				}, state: null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
		}

	#region Interface IAsyncDisposable

		public ValueTask DisposeAsync()
		{
			Dispose();

			return default;
		}

	#endregion

	#region Interface IDisposable

		public void Dispose()
		{
			lock (_clock._timers)
			{
				_clock._timers.Remove(this);
			}

			_timer.Dispose();
		}

	#endregion

	#region Interface ITimer

		public bool Change(TimeSpan dueTime, TimeSpan period)
		{
			lock (_clock._timers)
			{
				_clock._timers.Add(this);
				_dueAt = dueTime == Timeout.InfiniteTimeSpan ? null : _clock.GetTimestamp() + dueTime.Ticks;
				_period = period;

				return _timer.Change(dueTime, period);
			}
		}

	#endregion

		public void Restart()
		{
			if (_dueAt is { } dueAt)
			{
				_timer.Change(TimeSpan.FromTicks(Math.Max(val1: 0, dueAt - _clock.GetTimestamp())), _period);
			}
		}

		private void Fired()
		{
			lock (_clock._timers)
			{
				_dueAt = _period == Timeout.InfiniteTimeSpan ? null : _clock.GetTimestamp() + _period.Ticks;
			}
		}
	}
}
