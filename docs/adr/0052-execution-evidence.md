---
status: proposed
date: 2026-08-05
decision_context: Runtime Execution Evidence domain grill approved by Sipke
---

# Execution Evidence records committed facts that tests can assert on

One record for Execution Evidence. It replaces the eleven ADRs 0052–0062; each section names the
record it came from.

**This describes intent, not shipped behavior.** `Elsa.Workflows.ExecutionEvidence` is a single
project with an in-memory store only: no sessions, no `.Core` or `.Api` split, no durable provider.
It also captures through `IRuntimeCheckpointCommitEnricher`, a seam of the engine that
[ADR 0099](0099-clean-slate-execution-kernel.md) replaces and that nothing on `main` calls, so a
running host records nothing. ADR 0099 parks the program: on the kernel, checkpoint-atomic capture maps
to journal entries in the turn's commit. Read "checkpoint" below in that sense when the program resumes.

## Context

Automated tests must be able to treat both the presence and the absence of evidence as meaningful,
without coupling to runtime implementation mechanics. Publishing before commit exposes work that is
later rolled back; best-effort publishing after commit silently omits work that did commit; a wait
timeout proves only that nothing was observed in time.

End-state contract: the
[Runtime Execution Evidence PRD](https://github.com/elsa-workflows/elsa-foundation/blob/78ada525487368fbbedbf25f1e3fa4016330ea29/docs/plans/runtime-execution-evidence-prd.md).
The recording seam was tried on the former engine
([prototype findings](https://github.com/elsa-workflows/elsa-foundation/blob/78ada525487368fbbedbf25f1e3fa4016330ea29/docs/reports/runtime-execution-evidence-seam-prototype.md)).

## Decisions

### Recording and delivery (was 0052)

- The complete evidence intent is recorded atomically with the runtime checkpoint that makes its facts
  true. An evidence-owned post-commit handler materializes it into the query store at least once; the
  query row need not share the checkpoint's physical transaction.
- For a workflow in an evidence session, failing to prepare or record required evidence fails the
  checkpoint. There is no best-effort canonical mode. After commit, a delivery failure does not roll
  back workflow state: delivery retries, and the session stays incomplete until the record is available
  or an integrity failure is declared.
- Each record has a stable evidence identifier and a workflow-local sequence number. Materialization is
  idempotent by identifier; a duplicate delivery is never a second occurrence.
- A non-durable in-memory implementation may lose committed evidence on process failure. It still
  publishes only committed evidence with stable identities and sequences, and discloses that crash loss
  prevents completeness claims across the failure.

### Session scope (was 0053)

- Two gates: the host enables the module, and a caller opens an evidence session and associates workflow
  execution with its `EvidenceSessionId`. An enabled host does not capture unscoped workflows.
- The association propagates through scheduler work, stimuli, child dispatch and resume. Losing it is an
  observable continuity failure, not a new session.
- `EvidenceSessionId` is the primary isolation boundary of storage and query. A test system's `TestRunId`
  is external correlation metadata, never the identity.
- Session creation, closure, authorization, retention and quota policy are module responsibilities.

### Kind catalog (was 0054 and 0061)

- Every record has a common envelope with a stable string kind and a schema version. The `.Core` module
  owns the baseline kinds as typed contracts.
- Optional modules register more typed kinds by referencing the contracts module, declaring kind, schema
  version, payload contract and capture metadata. Unregistered ad hoc dictionary payloads are rejected,
  duplicate or conflicting registrations are validated at startup, and CLR type names are not wire
  identities. A breaking payload change needs a new schema version. A consumer can still filter the
  envelope of a kind it does not know.
- Baseline families of committed transitions:
  - workflow: started, suspended, resumed, completed, faulted, cancelled;
  - activity: scheduled, started, completed, faulted, cancelled, skipped;
  - state: variable and durable-value writes, plus selected input and output values;
  - bookmark: created, consumed, expired, removed;
  - incident: created, resolved, dismissed;
  - causation and stimuli: workflow dispatch, child-workflow request, signal or trigger acceptance,
    rejection and deduplication, timer scheduling and firing;
  - durability: checkpoint commit and explicit settled barriers.
- Excluded: state reads, heartbeats, middleware traversal, scheduler polling, ordinary log messages,
  method calls, and exceptions whose effects do not commit. Transitions committed in one checkpoint stay
  distinct records.
- Exact kind strings and payloads are fixed by feature specs and compatibility fixtures, not here.

### Module boundaries (was 0055 and 0062)

- Execution Evidence is its own domain: `.Core` (contracts, envelope, catalog, session and store
  abstractions), the implementation (capture, sessions, adapters, features, in-memory store), `.Api`
  (HTTP), and later `.Persistence.EntityFrameworkCore`, the only first-party durable provider
  ([ADR 0073](0073-ef-core-is-the-only-first-party-persistence-family.md)), on the four supported
  database providers under the shared module-migration policy.
- Its adapters observe generic extension seams of other domains. Existing Elsa modules get no reference,
  interface, model, event, setting or branch for evidence. A missing fact is solved with a general seam
  owned by the source domain that is useful without this consumer. Future modules may opt in by
  depending on `ExecutionEvidence.Core`.
- A durable provider materializes the intent stored with the runtime checkpoint; a separate best-effort
  intent created after commit is not conformant. Store conformance tests run against both stores and all
  four database providers, with crash and failover scenarios for the durable one.

### Value capture (was 0056)

- Mutations always produce metadata evidence when their kind is enabled. Values are opt-in per session
  through a capture profile with explicit subject allowlists (variable, input, output, payload).
- A sanitizer and redactor chain runs before checkpoint persistence or outbox recording, never at query
  time. Secrets and credentials are redacted; applications can contribute sanitizers. It runs on the
  commit path, so it must be deterministic, bounded and failure-safe.
- One module-wide maximum captured-value size. Ordinary endpoint authorization; no per-subject ceilings,
  classification system or separate policy engine yet.
- Every value field states `captured`, `redacted`, `omitted` or `truncated`. A null payload is never
  self-explanatory.

### Verification API (was 0057)

- A separate `Elsa.Workflows.ExecutionEvidence.Api` module exposes provider-neutral HTTP endpoints for
  session lifecycle, filtered queries (session, kind, workflow, activity, subject, correlation,
  sequence), cursor-based waiting, and integrity information (duplicates, gaps, value dispositions).
- Cursors are opaque, not database offsets. `.Core` does not depend on ASP.NET Core or a test framework.
- No assertion language, test-case lifecycle, retry semantics or pass/fail. Consumers such as J-Test
  build those.

### Negative claims (was 0058)

- A wait ends as one of: match observed; inconclusive timeout; completeness boundary reached without a
  match; integrity failure (sequence gap or failed delivery).
- Absence may be claimed only for a gap-free range bounded by terminal workflow evidence, an explicit
  settled barrier or a completed session. An open range or a timeout is never complete. A recognized
  duplicate does not make a range incomplete.

### Ordering (was 0060)

- Each workflow instance has a strict monotonic sequence; records from one checkpoint also carry a
  checkpoint-local ordinal.
- Across workflows, order comes only from explicit causation references. Correlation groups but does not
  order; timestamps are diagnostic; the API cursor promises stable continuation, not commit order.

### Retention (was 0059)

- A session is retained and deleted whole, with its records and delivery state. Records never expire one
  by one.
- A short module default starts when the session completes; a session may ask for less, never silently
  for indefinite retention. Completed sessions can be deleted explicitly.
- No storage-pressure contract, quota or automatic eviction. Infrastructure monitoring owns capacity; a
  rejected write follows the strict recording and delivery rules.

## Alternatives considered

- Best-effort emission after commit, or continuing a checkpoint when recording fails: missing evidence
  would look like missing behavior.
- Emission before commit: rolled-back work would look like fact.
- Exactly-once delivery: distributed coordination without removing the need for idempotency.
- Host-wide capture, or inferring capture from environment names: overhead, exposure and mixed test runs.
- A closed kind enumeration, or free-form names with dictionary payloads: couples the core to every
  module, or has no governed schema.
- Mirroring all runtime notifications, recording only terminal outcomes, or periodic state snapshots:
  noisy, insufficient, or hides which transition happened.
- Evidence hooks in runtime contracts, or one feature inside Workflow Runtime: couples every host to one
  observer.
- Capturing all values, or none; redacting in query responses: exposure, no value-flow assertions, or
  secrets already stored.
- Treating a timeout as absence, or ignoring gaps: flaky and wrong negative assertions.
- A global sequence per session, or ordering by timestamp or sink arrival: a bottleneck, or no causality.
- Per-record TTL or eviction under pressure: destroys range completeness.
