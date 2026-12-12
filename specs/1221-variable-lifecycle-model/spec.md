# Feature Specification: Variable lifecycle model

**Feature Branch**: `claude/3052-s10-variable-lifecycle-f662ac`

**Created**: 2026-11-09

**Status**: Implemented — in #4316 (2026-11-17). Approved 2026-11-12, together with ADR 0092 (#3411, merged as
`f52a661df`). Session reads and own-write bases moved to S-7; the Studio presentation is follow-up work in this
repository's `Studio/` (#4734, #4735; *Scope moved*).

**Initiative**: part of [#3052](https://github.com/elsa-workflows/elsa-foundation/issues/3052), spec row **S-10**,
analysis **A-2**, decisions **D-8** and **D-9**.

**Issues**: none filed yet. The S-10 intake on the #3052 board holds the checks this spec settles. This spec feeds the
write-history inspection work (#3290, #3291, #3292 → S-6) with its data model but does not build those surfaces.

**Input**: A variable's reads and writes share one versioned lifecycle. Every variable has its own version and a value
digest; every invocation records what it actually read; a write carries the base it was built on. A write on a stale
base is a lost update: by default it applies (last write wins) with a lost-update warning that names both writers and
keeps the overwritten value; a node or activity type may opt in to `Fault` for strict read-modify-write. Operator
retry, re-execution and accept-recorded-completion are distinct actions; background steps run on fresh inputs; inline
steps leave no gap between reading and committing; suspended steps keep their base; and every applied write and
lost update is recorded.

## Approval

> **Provisional.** This spec may be drafted now (see [initiatives](../../docs/contributing/initiatives.md#phases)).
> It cannot be approved until every ADR it applies is agreed. If an ADR changes before agreement, this spec follows it,
> and findings against the ADR flow back to its PR as comments (recorded here under *Open questions*).

**Which ADR text this spec applies.** ADR 0092 exists as the draft on #3411. This spec applies **#3411 at
`a356aa9cf`** (option C: last write wins with a warning by default, `Fault` by opt-in), as if it were agreed. Where
ADR 0092 amends ADR 0045, ADR 0048 or ADR 0090, this spec applies those amendments as ADR 0092 states them; otherwise
the versions on the initiative branch apply. The answers in *Open questions* hold only on that basis: if the draft
changes, they are rechecked.

| ADR PR | What this spec takes from it | Draft applied | State on 2026-11-11 |
|---|---|---|---|
| [#3411](https://github.com/elsa-workflows/elsa-foundation/pull/3411), **ADR 0092** (variable reads and writes share one versioned lifecycle) | Decisions 1–14: two surfaces/one mechanism, per-variable version + digest, the read set (input + session), read-modify-write base, the commit rule with light tracking by default and the exact check under `Fault`, last-write-wins with a lost-update warning by default and the `Fault` opt-in, the incident path for `Fault`, the retry/re-execute/accept split (amends ADR 0045 §3), the background-admission refresh contract (D-9), the no-inline-gap guarantee, the suspended-keeps-base contract, `ModifyVariable` per-variable versions, and the write-history data model | `a356aa9cf` | ADR 0092 is `proposed`. `a356aa9cf` replaces the earlier `Fault` default with option C. Awaiting @sfmskywalker's and @FransVanEk's agreement on the final text |

**Decisions this spec follows (from ADR 0092 at `a356aa9cf`):**
- **Lost-update handling (decision 6, reviewer Q3).** Default: the write applies, the last commit wins (D-8), and a
  lost-update **warning** is raised as an instance diagnostic in Studio and an entry in the write history, naming the
  variable, the base and current versions and both writers, and keeping the overwritten value so it can be restored.
  Opt-in: `Fault`, declared by an activity type or set per node by an engineer through the design API, for strict
  read-modify-write. The workflow designer does not offer it to authors (ADR 0092 decision 6).
  This replaces the earlier draft's `Fault` default with a `LastWins` override.
- **Tracking (decision 5).** Light tracking by default: the base version and the current version decide alone, and a
  value that moved and came back (`0 → 1 → 0`) also warns. The exact check (stored digests compared on a version
  mismatch, so `0 → 1 → 0` applies without a fault) runs only for nodes that opted in to `Fault`.
- **Condition of the default (decision 6).** The default holds only if the no-inline-gap guarantee (decision 10) is
  proven for `External` and `ReplaySafe` activities (*Open question A*). If that proof fails, the default is reopened
  on #3411.
- **Suspension (decision 11, reviewer Q8).** Resume keeps the committed snapshot and input read set, starts a fresh
  session and does not auto-refresh because time passed; an explicit write on a stale base is a lost update handled by
  the node's mode. No resume-side refresh is built here (D-9 background admission stays the only refresh).

**Related, not blocking:**
- [#3425](https://github.com/elsa-workflows/elsa-foundation/pull/3425) (A-3, ADR 0090 amendment) proposes general
  transactional script/C# writes. This lifecycle holds for bindings and captures independently of which direct-access
  capabilities are enabled; it does not depend on #3425. ADR 0090's `[VariableConflictPolicy]` becomes the mode of
  decision 6: a warning by default, its detect-and-fault as the `Fault` opt-in.
- **ADR 0093** ([#3412](https://github.com/elsa-workflows/elsa-foundation/pull/3412)) decides *which* activities may run
  in the background (eligibility → S-11). This spec builds the background-admission **refresh** (D-9) that applies once an
  activity is admitted; it does not decide eligibility.
- **Spec 266** ([#3286](https://github.com/elsa-workflows/elsa-foundation/pull/3286), S-5) keeps its publish-time
  warning for unordered writes, captures included; that warning gives authors structural remedies only (FR-012a).
  At run time D-8's last-commit-wins holds for every write, blind or on a stale base; a stale base adds the lost-update
  warning.
- **Spec S-6** (#3290–#3292) builds the inspection surfaces over the write history this spec records.

**Approval plan**: the initiative's approvers, @sfmskywalker and @FransVanEk (technical architects), approve the final
text; @j03y-nxxbz is the author/coordinator and records agreement in a PR comment (no self-approval).
**Implementation**: not before every spec of #3052 is defined and the initiative branch lands, as #3052 agreed.

## Rule and boundary

**Rule**: a write is judged against the read it was built on. Nothing a writer relied on is overwritten without a
record: by default the overwrite is visible and repairable; where a node is set to `Fault`, it is stopped.

**Terms** (from ADR 0092):
- *Version*: a per-variable counter; each applied write that changes the value increments it. A value *digest* over
  ADR 0091's canonical form is stored beside the version, computed once per applied write.
- *Read set*: the variables an invocation actually read, each with the version it saw, and, for a node that opted in
  to `Fault`, also the stored digest it saw. Two parts: the *input read set* (reads during input materialization,
  committed with the input snapshot, carried to background), and the *session reads* (reads by the body through the
  variable session, recorded per attempt).
- *Base*: for a write to X, the version of X in the writer's read set (with its digest where `Fault` is opted in). A
  write to a variable the invocation did not read is a *blind write*, with no base.
- *Stale base*: a base whose version is no longer current when the write commits.
- *Lost update*: a write on a stale base. What decides it and what follows depends on the node's mode: by default the
  version alone decides and the write applies with a warning; under `Fault` the digests decide and the step faults.
- *Write history*: the record of every applied write and of every lost update with its outcome (the warning raised,
  or the fault).

**In scope**: per-variable version and digest in frames and rows; the input and session read sets and how bases are
represented and advanced; the commit rule for inline and background steps, captures and session writes, frames and
rows; the lost-update warning (default) and the `Fault` opt-in with its routing through the existing incident path;
the operator retry / re-execute / accept-recorded-completion split and the fix to successor staging (including the
amendment of ADR 0045 §3); the background-admission refresh contract (D-9); the no-inline-gap guarantee for `External`
and `ReplaySafe` inline leaves; the suspended-keeps-base contract; `ModifyVariable` per-variable versioning; and the
durable write-history data model that S-6 reads, including the overwritten value a warning keeps.

**Out of scope** (named so the boundary is explicit): the inspection surfaces of S-6 (#3290–#3292); background
*eligibility* criteria (ADR 0093 → S-11); a merge policy (ADR 0092 decision 14: not part of this decision); real
`Merge`/`Reduce` semantics (they still overwrite like `Set`); general transactional script/C# writes (A-3, #3425); and
the publish-time warning itself (spec 266, S-5); FR-012a only says what it must not tell authors.

**Scope moved (2026-11-17, coordinator decision).** So that this spec is not blocked by work it does not own:

- **Session reads and session writes go to S-7** (ADR 0090, activities change engine-owned state). No variable session
  exists before S-7 builds it, so there is nothing for this spec to instrument. S-7 applies this spec's rules to its
  session: FR-003 (record session reads, not carried to a new attempt), the session half of FR-005 and FR-006, the
  own-write base advancement (an invocation's applied write moves its own base, ADR 0090 §6 order), and the session
  write as a write site under FR-010. This spec delivers the input read set, the commit rule every write site uses, and
  the base held by a suspended step; S-7 reuses them.
- **Studio presentation is follow-up work in this repository**, not part of this PR. Studio lives here under `Studio/`
  (consolidated in #2644), so the initiative builds it itself: the distinct operator action names (FR-014, #4734) and
  showing the lost-update warning, accepted completions, background input refreshes and the `variableWrites`
  diagnostics setting (FR-011, #4735). The node settings (FR-012, FR-019) are not offered to workflow authors in the
  designer: they stay a design-API capability for engineers (ADR 0092 decision 6). In this spec the warning *is* its
  write-history entry (FR-024); the API that exposes that history is S-6 (spec 1229).

## User Scenarios & Testing *(mandatory)*

### User Story 1 — A parallel read-modify-write is never silent (Priority: P1)

Two parallel branches each take `count` as an input and capture `count + 1` back. Today, with `External`
(unclassified) activities, both read the same value before either commits and one increment is lost, silently. A
workflow author expects either the right total, or a visible, repairable overwrite, never a silent wrong number.

**Why this priority**: this is the defect A-2 exists to fix and the reproduction that proves ADR 0092 works in code.
Everything else in the spec builds on the version/read-set/commit machinery this story exercises.

**Independent Test**: a test with two parallel `External` inline leaves reading `count` and capturing `count + 1`. It
fails before the change (result `1`, no diagnostic) and gives `2` after, because inline steps leave no gap (US4). Where
two unordered branches still read a stale base (background steps, or a suspension between read and write), the second
commit applies with a lost-update warning naming the variable, both versions and both writers and keeping the
overwritten value. A matched test with two branches that both read `0` and both write `1` shows the second is a lost
update (a warning), not a silently discarded no-op.

**Acceptance Scenarios**:

1. **Given** two parallel inline `External` branches that read `count = 0` and capture `count + 1`, **When** both
   commit, **Then** the result is `2`.
2. **Given** a variable at version *v* read by a step, **When** another writer advances it and the step then writes on
   base *v*, **Then** the write applies (last write wins) and a lost-update warning is raised: an instance diagnostic
   shown in Studio and a write-history entry naming the variable, the base and current versions and both writers,
   with the overwritten value kept so it can be restored.
3. **Given** a value that moved `0 → 1 → 0` between a step's read and its commit, on a node in the default mode,
   **When** the step writes, **Then** the write applies and the lost-update warning is raised (light tracking compares
   versions only; no digest is compared).
4. **Given** a step that never read X, **When** it writes X, **Then** the write is blind (D-8, last commit wins) and is
   never a lost update.
5. **Given** two background branches that each read `count = 0` and capture `count + 1`, **When** both commit,
   **Then** the result is `1` with a lost-update warning on the second commit (documented behaviour; the
   documentation says how to sequence the branches or aggregate their results, and when to opt in to `Fault`).

---

### User Story 2 — An operator's correction reaches the step (Priority: P1)

An operator corrects a workflow variable with `ModifyVariable` after a step faulted, then recovers the step. They
expect the corrected value to be used. Today an operator "retry" is given a new invocation id but copies the old input
snapshot, so the correction never reaches the retried step.

**Why this priority**: the retry/re-execute confusion is a correctness defect called out in A-2 and the ADR's evidence
list; it also defines the recovery contract every other story relies on.

**Independent Test**: a test that corrects X with `ModifyVariable`, then re-executes the step, and asserts the step
sees the corrected X; a second test that retries the same invocation and asserts the snapshot and `InvocationId` are
kept; a third that accepts a recorded completion without re-running the body.

**Acceptance Scenarios**:

1. **Given** a variable corrected with `ModifyVariable`, **When** the operator **re-executes** the step, **Then** the
   step materializes fresh inputs with a new `InvocationId` and uses the corrected value.
2. **Given** a transient failure, **When** the operator **retries**, **Then** the same `InvocationId` and committed
   input snapshot are kept and a new attempt runs with no session reads.
3. **Given** a step on a `Fault` node whose body succeeded but whose commit was a lost-update fault, **When** the
   operator **accepts the recorded completion**, **Then** the recorded transition is applied atomically without
   re-running the body, after revalidation, duplicate-safely, with the original conflict kept in the history.
4. **Given** a successor that now re-enters input materialization, **When** it starts, **Then** its owned frames are
   not activated a second time.
5. **Given** a variable corrected with `ModifyVariable`, **When** a later step in the default mode explicitly writes it
   on a stale base, **Then** the write applies with a lost-update warning that keeps the operator's value so it can be
   restored; on a `Fault` node the step faults. Reading the variable alone produces no lost update.

---

### User Story 3 — An engineer opts in to strict read-modify-write (Priority: P2)

An engineer building a counter or a balance knows that an update must never be lost. They set `Fault` on the node
through the design API, or the activity type declares it, and a real lost update stops the step before the wrong value
spreads. The workflow designer does not show the setting to authors (ADR 0092 decision 6).

**Why this priority**: the default keeps unordered designs running with a visible record; the opt-in keeps a strict
mode available where it has real value. It depends on US1's commit machinery.

**Independent Test**: a `Fault` activity type and a per-node `Fault` setting each fault on a real lost update, apply
`0 → 1 → 0` without a fault (recorded), and route the fault through the incident strategy; nodes without the opt-in
keep the default warning.

**Acceptance Scenarios**:

1. **Given** an activity type that declares `Fault`, **When** it writes on a stale base whose current digest differs
   from the base digest, **Then** the step faults with a diagnostic naming the variable, the base and current versions
   and the writers, and its pending workflow changes do not apply.
2. **Given** a per-node `Fault` setting, **When** that node writes on a stale base whose value moved `0 → 1 → 0`,
   **Then** the write applies without a fault and the write history records the version mismatch (exact check).
3. **Given** a lost-update fault, **When** it is raised, **Then** it goes through the ordinary incident path and the
   workflow's incident strategy decides what happens; the incident records the rejected completion.
4. **Given** a workflow with unordered writers to the same variable, **When** it is published, **Then** spec 266's
   warning offers structural remedies only and does not direct the author to the `Fault` mode (FR-012a).

---

### User Story 4 — Inline steps lose nothing to the engine's own hop structure (Priority: P1)

An author places two activities in parallel without marking any concurrency policy. They expect the engine's internal
scheduling not to create a lost update that their design did not. Inline steps must leave no gap between reading inputs
and committing.

**Why this priority**: today's inline lost update is created by Elsa's hop structure, not the author's design. Warnings
about it would teach authors to ignore warnings, and the default of decision 6 (last write wins with a warning) holds
only if this is proven (*Open question A*). It is the spec's main feasibility risk.

**Independent Test**: for both `External` and `ReplaySafe` inline leaves, a test shows no other branch's work item runs
between input materialization, body execution and the transition commit, while the claim, ownership-fencing and
durability checkpoints still occur and no database transaction is held open around user code.

**Acceptance Scenarios**:

1. **Given** an inline `ReplaySafe` leaf, **When** it runs, **Then** no other branch's work item interleaves between its
   input read and its transition commit (fusion already provides this).
2. **Given** an inline `External` leaf, **When** it runs, **Then** no other branch's work item interleaves between its
   input read and its transition commit, and its claim/fence/durability checkpoints still occur as intermediate commits
   within one work item.
3. **Given** an inline step with no suspension, **When** it commits, **Then** its bases are current and it raises no
   lost-update warning.

---

### User Story 5 — A background step runs on fresh inputs (Priority: P2)

A step placed in the background reads its inputs on the coordinator before admission. If a variable it read changed
before the worker starts, the worker should see the fresh value rather than meet a stale base at commit.

**Why this priority**: it prevents lost updates that can be seen coming (a warning by default, a fault where `Fault` is
opted in), within an explicit, effect-aware contract. It depends on US1's read sets and versions.

**Independent Test**: a test where a variable in the input read set changes between Start and admission; the coordinator
refreshes the inputs as a new evaluation (same `InvocationId`, its own sequence and idempotency keys), the worker sees
the refreshed snapshot, the first snapshot stays in the history linked with the reason, and a node with refresh turned
off instead meets the commit rule (a warning by default, a fault under `Fault`).

**Acceptance Scenarios**:

1. **Given** a background step whose input variable changed between Start and admission, **When** it is admitted,
   **Then** its inputs are refreshed as a new evaluation and the worker sees the current value.
2. **Given** a node with refresh turned off, **When** its input variable changed, **Then** no refresh happens and the
   stale base is handled at commit under the commit rule and the node's mode.
3. **Given** a refresh, **When** it occurs, **Then** the superseding snapshot is immutable from then on and the
   superseded snapshot stays in the history linked with the reason (for example "`count` v3 → v4").

---

### User Story 6 — A suspended workflow resumes safely (Priority: P3)

A workflow waits (a timer, an event) and resumes later. It keeps the inputs it committed and the dependencies it read;
it does not silently refresh because time passed, and a variable it only read that changed meanwhile produces no lost
update.

**Why this priority**: long-running workflows are common; the contract must be defined, but it is a direct application
of the commit rule rather than new machinery.

**Independent Test**: a resumed step keeps its committed snapshot and input read set, starts a fresh session, produces no
lost update on a read-only change, and meets the commit rule and its node's mode on an explicit write against a stale
base.

**Acceptance Scenarios**:

1. **Given** a suspended invocation, **When** it resumes, **Then** it keeps its snapshot and input read set (with any
   bases its own writes advanced) and starts a fresh session with no session reads.
2. **Given** a variable the resumed step only read changed during the wait, **When** the step commits no write to it,
   **Then** there is no lost update.
3. **Given** the resumed step writes a variable on a stale base, **When** it commits, **Then** the commit rule applies
   exactly as for any other step: a warning by default, a fault under `Fault` when the digests differ.

---

### User Story 7 — Every write is on the record (Priority: P3)

An operator or author needs to see who wrote a variable, in what order, which writes overwrote a stale base, and how
to restore an overwritten value. This spec records the data; S-6 presents it.

**Why this priority**: the data must be captured from the first implementation or it cannot be reconstructed later; the
presentation is a separate spec.

**Independent Test**: after a run with captures, session writes, an alteration, a lost-update warning and a lost-update
fault, the durable write history holds the required metadata for each, keeps the value the warning overwrote, preserves
every intermediate write (including `0 → 1 → 0` within one buffered segment), and distinguishes omitted, redacted and
expired values from `null`.

**Acceptance Scenarios**:

1. **Given** a sequence of writes to X, **When** the run completes, **Then** the write history records each write's
   variable, writer, source, base and new versions, instance commit order and lost-update outcome (warning or `Fault`).
2. **Given** inspection values turned off or expired, **When** an operator accepts a recorded completion or restores a
   value a lost-update warning overwrote, **Then** the operational data it needs is still available.
3. **Given** history derived from checkpoint commits rather than extra rows, **When** a value moved `0 → 1 → 0` within
   one buffered segment, **Then** both intermediate writes are still preserved.

### Edge Cases

- An invocation writes X on suspension (session change) and captures X on completion: it must not conflict with its own
  earlier write; its base for X advances to the version its own write produced and is persisted with the invocation.
- A newer session read of X returns a value a capture does not depend on: the capture still writes against the older
  input dependency it was built on, and the newer read does not let a stale calculation pass the commit rule.
- A computed variable name (`getVariable(name)`) is read: the read is observed at run time and enters the read set once
  ADR 0089's D-7 amendment allows computed names; until then only resolvable names occur and are recorded.
- Arbitrary host access outside Elsa's instrumented variable-access paths is not tracked and is not presented as covered
  by the read set.
- An unchanged value is written (same digest): after the commit rule applies the write, it applies nothing and the
  version stays; but two branches that both read `0` and both write `1` are not hidden as no-ops — the second is a lost
  update (a warning by default).
- Two branches change different fields of one object: both write the whole object, so the second is a lost update (a
  warning by default). Guidance: keep independent data in separate variables (decision 14).
- A node in the default mode does not store digests in its read set; a node that opts in to `Fault` does. Changing a
  node's mode is a design change that takes effect on the next published version.
- A background result keeps its admission time; result ordering may differ between the EF queue (orders by it) and the
  in-memory queue (does not). This spec records the behavior; any change is out of scope (S-11 intake item 5).

## Requirements *(mandatory)*

### Functional Requirements

**Versions, digests and read sets**

- **FR-001**: Each variable MUST carry its own version (a counter) and a value digest over ADR 0091's canonical form,
  stored in its frame or row, each computed once when a write is applied, independent of other variables in the frame.
- **FR-002**: During input materialization, the engine MUST record every variable an input binding or expression
  actually read, with the version seen, as the input read set; for a node that opted in to `Fault` it MUST also record
  the stored digest seen. The input read set MUST be committed with the input snapshot and travel with background
  admission.
- **FR-003**: During execution, the engine MUST record every session read in the attempt's session reads (version, plus
  the stored digest under `Fault`); session reads MUST NOT be carried to a new attempt.
- **FR-004**: A variable that was visible but not read MUST NOT appear in any read set. Tracking is guaranteed only for
  Elsa's instrumented variable-access paths (bindings and the session API). A read stores stored values only and hashes
  nothing.

**Base and read-modify-write**

- **FR-005**: When a step writes a variable in its read set, the write's base MUST be the recorded version (with its
  digest under `Fault`) for that variable, whatever surface read it or writes it (input read + capture; session read +
  session write).
- **FR-006**: The input read set's bases MUST remain immutable for the invocation; a later session read MUST NOT erase
  an older input dependency still relied on. A write MUST take the base of the read it was built on.
- **FR-007**: An invocation MUST NOT conflict with its own writes: when its write to X applies, its base for X advances
  to the version produced and is persisted with the invocation (covering a session change on suspension and a capture
  on completion, in ADR 0090 §6's order).
- **FR-008**: A read alone MUST NOT produce a write; only an explicit write (a capture, a `Set`, or a session write)
  enters the read-modify-write rule.

**The commit rule**

- **FR-009**: On commit of a write to X, the engine MUST apply the commit rule: blind write → apply (D-8, last commit
  wins); base equals the current version → apply; stale base → a **lost update**, handled by the node's mode:
  - **default (light tracking)**: the base and current versions decide alone; the write applies, the last commit wins
    (D-8), and the lost-update warning of FR-011 is raised; a value that moved and came back (`0 → 1 → 0`) also warns;
    no digest is compared;
  - **`Fault` (exact check)**: the current value's stored digest is compared with the base digest; if equal, the write
    applies and the write history records the version mismatch; if different, the step faults (FR-012).

  After the rule applies a write (blind, current, or lost update that applies), a write whose digest equals the current
  digest applies nothing and keeps the version.
- **FR-010**: The commit rule MUST be identical for inline and background steps, captures and session writes, and
  frames and rows.

**Lost-update handling and incidents**

- **FR-011**: By default a lost update MUST apply (last write wins) and MUST raise a lost-update **warning**: an
  instance diagnostic shown in Studio and an entry in the write history (FR-024), not only a log line. It MUST name the
  variable, the base version, the current version and both writers (the one whose value was overwritten and the one
  that wrote on the stale base), and MUST keep the overwritten value so that it can be restored (FR-026).
- **FR-012**: A node or an activity type MUST be able to opt in to `Fault` for strict read-modify-write: an activity
  type declares it, and an engineer may set it per node through the design API (the workflow designer does not offer it
  to workflow authors; ADR 0092 decision 6). Only `Fault` nodes record digests in their read sets and use the exact
  check. On a lost update whose digests differ, the step MUST fault with a diagnostic naming the variable, the base
  version, the current version and the writers; the faulted step's pending workflow changes MUST NOT apply (D-3). No
  other modes exist in this baseline, and no merge policy.
- **FR-012a**: Spec 266's publish-time warning for unordered writers MUST NOT direct workflow authors to the `Fault`
  mode; it offers structural remedies only (order the branches, capture into separate variables, or combine them with
  one write after the join).
- **FR-013**: A lost-update fault MUST go through the existing incident path and strategy; no new recovery mechanism is
  introduced. The incident MUST record the rejected completion under the existing protection rules.
- **FR-013a**: The default of FR-011 is conditional on FR-021 being proven for `External` and `ReplaySafe` activities
  (*Open question A*). If that proof fails, the finding goes to #3411 and the default is reopened there before this
  spec is approved; this spec does not ship the default without the proof.

**Operator actions and successor staging**

- **FR-014**: The engine MUST provide three distinct operator actions — **retry** (same `InvocationId`, kept input
  snapshot, new attempt), **re-execute/reschedule** (new `InvocationId`, inputs materialized from current committed
  state, new input read set), and **accept recorded completion** (apply the recorded transition atomically without
  re-running the body) — named distinctly in the API and Studio. `InvocationId` is the logical invocation identity
  (ADR 0092 decision 8, amendment 2026-11-16): a retry is a successor row that inherits it, together with the operation
  keys, the input snapshot and its read set; a re-execution is a successor row with a new one. The row id stays the key
  of the row and its supersession lineage.
- **FR-015**: Successor staging MUST be fixed so an operator retry no longer silently copies the old snapshot onto a new
  invocation id; a re-execution MUST materialize fresh inputs. This amends ADR 0045 §3 as ADR 0092 decision 8 states.
- **FR-016**: A successor that re-enters input materialization MUST NOT activate its owned frames a second time.
- **FR-017**: Accept-recorded-completion, for a step whose body succeeded but whose commit was a lost-update fault,
  MUST revalidate current state, scope, pinned contracts and policies; apply the complete recorded transition (write
  intents, captures, output changes, outcomes) atomically and duplicate-safely as a recorded override; refuse a
  faulted body; keep the conflict and its resolution in the history; and not silently refresh inputs. Repeated
  acceptance requests MUST NOT schedule downstream work twice.

**Background admission refresh (D-9)**

- **FR-018**: Before a background step is admitted, the coordinator MUST compare its input read set with current
  versions and, for any variable that changed since Start, refresh the inputs as a new **evaluation** of the same
  invocation (same `InvocationId`, its own sequence number, idempotency keys derived from the evaluation).
- **FR-019**: A node MUST be able to turn refresh off, set per node by an engineer through the design API like FR-012
  (the workflow designer does not offer it to workflow authors); its stale base is then handled at commit under the
  commit rule and the node's mode (a warning by default, a fault under `Fault`).
- **FR-020**: A refresh MUST supersede the first snapshot, link to it with the reason, keep both in the history, and the
  snapshot the worker receives MUST be immutable thereafter. Refresh MUST cover only the Start-to-admission gap.

**No inline gap (D-10)**

- **FR-021**: The engine MUST NOT run another branch's work item between an inline step's input materialization, body
  execution and transition commit, for both `External` and `ReplaySafe` leaves, while preserving the required claim,
  ownership-fencing and durability checkpoints and holding no database transaction around user code. This proof is the
  condition of the default of FR-011 (*Open question A*).

**Suspension (D-11)**

- **FR-022**: A suspended invocation MUST keep its committed snapshot and input read set (with bases its own writes
  advanced), resume with a fresh session, and not auto-refresh because time passed. On resume, an explicit write on a
  stale base is a lost update handled by the node's mode (FR-009); a read alone produces no lost update.

**Operator alterations (D-12)**

- **FR-023**: `ModifyVariable` MUST record the variable's version when requested and apply only if it is unchanged,
  replacing today's root-frame revision check. A later step that explicitly writes the same variable on a stale base
  meets FR-009: by default it applies with a warning that keeps the operator's value so it can be restored; under
  `Fault` the step faults. Reading the variable alone MUST NOT produce a lost update.

**Write history (D-13)**

- **FR-024**: The engine MUST durably record, for every applied write and every lost update, the variable (scope +
  key), the writer (node, invocation, attempt), the source (capture, intrinsic, session change, alteration, background
  result), the base and new versions where applicable, the instance commit order, and the lost-update outcome
  (warning or `Fault`).
- **FR-025**: Full historical values for inspection MUST be configurable (capture and retention) under the existing
  protection and redaction rules; inspection MUST distinguish omitted, redacted and expired values from `null`.
- **FR-026**: Operational data MUST be retained while required for recovery or repair, independently of
  inspection-value capture and its retention: rejected-completion data, and the value a lost-update warning overwrote.
  Turning inspection values off MUST NOT remove data still needed to accept a recorded completion or restore an
  overwritten value.
- **FR-027**: The write history MUST preserve every intermediate write (including `0 → 1 → 0` within one buffered
  segment); deriving it from only the final folded state is insufficient. The physical storage (extra rows vs. derived
  from checkpoint commits) is chosen by measurement (*Open question B*).

### Key Entities

- **Variable version**: the per-variable counter plus value digest, stored with the variable in its frame or row.
- **Read set**: the input read set (committed with the input snapshot, travels to background) and the session reads
  (per attempt), each entry a (variable, version), plus the stored digest for a node that opted in to `Fault`.
- **Base**: the version (plus digest under `Fault`) a write is judged against; absent for a blind write.
- **Lost-update mode**: per node, resolved from the activity type's declaration and the node's setting: default
  (warning, light tracking) or `Fault` (exact check). Pinned in the published executable.
- **Write-history record**: durable metadata for one applied write or lost update, with optional retained value and
  operational data (rejected completion, overwritten value).
- **Input snapshot / evaluation**: the immutable materialized inputs of an invocation; a refresh creates a new
  evaluation that supersedes and links to the prior snapshot.

## On a kernel host

*Amendment of 2026-12-10 (#6796).* Every host runs on the kernel (`Kernel.Native`) since the merge of `main` into the
initiative branch (#6716). A kernel turn runs one step at a time, from its inputs to its commit, so a lost update can
happen only when a step reads, then waits (an event, a timer, an HTTP request, a background job) and writes after
another step wrote the same variable.

Example: acme.count-approvals keeps a count of approvals in the workflow variable `Count`. Two parallel branches each
build an event name from `Count`, wait for their event and capture its payload into `Count`. Both read version 0.
Branch `wait-a`'s write applies on a current base and makes version 1. Branch `wait-b`'s write is on a stale base: it
applies, the last write wins, and `wait-b`'s execution records the warning `variable.lost-update`: "Variable 'Count'
was written on version 0, which another step ('wait-a') replaced with version 1 before this write. This write applied
over it (the last write wins)."

| Requirement | On a kernel host |
|---|---|
| FR-001 | Applied with versions only: each written variable has a version per location (the workflow, a frame's or a lexical scope's variables), kept in the instance state. No digest is stored; under `Fault` the step keeps the value it read instead (FR-012). The versions of a scope that has ended, such as a loop pass's, are dropped. |
| FR-002, FR-004, FR-006 | Applied: every variable an input binding, a pinned parameter or a computed name reads enters the step's read set with the version it saw. A visible variable that is not read is not entered. The first read is the base; a later read does not move it. |
| FR-003 | Not applicable: the kernel's Run JavaScript has no variable session (spec 1222 FR-033), so there are no session reads. |
| FR-005, FR-007, FR-008, FR-009 (default) | Applied to Set and to output captures: blind write → applies; current base → applies; stale base → applies with the warning above. A value equal to the current one keeps the version. A step writes a variable at most once, and a later step reads afresh, so a step never conflicts with its own write. A read alone writes nothing. |
| FR-009 (`Fault`), FR-012, FR-013 | Applied: a node set to `Fault` (pinned by publication from the activity type or the node's setting) compares the value it read with the current value. If they are equal the write applies with no warning. If not, the step faults with `variable.lost-update`, "Variable 'Count' was read on version 0, which another step ('wait-a') replaced with version 1 before this step wrote it. This step is strict about read-modify-write, so it faulted and none of its writes applied. A retry keeps the values this step read, so it would fault the same way.", through the incident path and the workflow's incident strategy. |
| FR-010 | Applied: inline and background steps, captures and Set use the one rule. |
| FR-011 | Partly applied: the warning names the variable, both versions and both writers (details `variable`, `baseVersion`, `currentVersion`, `writer`, `overwrittenWriter`) and is returned with the step's execution (#6795). The overwritten value is not kept (see FR-026). |
| FR-014 | Partly applied: a retry keeps the input snapshot and the read set it was built on, with the values a `Fault` node read. A retry of a step that faulted with `variable.lost-update` therefore faults again, as FR-014 has it: reading afresh is the re-execute action. The kernel has no re-execute or accept-recorded-completion action, so FR-015 to FR-017 do not arise. |
| FR-018 to FR-020 | Not needed: a background step's inputs are read in the same commit that admits its job, so there is no Start-to-admission gap to refresh. A write after the job is judged by the commit rule. |
| FR-021 | Holds: a turn runs one step from its inputs to its commit without running another branch's work between them. Two branches that read and write `Count` without waiting give 2. |
| FR-022 | Applied: a waiting step keeps its read set, and its write after the resume is judged on it. |
| FR-023 | Not applicable: the kernel has no operator action that changes a variable. |
| FR-024 to FR-027 | Not applied: the kernel keeps no write history. A lost update is recorded only as the warning on the writer's execution, and the overwritten value is not kept, so it cannot be restored. |

*Decisions of 2026-12-10 (#6796), accepted by the owner:*

1. **Write history and the overwritten value** (FR-011, FR-024 to FR-027) stay off the kernel until spec 1229's inspection
   work is ported to it. They are tracked by #6826. The warning names both writers and both versions in the meantime.
2. **A composite's read set covers its whole life** (FR-002, FR-006). A loop does not reset it per pass: the first read
   stays its base until the composite's own write moves it (FR-007), and a later pass's read does not. This matters only
   for a composite that writes a variable it reads across passes; no built-in composite does.

Tests: `VariableWriteLifecycleKernelTests`.

## Success Criteria *(mandatory)*

### Measurable Outcomes

- **SC-001**: A parallel read-modify-write that silently loses an update today produces either the correct result or a
  visible lost-update record — a warning that names both writers and keeps the overwritten value by default, a fault
  under `Fault` — never a silent wrong value, across `External` and `ReplaySafe` activities and both persistence modes.
  Inline, the two-branch `count + 1` gives `2`. (0 silent lost updates in the reproduction suite.)
- **SC-002**: An operator correction via `ModifyVariable` reaches a re-executed step in 100% of cases; a retry keeps the
  same inputs in 100% of cases; the two actions are never conflated.
- **SC-003**: Every applied write and every lost update appears in the write history with its required metadata;
  reconstructing who wrote a variable, in what order, and which writes overwrote a stale base succeeds for 100% of
  writes in the test suite, including `0 → 1 → 0` sequences, and every overwritten value can be restored.
- **SC-004**: Inline steps show no branch interleaving from input materialization through transition commit for both
  activity profiles, with claim/fence/durability checkpoints intact and no database transaction held around user code.
- **SC-005**: The added per-variable version/digest, read sets (digests only on `Fault` nodes) and write history keep
  variable commit within an agreed overhead budget under a large-payload, hot-loop benchmark (threshold set with the
  measurement in *Open question B*).
- **SC-006**: In the default mode, no read set stores a digest and no commit compares one; under `Fault`, a digest
  comparison happens only on a version mismatch.

## Open questions

These are the questions ADR 0092 delegates to this spec. Each is written to the ADR's proposed answer and recorded
against the #3411 thread; evidence found here flows back as a comment there.

- **Open question A — no-inline-gap feasibility for `External` leaves** (ADR 0092 decision 10 / reviewer Q7). The spec's
  hypothesis: run an `External` inline leaf's Schedule/Start/Invoke in one work item with the `ActivityAttemptClaimed`
  claim/flush as intermediate commits, so no *other branch's* work item interleaves while the claim, fencing and
  durability checkpoints stay in place and no database transaction wraps user code. A proof-of-concept in the plan
  confirms this against ADR 0032 R2 (spec 095 FR-019). **Consequence**: decision 6's default (last write wins with a
  warning) depends on this proof (FR-013a). If it cannot be done without weakening those rules, inline steps meet
  stale bases through Elsa's own hop structure, the plain two-branch `count + 1` gives `1` in ordinary inline
  workflows, and the finding goes to #3411, which reopens the default (and decision 10) before this spec is approved.
  The PoC therefore runs first, before the commit-rule work is built on the default.
- **Open question B — write-history physical storage** (ADR 0092 decision 13 / reviewer Q12). Derived from checkpoint
  commits vs. extra rows, chosen by measurement against large payloads and hot loops under ADR 0032, under the fixed
  invariants that durable metadata is mandatory, every intermediate write is preserved, and the value a lost-update
  warning overwrote is retained. Mandatory metadata is never optional regardless of the choice.

## Assumptions

- The baseline is ADR 0092 at `a356aa9cf` (#3411); the amendments it makes to ADR 0045 §3/§4, ADR 0048 §4 and ADR 0090
  §2/§6/§7 apply as stated. If #3411 is revised before agreement, this spec is rechecked.
- Reviewer questions 3 and 8 are resolved as ADR 0092 at `a356aa9cf` states them (last write wins with a warning by
  default, `Fault` by opt-in; suspended keeps base, no resume refresh). The remaining reviewer questions resolve as ADR
  0092 proposes; where they do not, this spec is rechecked.
- Where the engine cannot tell which read a write derived from, the write binds to the **oldest in-use dependency** —
  the conservative direction, since a false lost update costs a warning by default while a missed one is silent. (Spec
  engineering determination; no ADR position.)
- Read-set storage ships straightforwardly (per invocation / per attempt) and is compacted only if the *Open question B*
  measurement requires it; it is not pre-optimized for loop iteration count. (Spec engineering determination.)
- `Merge` and `Reduce` still overwrite like `Set`; a merge policy (decision 14) and general script/C# writes (A-3) are
  out of scope.
