# Implementation Plan — Execution variable value capture

**Branch**: `agent/codex/6647-execution-variable-capture`
**Assignment**: [#6647](https://github.com/elsa-workflows/elsa-foundation/issues/6647)
**Specification**: [spec 1253](spec.md)
**Decision**: [ADR 0100](../../docs/adr/0100-kernel-execution-variable-value-capture.md)

## Technical context

Extend the published variable declaration, Native model, shipped Actor Foundation relational checkpoints,
and Kernel retained HTTP API. SQLite and PostgreSQL use the same capture contract. Workbench supplies
protocol and restart acceptance. The old executable shape and hash remain valid with capture off.

## Constitution check

The runtime reads executable material only (§E2.6.2). Host capture policy can narrow history without
breaking executable load or the assignment (§E2.6.1). Captures use the fenced checkpoint transaction.
The tenant-scoped kernel read and resource permissions remain authoritative. Tests cover each new
boundary and a real published workflow. No Studio authoring UI or new storage driver is required for
the first HTTP slice.

## Design

1. Persist one root declaration's choice through draft and publication, with the old hash unchanged when off.
2. Resolve and record only writes to that declaration. Submit its ordered assignment descriptors and bounded JSON to
   the same durable turn. Use relational occurrence and payload records under the run's retained history key.
3. Read metadata without payloads. Write a metadata-only read audit inside the payload read transaction and return
   the value only after commit. Expiry and whole-value erasure delete payload rows while preserving occurrences.
4. Qualify through normal publishing, runtime and retained HTTP routes. Keep declared terminal output independent.

[Research](research.md) · [Data model](data-model.md) · [HTTP contract](contracts/assignment-capture.md) · [Validation](quickstart.md)
