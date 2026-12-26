---
sessionId: session-261226-222043-ojsb
---

# Requirements

### Actor Foundation first
Deliver [#7553](https://github.com/elsa-workflows/elsa-foundation/issues/7553) without using Spec Kit. A durable counter must compile, start, receive messages, recover a pending timer and survive restart without any direct or transitive `Elsa.Workflows.*` dependency or workflow tables.

Elsa remains a consumer of that same foundation. Preserve one ownership-checked commit per batch, tenant isolation, delivery semantics, wire formats, existing engine tables and migration history. Keep workflow-specific persistence behind a **separate contribution capability**, not a method on every actor turn. No second save, asynchronous substitute or duplicate workflow instance table.

### Retire Spec Kit afterwards
Once the actor extraction is integrated and verified, remove the repository-managed tooling and mandatory workflow from Foundation and Studio in separate follow-up work. Preserve the constitutions, architecture decisions, existing specs, supporting evidence, unrelated Elsa skills and review requirements. Do not uninstall user-global tools or introduce a replacement generator.

# Technical Design

### Turn and storage boundary
Keep `IActorType.TurnAsync(IActorTurn, CancellationToken)` unchanged. Introduce a separate, turn-scoped `IActorContributionSink` with `void Add<T>(T data) where T : notnull`. Only actors declaring contributions require the capability. The workflow adapter obtains it from the current invocation; ordinary actors need only `IActorTurn`. Keep workflow-facing `ITurn.RecordValue` on the engine side. Remove the base actor's default no-op `RecordValue` and move named-output policy out of `RecordOutput` while retaining opaque completion and child notices.

Validate declared actor, contribution type and provider bindings at registration. Fail on missing or ambiguous support, unexpected contributions or use outside the turn. Buffer data only, never callbacks or database handles. The foundation assigns trusted tenant, reference, revision, clock and ordering; retain stable per-value ordinals. Both worker and inline promotion use the same validation and batch path. Workflow mappers stage rows inside the provider's existing transaction; only the provider fences and commits. Derive playback synchronously from sequenced journal entries, including gaps.

```mermaid
graph TD
  Counter[Counter] --> Turn[Base actor turn]
  Workflow[Workflow adapter] --> Turn
  Workflow --> Sink[Separate contribution sink]
  Turn --> Batch[Turn commit batch]
  Sink --> Batch
  Batch --> Core[Actor row writer]
  Batch --> Domain[Registered workflow mappers]
  Core --> Commit[One fenced transaction]
  Domain --> Commit
  Commit --> Store[Selected store]
```

### Ownership and files
- `docs/adr/0105-actor-foundation-is-independent-of-the-workflow-engine.md`, `docs/adr/README.md` and `docs/architecture/foundation-contract.md`: document the capability and deployment rules, supplementing ADRs 0099 and 0102.
- `foundation/Actors/src/{Contracts,Actors,Hosting}`: extract `Elsa.Actors.Contracts`, `Elsa.Actors` and `Elsa.Actors.Hosting` from the neutral parts of `engine/src/Contracts`, `Elsa.Workflows.Engine/{Durable,Commit,Partitions,Actors}` and hosting. Keep workers internal. Separate the four storage responsibilities from workflow-facing `IEngineStore` publication, prepared starts and schedule policy. Keep one provider implementation per deployment.
- `engine/src/Model/{WorkflowActors/WorkflowActor.cs,ContractTurn.cs,RecordedValues.cs}` and `engine/src/Persistence/EntityFrameworkCore`: own capture, named outputs, playback, search semantics, cleanup, access audit and workflow bindings. Migrate `Durable/ActorTurn.cs`, `Durable/Turns.cs`, `Durable/Store.cs`, `Commit/TurnCommitBuilder.cs`, `EfStore.RootWorker.cs`, `EfStore.RootInlinePromotion.cs` and `RowGroups.cs` incrementally. Preserve shared-database and two-step published-start protection.
- `foundation/Actors/src/Persistence/` and `engine/src/Persistence/{Schema/EntityFrameworkCore,EntityFrameworkCore,Sqlite,Server}`: share neutral mappings and writer infrastructure without referencing engine assemblies from actors. Compose both mapping sets explicitly in `EngineDbContext`; split provider helpers that would reintroduce excluded entities. Keep `InstanceEntity` as the state row. Preserve the historical marker lookup in `EngineStorePrecondition` even when CLR names change.
- Add a fixed actor-only context, separate identity, history and provider migrations. Register design-time factories in `tools/ef/Elsa.EntityFrameworkCore.Tooling`; exclude the standalone store from default shared-database migration runs. Reject mismatched deployments before any write, including scripted migration. Preserve migrate-or-refuse, version and worker-index checks.
- `foundation/Actors/tests`, existing `engine/tests`, `Elsa.Server.slnx`, package/API baselines and engine CI selection: add a contracts-only counter, an independent host fixture and dependency checks. Adapt the counter behavior in `ContractActorWorkload.cs`, not its workflow model dependencies.

# Delivery Controls

### Approval and integration
[#7553](https://github.com/elsa-workflows/elsa-foundation/issues/7553) is unassigned, marked `needs-triage` and has only the proposed ADR comment. The local ADR and index are not merged. Record architecture approval and coordinator clearance before production work; the selected capability is design input, not a release waiver. Reconcile #7095, open PR #7543, #7378 and #6516 with current owners. Distinguish existing CI failures, particularly #6678, #7485 and #7486.

Use short-lived, independently green PRs from current `main`, not a long-running integration branch. Each milestone may span several PRs. Track ownership, predecessors, head and evidence on #7553. Refresh after overlapping merges and before queueing; repeat review and CI for changed heads. For GA changes require independent Claude review, resolved findings and green exact-head CI. Otherwise follow the applicable repository merge rules. Keep unrelated local changes out of the work.

**4.0 schema freeze:** `tools/ci/schema_freeze.py` also blocks new actor-only migration files. Obtain an explicit release-owner exception through the documented process or defer that slice until the freeze lifts. Do not bypass the check, regenerate engine migrations or substitute a private installer. Keep #7553 open until standalone and composed acceptance passes on integrated `main`.

### Spec Kit retirement boundary
Remove only Spec Kit scripts, templates, integrations, workflows, hooks and `speckit-*` wrappers from root and Studio `.specify`, `.agents/skills` and `.claude/skills`. Retain governance-only `memory/` files at their existing paths to preserve links. Move the retained Elsa wrapper inventory into `tools/skills/` and update `validate-claude-wrapper-drift.ps1` without weakening hash or catalog checks.

Update the root and Studio `AGENTS.md` and contributor guidance, `docs/skills/catalog.md`, active task and initiative instructions, and affected Elsa wrappers. Replace mandatory commands with issue-linked requirements, design decisions and verification evidence. Preserve formal approval rules and route any ratified text change through the proper amendment process. Adjust `tools/ci/test_tiers.py` and `change_scope.py` to check retained guidance rather than deleted artifacts.

# Testing

- **Boundary:** build the counter with `Elsa.Actors.Contracts` alone. Inspect project references, restored package graphs and standalone host output for `Elsa.Workflows.*`. Verify an ordinary actor works without the sink and registration rejects missing, duplicate and unauthorized mappings.
- **Atomicity:** exercise `FoundationValueChecks`, in-memory conformance and real provider tests for both worker and inline paths. Force failure after staging both row sets, stale ownership and a lost post-commit response. Assert all-or-nothing state, acknowledgements, sends, journal and values, with no duplicate on retry. Check omission, expiry, read audit, terminal output and playback gaps.
- **Persistence:** use disposable SQLite, PostgreSQL, SQL Server and MySQL stores. Compare the composed model to unchanged snapshots and start against a pre-extraction database. Test fresh actor-only creation, absence of workflow tables, wrong-store refusal without mutation, pending migrations, version markers and missing worker indexes.
- **Runtime:** check duplicate delivery, restart before timer expiry, cancellation, jobs, recovery, ownership transfer and identical references in two tenants. Run Native and Flowchart restart, replay and isolation scenarios. Compare seeded simulation digests and mutation coverage per `engine/tests/README.md`; measure commands, round trips and throughput at matched batch sizes. Record failed or unavailable checks explicitly.
- **Retirement:** check both trees for active commands, broken links and references to deleted files. Verify retained constitutions and historical evidence, wrapper hashes, CI tier guidance, change classification and `python3 tools/ci/engine_checks.py verify`.

# Delivery Steps

###   Step 1: Establish the actor contract and counter proof
A non-workflow actor compiles against the extracted contracts alone.
- Update the existing ADR 0105 draft and index with the separate capability and record the required approvals on #7553 before code changes.
- Capture pre-change simulation and cost baselines and reconcile overlapping work with the coordinator.
- Extract actor identity, messages, lifecycle, waits, jobs and base turns into `foundation/Actors/src/Contracts`; keep workflow interfaces in `engine/src/Contracts`.
- Introduce the separate sink contract and adapt engine callers without a reverse reference or a silent fallback.
- Add the counter compile fixture, dependency guard, solution entries and API baselines.

###   Step 2: Prove atomic recorded-value contributions
Worker turns and inline starts commit recorded values with actor state or roll back together.
- Bind the turn-scoped sink in `WorkflowActor` and validate actor/provider registrations.
- Replace `FoundationRecordedValues` in the outcome and commit batch with ordered contributions carrying foundation-assigned metadata.
- Route both EF write paths and in-memory conformance through the same contract.
- Exercise unsupported bindings, rollback, ownership loss, lost responses and retries before extending the mechanism.

###   Step 3: Move workflow persistence policy out of actors
The durable path no longer interprets workflow outputs, activity history or publication policy.
- Move named terminal output projection and filtering into the engine while preserving opaque actor completion.
- Move synchronous playback and gap handling out of `RowGroups` into workflow-owned journal mapping.
- Isolate workflow search, reads, retention, deletion and audit in bounded follow-up PRs.
- Separate trigger, schedule and executable-protection policy from generic delivery and test the existing published-start paths.

###   Step 4: Extract the neutral runtime and storage ports
The built-in actor runtime executes and recovers without workflow packages.
- Move partition ownership, workers, inbox handling, timers, jobs, subscriptions, recovery and commit construction into `Elsa.Actors`.
- Separate generic provider and owner operations from `IEngineStore` and leave engine-specific composition in the engine.
- Extend graph checks to all extracted assemblies and run counter recovery, cancellation, tenant, fencing and simulation checks.

###   Step 5: Separate EF models and migration ownership
The unchanged composed store and a distinct actor-only store have independently verified deployment paths.
- Extract neutral mappings and writer support, explicitly compose `EngineDbContext` and verify existing migration marker lookup and zero relational drift.
- After freeze clearance, add the actor-only context, history, store identity, design-time factories and migrations in provider-sized slices.
- Guard startup and generated scripts against the wrong deployment before writes.
- Run migration, index, version, clean-install and provider conformance checks on disposable databases.

###   Step 6: Ship independent actor hosting and verify Elsa
A standalone counter survives a real host restart and the composed engine passes its regression checks on integrated main.
- Add `Elsa.Actors.Hosting` registration and lifecycle support; compose it from engine hosting and the SQLite and server adapters.
- Verify the standalone output and installed tables, duplicate deliveries, timer recovery, cancellation and tenant isolation.
- Run Native and Flowchart checks, compare simulation digests and matched workload measurements, and record integrated evidence on #7553 before closing it.

###   Step 7: Retire Spec Kit from Foundation and Studio
Neither repository tree requires Spec Kit to plan, deliver or validate changes.
- After actor acceptance, preserve the constitutions, existing specs and evidence, and relocate the retained Elsa wrapper manifest.
- Remove repository-managed Spec Kit tooling and wrappers from both trees without touching unrelated integrations.
- Replace active instructions and update `test_tiers.py`, `change_scope.py` and the wrapper drift validator.
- Verify links, retained hashes and CI checks, and confirm no active workflow invokes removed commands.