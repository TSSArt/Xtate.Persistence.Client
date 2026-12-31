---
applyTo: "test/**/*.cs"
---

# Test source instructions

## Test style

- Use MSTest attributes and the assertion style already used by nearby tests.
- Keep tests focused, deterministic, independent, and safe under parallel execution.
- Take the server from `TestServer`: each has a port and a schema of its own and drops it.
- Break the network with `HostLink`, and move the time with `ShiftedClock`. Never wait for time: wait for a record of `HostLog`.

## Coverage

- Cover the lost request, the lost answer, and the server that is away for too long.
- Assert what a storage has when it is opened again, and the log records with their event ids as applicable.

## Verification

- Run the narrowest matching test on one framework first, then both frameworks.
