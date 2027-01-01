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
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Xtate.Logging;

namespace Xtate.Persistence.Client.Test;

/// <summary>What the client keeps of a storage on the persistence server when answers are lost and other hosts write.</summary>
[TestClass]
public class RemoteStorageTest
{
	private const string Partition = "sm-root";

	private const string WriteCall = "POST /xtate.persistence.Persistence/Write";

	private readonly ShiftedClock _clock = new();

	[TestMethod]
	[Timeout(30000)]
	[DataRow(false)]
	[DataRow(true)]
	public async Task AnswerIsLost_TheNextCheckPointFollows(bool isFirst)
	{
		await using var server = await TestServer.Start();
		await using var host = Connect(server);

		await using (var storage = await Open(host))
		{
			if (!isFirst)
			{
				Set(storage, key: 1, value: 1);
				await storage.CheckPoint(0);
			}

			Set(storage, key: 1, value: 2);
			Set(storage, key: 2, value: 3);
			await FailCheckPointAfterItIsDone(host, storage);

			Set(storage, key: 2, value: 4);
			await storage.CheckPoint(0);

			Set(storage, key: 3, value: 5);
			await storage.CheckPoint(0);
		}

		await using var opened = await Open(host);
		CollectionAssert.AreEqual(new[] { 2, 4, 5 }, new[] { Get(opened, key: 1), Get(opened, key: 2), Get(opened, key: 3) });
	}

	[TestMethod]
	[Timeout(30000)]
	public async Task RemovedPairsAndEmptyValues_AreNotThereWhenItIsOpenedAgain()
	{
		await using var server = await TestServer.Start();
		await using var host = Connect(server);

		await using (var storage = await Open(host))
		{
			storage.Set([1, 1], [1]);
			storage.Set([1, 2], [1]);
			storage.Set([2], [1]);
			storage.Set([3], [1]);
			storage.Set([4], [1]);
			await storage.CheckPoint(0);

			storage.RemoveAll([1]);
			storage.Set([1, 2], [2]);
			storage.Remove([2]);
			storage.Set([3], []);
			await storage.CheckPoint(0);
		}

		await using var opened = await Open(host);
		Assert.IsTrue(opened.Get([1, 1]).IsEmpty);
		Assert.AreEqual(expected: 2, opened.Get([1, 2]).Span[0]);
		Assert.IsTrue(opened.Get([2]).IsEmpty);
		Assert.IsTrue(opened.Get([3]).IsEmpty);
		Assert.AreEqual(expected: 1, opened.Get([4]).Span[0]);
		Assert.AreEqual(expected: 2, await server.Count("pair"));
	}

	[TestMethod]
	[Timeout(30000)]
	public async Task Shrink_KeepsTheCurrentData_AndTheStorageGoesOn()
	{
		await using var server = await TestServer.Start();
		await using var host = Connect(server);

		await using (var storage = await Open(host))
		{
			for (var i = 1; i <= 5; i++)
			{
				Set(storage, key: 1, i);
				await storage.CheckPoint(0);
				await storage.Shrink();
				Assert.AreEqual(i, Get(storage, key: 1));
			}

			Set(storage, key: 2, value: 6);
			await storage.Shrink();
			await storage.CheckPoint(0);
		}

		await using var opened = await Open(host);
		CollectionAssert.AreEqual(new[] { 5, 6 }, new[] { Get(opened, key: 1), Get(opened, key: 2) });
	}

	/// <summary>What is more than a buffer is sent ahead, and counts only with the check point.</summary>
	[TestMethod]
	[Timeout(30000)]
	public async Task ManyChanges_AreThereAfterTheCheckPoint_AndNoneOfThemBefore()
	{
		await using var server = await TestServer.Start();
		await using var host = Connect(server);

		await using (var storage = await Open(host))
		{
			SetMany(storage, value: 1);
			await storage.CheckPoint(0);
			SetMany(storage, value: 2);
		}

		await using (var opened = await Open(host))
		{
			Assert.AreEqual(expected: 1, Get(opened, key: 200));
			SetMany(opened, value: 3);
			await opened.CheckPoint(0);
		}

		await using var openedAgain = await Open(host);
		CollectionAssert.AreEqual(new[] { 3, 3 }, new[] { Get(openedAgain, key: 1), Get(openedAgain, key: 200) });
		Assert.IsFalse(host.Log.Records.Any(static record => record.EventId is 35001 or 35201), message: "Nothing was sent anew.");
	}

	[TestMethod]
	[Timeout(30000)]
	public async Task ConnectionBreaksWhileChangesAreSentAhead_TheCheckPointSendsThemAll()
	{
		await using var server = await TestServer.Start();
		await using var host = Connect(server);

		await using (var storage = await Open(host))
		{
			SetMany(storage, value: 1);
			host.Link.Break();
			host.Link.Restore();
			Set(storage, key: 201, value: 2);
			await storage.CheckPoint(0);
		}

		await using var opened = await Open(host);
		CollectionAssert.AreEqual(new[] { 1, 1, 2 }, new[] { Get(opened, key: 1), Get(opened, key: 200), Get(opened, key: 201) });
	}

