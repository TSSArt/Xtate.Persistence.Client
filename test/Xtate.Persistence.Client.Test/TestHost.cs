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
using System.Net.Http;
using System.Threading.Tasks;
using Xtate.IoC;
using Xtate.Logging;
using Xtate.Logging.DependencyInjection;
using Xtate.Logging.Provider;
using Xtate.Persistence.Client.DependencyInjection;

namespace Xtate.Persistence.Client.Test;

/// <summary>What a host has of the client, without an engine: the test itself uses the storages.</summary>
internal sealed class TestHost : IAsyncDisposable
{
	private readonly Container _container;

	public TestHost(PersistenceClientOptions options, ShiftedClock clock)
	{
		_container = Container.Create<LoggingModule>(services =>
													 {
														 services.AddConstant(options);
														 services.AddConstant<HttpMessageHandler>(Link);
														 services.AddConstant<TimeProvider>(clock);
														 services.AddConstant<ILogProvider>(Log);
														 services.AddModule<PersistenceClientModule>();
													 });
	}

	public HostLink Link { get; } = new(new SocketsHttpHandler());

	public HostLog Log { get; } = new();

#region Interface IAsyncDisposable

	public async ValueTask DisposeAsync()
	{
		await _container.DisposeAsync();
		Link.Dispose();
	}

#endregion

	public async Task<T> Get<T>() where T : notnull => await _container.GetRequiredService<T>();
}
