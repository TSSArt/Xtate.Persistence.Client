# Xtate.Persistence.Client

[![NuGet](https://img.shields.io/nuget/v/Xtate.Persistence.Client.svg)](https://www.nuget.org/packages/Xtate.Persistence.Client)
[![CodeQL](https://github.com/TSSArt/Xtate.Persistence.Client/actions/workflows/codeql.yml/badge.svg)](https://github.com/TSSArt/Xtate.Persistence.Client/actions/workflows/codeql.yml)
[![License: AGPL-3.0-or-later](https://img.shields.io/badge/license-AGPL--3.0--or--later-blue.svg)](LICENSE)

What it does: keeps what the state machines of a host store on a persistence server, an application with the library
[Xtate.Persistence.Server](https://github.com/TSSArt/Xtate.Persistence.Server). It implements the port `IStorageProvider` of
[Xtate.Core](https://www.nuget.org/packages/Xtate.Core/) over gRPC.

## Installation

```shell
dotnet add package Xtate.Persistence.Client
```

The library targets `net11.0`, `net10.0`, `netstandard2.0` and `net472`, as Xtate.Core does. The older two have limits:

| Target | Limit |
| --- | --- |
| `net472` | HTTP/2 comes from WinHTTP: Windows 11 or Windows Server 2022 is needed, and the server must be HTTPS, also on the same machine. Otherwise the start of the host fails |
| `netstandard2.0` | For .NET 8 and .NET 9, not for .NET Framework before 4.7.2, which has no HTTP/2 here. Changes are not sent ahead of their check point, since a connection has a limited number of streams and .NET Standard cannot ask for another one |

```csharp
services.AddConstant(new PersistenceClientOptions { Url = …, KeyFile = …, HostPartition = "host-1" });
services.AddModule<PersistenceClientModule>();	// before the persistence module
services.AddModule<OnDemandPersistenceModule>();	// or PersistenceModule
```

| Option | Meaning |
| --- | --- |
| `Url` | The server: HTTPS, or HTTP on the same machine (not on .NET Framework), without user, query and fragment |
| `KeyFile` | Optional: a file that holds the key of this host and nothing else, sent as the bearer token in the `Authorization` header |
| `TenantId` | Optional: the tenant of this host, sent in the header `tenant-id`; 1 to 128 printable ASCII characters without a space |
| `HostPartition` | The partition for what the host itself keeps; 1 to 128 printable ASCII characters without a space, not beginning with `sm-`. See below when a host needs it |

**The server decides whether it needs the key and the tenant.** What is not set is not sent; what is set and wrong, such as an empty key file, fails
the start of the host. The key never goes through a proxy or a redirect, and is in no log record and no exception.

## Partitions

- **A tree of state machines** is a partition: `sm-` and the session id of its root. What the root keeps is in the partition itself, and
  each state machine it invokes, directly or not, has a section with its own session id.
- **What the host itself keeps**, such as the list of its state machines, is in the partition `HostPartition`. A host that runs on its own needs the
  option: without it the start fails. Each host needs a name of its own that stays the same when it starts again, since by it a
  new process finds its state machines. **Never run two hosts with
  one name at the same time**, not even while a new version replaces the old one: the second one resumes the state machines of the first, and whichever
  writes later is locked out (`StorageLockedException`). The old process has to be gone first.
- **Without `HostPartition`** what the host itself would keep is refused with `NotSupportedException`. That is right for hosts that share a directory of
  state machines and a scheduler (`IStateMachineDirectory`, `ISuspendedEventScheduler`): they keep nothing of their own.

The server has to allow the host its `HostPartition` too, in its event `OnPartition`; otherwise the start fails with a
`StorageLockedException` that names the partition. The service `Xtate.StateMachinePersistence` allows only trees.

## How a storage works

- **Open:** all pairs of the storage are read into memory. Reads never leave the process after that.
- **Change:** a change counts in memory at once, and is put into the list of changes of the next check point.
- **Full buffer:** each 64 KiB of changes is sent ahead, except on `netstandard2.0`. The server writes none of it before the commit.
- **Check point:** the rest and the commit are sent; the call returns after the commit of the database. A check point without changes sends nothing.
- **`Shrink`** makes only the memory of the client smaller. The server keeps the current pairs and nothing older.

## Who is responsible for what

| Object | Responsibility |
| --- | --- |
| `RemoteStorage` | The pairs of one storage and the changes since its last check point |
| `CheckPointUpload` | Sends the changes of one attempt, ahead of the check point too |
| `PersistenceConnection` | The channel, the key and the tenant, the repeated attempts and what a refusal means for the engine |
| `PersistenceAttempt` | How long one attempt may take |
| `PendingRemovals` | The removals the server did not get yet |
| `RemoteStorageProvider` | The port of the engine, and which partition of the server is meant |

## Rules

- **An attempt** may go 5 seconds without progress, and a second more per MiB. After a failure that may pass the next one begins a second later;
  none begins after about 10 seconds, then `PersistenceException`. The engine then stops the tree and resumes it from what is stored.
- **A lost answer:** each attempt of a check point has an id of its own and names every one it may follow, so it does not matter which of
  them the server wrote.
- **`StorageLockedException`:** the server does not let this host use the partition, as a rule because another host has the tree (with its address
  when it is known), or somebody else wrote. It is not repeated.
- **A removal that fails** is repeated every 10 seconds while the process lives, and is finished before a storage it is about
  is opened. It is lost when the process ends first (record 35101 has the partition and the section), and when the server refuses it, because it does not take
  this host for the one that has the tree any more (35103). The rows of an invoked state machine then go with those of its root, and those of a root stay until a
  new one starts with the same session.

## Contract

`src/Xtate.Persistence.Client/Protos/persistence.proto` is a copy: the file is edited in Xtate.Persistence.Server. In the main repository `dotnet msbuild Bundle.proj`
copies it, and `verify.ps1` compares the two.

## Event ids

The log records of this project use the event ids 35000–35999: `PersistenceConnection` 35001–35099, `PendingRemovals` 35101–35199,
`RemoteStorage` 35201–35299.

## Tests

`test/Xtate.Persistence.Client.Test` runs against the real server with a PostgreSQL schema of the test, over a link that loses requests and
answers, and with the engine. `XTXDB_PERSISTENCE_MIGRATOR` and `XTXDB_PERSISTENCE_RUNTIME` hold the connection strings of a user that may create
a schema and of a restricted one; without them `XTXDB_IDENTITY_MIGRATOR` and `XTXDB_IDENTITY_RUNTIME` are used. Without either pair these
tests are inconclusive, which is not a pass. On `net472`, where the server does not run, only the tests of the options, the handler and the time of an
attempt are there.
