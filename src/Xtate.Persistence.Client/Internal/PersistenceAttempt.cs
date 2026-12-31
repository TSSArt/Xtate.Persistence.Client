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

namespace Xtate.Persistence.Client.Internal;

/// <summary>One attempt to have the server do something. It fails when nothing happens for a few seconds.</summary>
internal sealed class PersistenceAttempt : IDisposable
{
	/// <summary>How long the server has for an answer, or for the next part of it.</summary>
	private static readonly TimeSpan PartTime = TimeSpan.FromSeconds(5);

	/// <summary>The slowest transfer that is waited for.</summary>
	private const double BytesPerSecond = 1024 * 1024;

	private readonly CancellationTokenSource _cancellation;

	private readonly CancellationTokenSource _limit;

	public PersistenceAttempt(TimeProvider timeProvider, CancellationToken disposedToken)
	{
		_limit = new CancellationTokenSource(PartTime, timeProvider);
		_cancellation = CancellationTokenSource.CreateLinkedTokenSource(_limit.Token, disposedToken);
	}

	/// <summary>Cancelled when the time is over or the application is gone.</summary>
	public CancellationToken Token => _cancellation.Token;

	public bool IsTimeOver => _limit.IsCancellationRequested;

#region Interface IDisposable

	public void Dispose()
	{
		_cancellation.Dispose();
		_limit.Dispose();
	}

#endregion

	/// <summary>Something arrived or was sent: the time begins anew.</summary>
	/// <param name="nextSize">How many bytes have to be sent or written until the next progress; they get more time.</param>
	public void Progress(long nextSize = 0) => _limit.CancelAfter(PartTime + TimeSpan.FromSeconds(nextSize / BytesPerSecond));
}
