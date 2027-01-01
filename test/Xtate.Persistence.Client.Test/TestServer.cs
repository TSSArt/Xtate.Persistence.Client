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
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;
using Xtate.Persistence.Server;

namespace Xtate.Persistence.Client.Test;

/// <summary>
///     The real persistence server on a free port of this machine: everybody may use everything, unless the test says
///     otherwise. Its tables are in a schema of their own, <c>xc_&lt;random&gt;</c>, which is dropped on disposal.
///     The connection strings of a user that may create a schema and of a restricted one are read from
///     <c>XTXDB_PERSISTENCE_MIGRATOR</c> and <c>XTXDB_PERSISTENCE_RUNTIME</c> or from <c>XTXDB_IDENTITY_MIGRATOR</c>
///     and <c>XTXDB_IDENTITY_RUNTIME</c>; from the user or the process environment. Without a pair the test is
///     inconclusive.
/// </summary>
internal sealed class TestServer : IAsyncDisposable
{
	private readonly NpgsqlDataSource _migrator;

	private readonly NpgsqlDataSource _runtime;

	private readonly string _schema = "xc_" + Guid.NewGuid().ToString("N")[..12];

	private WebApplication? _app;

	private TestServer(string migrator, string runtime)
	{
		_migrator = DataSource(migrator);
		_runtime = DataSource(runtime);
	}

	public Uri Url => new(_app!.Urls.Single());

#region Interface IAsyncDisposable

	public async ValueTask DisposeAsync()
	{
		if (_app is not null)
		{
			await _app.StopAsync();
			await _app.DisposeAsync();
		}

		await Execute($"drop schema if exists {_schema} cascade");
		await _runtime.DisposeAsync();
		await _migrator.DisposeAsync();
	}

#endregion

	/// <param name="refused">The one partition nobody may use.</param>
	public static async Task<TestServer> Start(string? refused = null)
	{
		var migrator = Variable("MIGRATOR");
		var runtime = Variable("RUNTIME");

		if (string.IsNullOrEmpty(migrator) || string.IsNullOrEmpty(runtime))
		{
			Assert.Inconclusive("Needs a provisioned database: set XTXDB_PERSISTENCE_MIGRATOR and XTXDB_PERSISTENCE_RUNTIME to the connection strings of its migrator and runtime roles.");
		}

		var server = new TestServer(migrator, runtime);

		try
		{
			await server.Execute($"create schema {server._schema}");
			await new PersistenceDatabase(NullLogger<PersistenceDatabase>.Instance).Migrate(server._migrator, new NpgsqlConnectionStringBuilder(runtime).Username!, CancellationToken.None);
			await server.Run(refused);

			return server;
		}
		catch
		{
			await server.DisposeAsync();

			throw;
		}
	}

	/// <summary>The number of rows a condition or a whole table has.</summary>
	/// <param name="rows">The table, and the condition when there is one.</param>
	public async Task<long> Count(string rows)
	{
		await using var command = _migrator.CreateCommand($"select count(*) from {rows}");

		return (long)(await command.ExecuteScalarAsync())!;
	}

	private async Task Run(string? refused)
	{
		var builder = WebApplication.CreateBuilder();
		builder.WebHost.ConfigureKestrel(static options => options.Listen(IPAddress.Loopback, port: 0, static endpoint => endpoint.Protocols = HttpProtocols.Http2));
		builder.Logging.ClearProviders();
		builder.Services.AddSingleton(_runtime);
		builder.Services.AddPersistenceServer(events =>
											  {
												  events.OnBearer = static context =>
																	{
																		context.Accept(host: "test", tenantId: null);

																		return Task.CompletedTask;
																	};
												  events.OnPartition = context =>
																	   {
																		   if (context.Partition == refused)
																		   {
																			   context.Refuse();
																		   }
																		   else
																		   {
																			   context.Allow();
																		   }

																		   return Task.CompletedTask;
																	   };
											  });

		_app = builder.Build();
		_app.MapPersistenceServer();
		await _app.StartAsync();
	}

	private async Task Execute(string sql)
	{
		await using var command = _migrator.CreateCommand(sql);
		await command.ExecuteNonQueryAsync();
	}

	private NpgsqlDataSource DataSource(string connectionString) => NpgsqlDataSource.Create(new NpgsqlConnectionStringBuilder(connectionString) { SearchPath = _schema });

	private static string? Variable(string role) => Read("XTXDB_PERSISTENCE_" + role) ?? Read("XTXDB_IDENTITY_" + role);

	/// <remarks>
	///     The user environment comes first: a process has the variables of the time when the program that runs the tests,
	///     such as Visual Studio, was started.
	/// </remarks>
	private static string? Read(string name) => Environment.GetEnvironmentVariable(name, EnvironmentVariableTarget.User) ?? Environment.GetEnvironmentVariable(name);
}
