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
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Xtate.IoC;
using Xtate.Logging.DependencyInjection;
using Xtate.Persistence.Client.DependencyInjection;
using Xtate.Persistence.Client.Internal;

namespace Xtate.Persistence.Client.Test;

/// <summary>What a host says about itself to the persistence server: only what its options name.</summary>
[TestClass]
public class PersistenceConnectionTest
{
	private string _keyFile = null!;

	[TestInitialize]
	public void Initialize() => _keyFile = Path.GetTempFileName();

	[TestCleanup]
	public void Cleanup() => File.Delete(_keyFile);

	[TestMethod]
	[DataRow(false, null, "")]
	[DataRow(true, null, "authorization=Bearer key")]
	[DataRow(false, "one", "tenant-id=one")]
	[DataRow(true, "one", "authorization=Bearer key, tenant-id=one")]
	public async Task KeyAndTenant_AreSentWhenTheyAreNamed(bool hasKey, string? tenantId, string expected) =>
		Assert.AreEqual(expected, await HeadersOf(key: "key", hasKey, tenantId));

	[TestMethod]
	[DataRow("", null)]
	[DataRow("a b", null)]
	[DataRow("key", "")]
	[DataRow("key", "on e")]
	[DataRow("key", "\u00fc")]
	public async Task WrongKeyOrTenant_IsRefused(string key, string? tenantId)
	{
		var exception = await Assert.ThrowsAsync<Exception>(() => HeadersOf(key, hasKey: true, tenantId));

		Assert.IsInstanceOfType<InvalidOperationException>(exception.GetBaseException());
	}

	[TestMethod]
	[DataRow(128, true)]
	[DataRow(129, false)]
	public async Task LongTenant_IsRefused(int length, bool isGood)
	{
		var headers = HeadersOf(key: "key", hasKey: false, new string(c: 't', length));

		if (isGood)
		{
			await headers;
		}
		else
		{
			await Assert.ThrowsAsync<Exception>(() => headers);
		}
	}

	private async Task<string> HeadersOf(string key, bool hasKey, string? tenantId)
	{
		await File.WriteAllTextAsync(_keyFile, key);

		await using var container = Container.Create<LoggingModule>(services =>
																				  {
																					  services.AddConstant(
																						  new PersistenceClientOptions { Url = new Uri("http://127.0.0.1/"), KeyFile = hasKey ? _keyFile : null, TenantId = tenantId });
																					  services.AddConstant(TimeProvider.System);
																					  services.AddModule<PersistenceClientModule>();
																				  });

		var connection = await container.GetRequiredService<PersistenceConnection>();
		var client = connection.Client;

		// The container initializes a shared object each time somebody gets it.
		await container.GetRequiredService<PersistenceConnection>();
		Assert.AreSame(client, connection.Client);

		return string.Join(separator: ", ", connection.Call(CancellationToken.None).Headers!.Select(static header => header.Key + "=" + header.Value));
	}
}
