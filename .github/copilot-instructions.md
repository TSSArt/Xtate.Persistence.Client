# Xtate.Persistence.Client Copilot instructions

## Repository at a glance

Xtate.Persistence.Client keeps what the state machines of an Xtate.Core host store on a persistence server, over gRPC. The production project is `src/Xtate.Persistence.Client/Xtate.Persistence.Client.csproj`; tests are in `test/Xtate.Persistence.Client.Test`.

Read [`.agents/AGENTS.md`](../.agents/AGENTS.md) for architecture, hazards and commands. Apply every matching file in [`.github/instructions`](instructions); those rules are more specific than this guide.

## Working approach

1. Decide whether the change belongs to the client, to the server (`Xtate.Persistence.Server`) or to the port in Xtate.Core.
2. Read the rules in the README before changing `RemoteStorage`, `PersistenceConnection` or `PendingRemovals`.
3. Add a focused test and see it run against the real server.
4. Run the narrowest useful test before solution-wide validation.

## Before finishing

Confirm all targets (`net11.0`, `net10.0`, `netstandard2.0` and `net472`), what happens when a request or an answer is lost, the log records and their event ids, generated-file safety, and task-scoped changes.
