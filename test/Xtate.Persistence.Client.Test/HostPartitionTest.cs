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

using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Xtate.Class;
using Xtate.DataModel;
using Xtate.DataTypes;
using Xtate.Interpreter;
using Xtate.IoC;
using Xtate.Logging.Provider;
using Xtate.Persistence.Client.DependencyInjection;
using Xtate.Persistence.DependencyInjection;
using Xtate.Security;
using Xtate.StateMachine;
using Xtate.StateMachineHost;
using Xtate.StateMachineHost.DependencyInjection;

namespace Xtate.Persistence.Client.Test;

/// <summary>A host with nothing but the engine and the persistence server: what it keeps itself is there too.</summary>
[TestClass]
public class HostPartitionTest
{
	private const string Machine = """
								   <scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0" datamodel="null" initial="s">
								     <state id="s">
								       <onentry><log label="entered" /></onentry>
								       <transition event="ping"><log label="ping" /></transition>
								       <transition event="finish" target="fin" />
								       <transition event="error" target="failed" />
								     </state>
								     <final id="fin"><onentry><log label="fin" /></onentry></final>
								     <final id="failed"><onentry><log label="failed" /></onentry></final>
								   </scxml>
								   """;

	private static readonly SessionId Root = SessionId.FromString("root");

	/// <summary>A new process, on this machine or another one, finds its state machines on the server.</summary>
	[TestMethod]
	[Timeout(30000)]
	[DataRow(false)]
	[DataRow(true)]
	public async Task HostStartsAgain_ItsStateMachineGoesOn(bool isOnDemand)
	{
		await using var server = await TestServer.Start();
		var options = new PersistenceClientOptions { Url = server.Url, HostPartition = "one" };
		var log = new HostLog();

		await using (var container = CreateEngine(options, log, isOnDemand))
		{
			await StartHost(container);
			await (await container.GetRequiredService<IStateMachineScopeManager>()).Start(new ScxmlStringStateMachine(Machine) { SessionId = Root }, SecurityContext.FullAccess);
			await log.WaitForWaiting();
			await Suspend(container);
		}

		Assert.IsGreaterThan(lowerBound: 0L, await server.Count("storage where partition = 'one'"));
		Assert.IsGreaterThan(lowerBound: 0L, await server.Count("storage where partition = 'sm-root'"));

		await using (var container = CreateEngine(options, log, isOnDemand))
		{
			await StartHost(container);
			await Send(container, "ping");
			await log.WaitForLabel("ping");
			await Send(container, "finish");
			await log.WaitForLabel("fin");
			await Suspend(container);
		}

		Assert.AreEqual(expected: "entered, ping, fin", log.Labels);
		Assert.AreEqual(expected: 0L, await server.Count("storage where partition = 'sm-root'"));
	}

	[TestMethod]
	[Timeout(30000)]
	public async Task TwoHosts_KeepWhatIsTheirsApart()
	{
		await using var server = await TestServer.Start();
		await using var first = Connect(server, hostPartition: "one");
		await using var second = Connect(server, hostPartition: "two");

		foreach (var host in new[] { first, second })
		{
			await using var storage = await (await host.Get<IStorageProvider>()).GetTransactionalStorage(partition: "host", section: null, key: "ctx");
			Assert.IsTrue(storage.Get([1]).IsEmpty);
			storage.Set([1], [1]);
			await storage.CheckPoint(0);
		}

		await (await first.Get<IStorageProvider>()).RemoveAllTransactionalStorage(partition: null, section: null);
		Assert.AreEqual(expected: 0L, await server.Count("storage where partition = 'one'"));
		Assert.AreEqual(expected: 1L, await server.Count("storage where partition = 'two'"));
	}

	/// <summary>The exception names the partition: an application that allows only those of state machines is found by it.</summary>
	[TestMethod]
	[Timeout(30000)]
	public async Task ServerDoesNotAllowThePartitionOfTheHost_TheExceptionNamesIt()
	{
		await using var server = await TestServer.Start(refused: "one");
		await using var host = Connect(server, hostPartition: "one");
		var provider = await host.Get<IStorageProvider>();

		var locked = await Assert.ThrowsExactlyAsync<StorageLockedException>(() => provider.GetTransactionalStorage(partition: "host", section: null, key: "ctx").AsTask());
		Assert.Contains(substring: "the partition one:", locked.Message);
	}

	[TestMethod]
	[DataRow(null, null)]
	[DataRow(null, "host")]
	[DataRow(null, "sm-")]
	[DataRow("one", "sm-")]
	[DataRow("one", "one")]
	[DataRow("one", "another")]
	public async Task PartitionOfNoStateMachineAndNotOfTheHost_IsRefused(string? hostPartition, string? partition)
	{
		await using var host = Connect(server: null, hostPartition);
		var provider = await host.Get<IStorageProvider>();

		await Assert.ThrowsExactlyAsync<NotSupportedException>(() => provider.GetTransactionalStorage(partition, section: null, key: "ctx").AsTask());
		await Assert.ThrowsExactlyAsync<NotSupportedException>(() => provider.RemoveTransactionalStorage(partition, section: null, key: "ctx").AsTask());
		await Assert.ThrowsExactlyAsync<NotSupportedException>(() => provider.RemoveAllTransactionalStorage(partition, section: null).AsTask());
	}

	[TestMethod]
	[DataRow("")]
	[DataRow("on e")]
	[DataRow("sm-root")]
	[DataRow("\u00fc")]
	public async Task WrongPartitionOfTheHost_IsRefused(string hostPartition)
	{
		await using var host = Connect(server: null, hostPartition);

		var exception = await Assert.ThrowsAsync<Exception>(() => host.Get<IStorageProvider>());
		Assert.IsInstanceOfType<InvalidOperationException>(exception.GetBaseException());
	}

	private static TestHost Connect(TestServer? server, string? hostPartition) =>
		new(new PersistenceClientOptions { Url = server?.Url ?? new Uri("http://127.0.0.1/"), HostPartition = hostPartition }, new ShiftedClock());

	private static Container CreateEngine(PersistenceClientOptions options, HostLog log, bool isOnDemand)
	{
		return isOnDemand ? Container.Create<StateMachineProcessorModule, OnDemandPersistenceModule>(AddServices) : Container.Create<StateMachineProcessorModule, PersistenceModule>(AddServices);

		void AddServices(IServiceCollection services)
		{
			services.AddConstant(options);
			services.AddConstant<IPersistenceOptions>(new StableState());
			services.AddConstant<ILogController>(log);
			services.AddConstant<ILogProvider>(log);
			services.AddModule<PersistenceClientModule>();
		}
	}

	private static async Task StartHost(Container container) => await (await container.GetRequiredService<IPersistedStateMachineHost>()).Start();

	private static async Task Suspend(Container container) => await (await container.GetRequiredService<IPersistedStateMachineHost>()).Suspend();

	private static async Task Send(Container container, string name) =>
		await (await container.GetRequiredService<IStateMachineDispatcher>()).Dispatch(Root, new IncomingEvent(new EventEntity(name)) { Type = EventType.External }, CancellationToken.None);

	private sealed class StableState : IPersistenceOptions
	{
	#region Interface IPersistenceOptions

		public PersistenceLevel PersistenceLevel => PersistenceLevel.StableState;

	#endregion
	}
}