	[TestMethod]
	[Timeout(30000)]
	public async Task SomebodyElseWrote_TheStorageIsLocked()
	{
		await using var server = await TestServer.Start();
		await using var host = Connect(server);
		await using var storage = await Open(host);
		await using var other = await Open(host);

		Set(other, key: 1, value: 1);
		await other.CheckPoint(0);
		Set(storage, key: 1, value: 2);

		var locked = await Assert.ThrowsExactlyAsync<StorageLockedException>(() => storage.CheckPoint(0).AsTask());
		Assert.IsNull(locked.HostUri);
		Assert.AreEqual(Level.Warning, Assert.ContainsSingle(host.Log.Records.Where(static record => record.EventId == 35202)).Level);
	}

	[TestMethod]
	[Timeout(30000)]
	[DataRow(true)]
	[DataRow(false)]
	public async Task ServerIsAwayWhenAMachineEnds_WhatItKeptIsRemovedLater(bool isOpenedBefore)
	{
		await using var server = await TestServer.Start();
		await using var host = Connect(server);
		var provider = await host.Get<IStorageProvider>();

		await using (var storage = await Open(host))
		{
			Set(storage, key: 1, value: 1);
			await storage.CheckPoint(0);
		}

		host.Link.Break();
		var removing = provider.RemoveAllTransactionalStorage(Partition, section: null).AsTask();
		await host.Log.WaitForRecord(35001);
		_clock.Advance(TimeSpan.FromSeconds(10));
		await removing;
		Assert.AreEqual(Level.Warning, Assert.ContainsSingle(host.Log.Records.Where(static record => record.EventId == 35101)).Level);
		Assert.AreEqual(expected: 1, await server.Count("pair"));

		host.Link.Restore();

		if (isOpenedBefore)
		{
			await using var opened = await Open(host);
			Assert.IsTrue(opened.Get([1]).IsEmpty);
		}
		else
		{
			_clock.Advance(TimeSpan.FromSeconds(10));
		}

		await host.Log.WaitForRecord(35102);
		Assert.AreEqual(expected: 0, await server.Count("pair"));
	}

	/// <summary>
	///     The removal of the partition would take the section, and that of the section what is written there from now
	///     on.
	/// </summary>
	[TestMethod]
	[Timeout(30000)]
	[DataRow(null)]
	[DataRow("child")]
	public async Task RemovalIsPostponed_ItIsFinishedBeforeAStorageItIsAboutIsOpened(string? removed)
	{
		await using var server = await TestServer.Start();
		await using var host = Connect(server);
		var provider = await host.Get<IStorageProvider>();

		await using (var storage = await provider.GetTransactionalStorage(Partition, section: "child", key: "ctx"))
		{
			Set(storage, key: 1, value: 1);
			await storage.CheckPoint(0);
		}

		host.Link.Break();
		var removing = provider.RemoveAllTransactionalStorage(Partition, removed).AsTask();
		await host.Log.WaitForRecord(35001);
		_clock.Advance(TimeSpan.FromSeconds(10));
		await removing;
		host.Link.Restore();

		await using (var another = await provider.GetTransactionalStorage(Partition, section: "another", key: "ctx"))
		{
			Assert.IsTrue(another.Get([1]).IsEmpty);
		}

		Assert.AreEqual(removed is null ? 0 : 1, await server.Count("pair"));

		await using var opened = await provider.GetTransactionalStorage(Partition, section: "child", key: "ctx");
		Assert.IsTrue(opened.Get([1]).IsEmpty);
	}

	private TestHost Connect(TestServer server) => new(new PersistenceClientOptions { Url = server.Url }, _clock);

	private static async Task<ITransactionalStorage> Open(TestHost host) => await (await host.Get<IStorageProvider>()).GetTransactionalStorage(Partition, section: null, key: "ctx");

	/// <summary>The write is carried out, its answer is lost, and then the servers are away for too long.</summary>
	private async Task FailCheckPointAfterItIsDone(TestHost host, ITransactionalStorage storage)
	{
		host.Link.LoseAnswer(WriteCall, thenBreak: true);

		var writing = storage.CheckPoint(0).AsTask();

		await host.Log.WaitForRecord(35001);
		_clock.Advance(TimeSpan.FromSeconds(10));
		await Assert.ThrowsExactlyAsync<PersistenceException>(() => writing);

		host.Link.Restore();
	}

	/// <summary>200 pairs of 1 KiB, the last one with the key 200.</summary>
	private static void SetMany(ITransactionalStorage storage, byte value)
	{
		var content = new byte[1024];
		content[0] = value;

		for (byte key = 1; key <= 200; key++)
		{
			storage.Set([key], content);
		}
	}

	private static void Set(ITransactionalStorage storage, byte key, int value) => storage.Set([key], [(byte)value]);

	private static int Get(ITransactionalStorage storage, byte key) => storage.Get([key]).Span[0];
}
