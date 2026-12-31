---
applyTo: "src/**/*.cs"
---

# C# source instructions

## Style and compatibility

- Follow `.editorconfig`: tabs, nullable annotations, analyzer rules, using order, and existing naming conventions.
- Match the AGPL header and current style in adjacent source files.
- Preserve both target frameworks: use no API that only .NET 11 has.
- Preserve `ValueTask` and `ConfigureAwait(false)` patterns.

## Architecture

- Use Xtate.IoC modules and existing injection attributes. Prefer `required` init properties to constructor injection.
- Keep the channel, the key and the repetition in `PersistenceConnection`, the pairs in `RemoteStorage`, and the partitions in `RemoteStorageProvider`.
- A check point is written as a whole or not at all. An attempt without an answer may have been written: the next one names it.
- Log a repetition, a refusal and a postponed or lost removal, each with an event id of its own. Never log the key, or a name or a value of a pair.

## Generated and dependency files

- Keep dependency versions in `Directory.Packages.props` and omit versions from `PackageReference` items.
- Do not edit generated build-property files or build output.

## Verification

- Add focused tests for behavior changes, including error paths when relevant.
- Build both targets.
