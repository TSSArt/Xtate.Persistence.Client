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

namespace Xtate.Persistence.Client;

/// <summary>Where the persistence server is and how this host proves who it is.</summary>
public class PersistenceClientOptions
{
	/// <summary>The address of the server: HTTPS, or HTTP on this machine.</summary>
	public required Uri Url { get; init; }

	/// <summary>
	///     The file that holds the key of this host and nothing else: it is sent as the bearer token.
	///     <see langword="null" />: none is sent, and the server decides whether it needs one.
	/// </summary>
	public string? KeyFile { get; init; }

	/// <summary>
	///     The tenant this host works for: 1 to 128 printable ASCII characters without a space. <see langword="null" />:
	///     none is sent, and the server decides whether it needs one.
	/// </summary>
	public string? TenantId { get; init; }

	/// <summary>
	///     The partition for what this host itself keeps, such as the list of its state machines: 1 to 128
	///     printable ASCII characters without a space, not beginning with <c>sm-</c> as those of state machines do.
	///     Each host needs one of its own that stays the same when it starts again. <see langword="null" />: the
	///     host shares a directory of state machines with other hosts, and what it would keep itself is refused.
	/// </summary>
	public string? HostPartition { get; init; }
}
