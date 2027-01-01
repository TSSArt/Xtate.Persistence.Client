# Xtate.Persistence.Client repository guide

Use this guide as the first source of repository context. The options, the partitions and the rules are in the [README](../README.md).

## Project purpose

Xtate.Persistence.Client keeps what the state machines of an Xtate.Core host store on a persistence server.

| Path | Purpose |
| --- | --- |
| `src/Xtate.Persistence.Client/Xtate.Persistence.Client.csproj` | Library and NuGet package |
| `test/Xtate.Persistence.Client.Test/Xtate.Persistence.Client.Test.csproj` | MSTest tests against the real server |
| `Xtate.Persistence.Client.sln` | Repository solution |

The library targets `net11.0`, `net10.0`, `netstandard2.0`, and `net472`. Tests target `net11.0`, `net10.0`, and, unless `SkipNetFrameworkTests=true`, `net472`
with the tests that need no server. The HTTP handler differs by target: `PersistenceConnection.CreateHandler`.

## Architecture

- `DependencyInjection/PersistenceClientModule.cs` is the composition root. An application adds it before the persistence module of Xtate.Core.
- `Services/RemoteStorageProvider.cs` is the port `IStorageProvider` and decides which partition of the server is meant.
- `Services/RemoteStorage.cs` is one storage: its pairs in memory, and the changes since its last check point.
- `Internal` holds the connection, one attempt, the upload of a check point, and the removals the server did not get yet.

The library depends on Xtate.Core and gRPC only, never on the server: the two share the contract. The tests use the server.
Public are the module and its options. Everything else is internal.

## Code conventions and hazards

- Follow `.editorconfig`: tabs, nullable annotations, analyzer rules, and existing naming/style.
- Preserve `ValueTask`-based APIs and required `ConfigureAwait(false)` calls.
- Use Xtate.IoC modules, `[InstantiatedByIoC]` and `[SetByIoC]`.
- Fail closed: a wrong option fails the start of the host, and a partition the options do not name is refused.
- Never log the key, or a name or a value of a pair.
- `Protos/persistence.proto` is the same as the file in Xtate.Persistence.Server: change both together.
- An event id is a named constant from the range of its class in the README.
- Treat `Directory.Build.props` and `Global.Packages.props` as generated; keep package versions in `Directory.Packages.props`.
- Ignore `bin`, `obj`, `TestResults`, and IDE metadata.

Path-specific rules in `.github/instructions` take precedence for matching files.

## Build and test

```powershell
dotnet restore
dotnet build Xtate.Persistence.Client.sln
dotnet test Xtate.Persistence.Client.sln
```

The tests of the storages need the two connection strings of the README; without them they are inconclusive, which is not a pass.

## Change checklist

1. Decide whether the change belongs to the client, to the server or to the port in Xtate.Core.
2. Add a focused test, also for a lost request and a lost answer.
3. Build all targets and test those the tests have.
4. Keep generated files and unrelated existing work untouched.
5. Update the README when an option, a rule or an event id changes.
