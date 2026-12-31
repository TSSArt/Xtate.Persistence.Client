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
using System.Threading;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Xtate.Persistence.Client.Internal;

namespace Xtate.Persistence.Client.Test;

[TestClass]
public class PersistenceAttemptTest
{
	private readonly ShiftedClock _clock = new();

	[TestMethod]
	[Timeout(30000)]
	public void Progress_BeginsTheTimeAnew()
	{
		using var attempt = new PersistenceAttempt(_clock, CancellationToken.None);

		// Two hours from each progress: the second advance is within them only because the time began anew.
		attempt.Progress(nextSize: 7200L * 1024 * 1024);
		_clock.Advance(TimeSpan.FromHours(1));
		Assert.IsFalse(attempt.IsTimeOver);

		attempt.Progress(nextSize: 7200L * 1024 * 1024);
		_clock.Advance(TimeSpan.FromHours(1.5));
		Assert.IsFalse(attempt.IsTimeOver);

		_clock.Advance(TimeSpan.FromHours(1));
		attempt.Token.WaitHandle.WaitOne();
		Assert.IsTrue(attempt.IsTimeOver);
	}

	[TestMethod]
	public void ApplicationIsGone_TheAttemptEnds_AndItsTimeIsNotOver()
	{
		using var disposed = new CancellationTokenSource();
		using var attempt = new PersistenceAttempt(_clock, disposed.Token);

		disposed.Cancel();

		Assert.IsTrue(attempt.Token.IsCancellationRequested);
		Assert.IsFalse(attempt.IsTimeOver);
	}
}
