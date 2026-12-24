# Program Goals

Program goals are mid-term buckets of related short-term objectives. They are coordination surfaces for architects, engineers, and agents; they are not quality gates, glossary definitions, generated facts, or task-runner instructions.

Use this directory to see which larger efforts are active, who is stewarding them, what work is currently in scope, and where the supporting reports/specs/branches live. Keep one file per goal bucket to reduce merge conflicts.

## Planner Role

This directory is the shared backlog and planner for durable work in `elsa-foundation`. Reports may surface findings, concerns, and candidates, but planned durable work should be added to, moved between, completed in, or dropped from the relevant program-goal bucket.

Use reports as evidence and inventory. When a report finding becomes planned work, select or create the right bucket, add the item there, and update the bucket when the work is done. If the work should not become part of a named mid-term goal, mark the program-goal state as `none/free-flow` instead of inventing a bucket.

## Program Goal State

Before substantial planning, "what next" ranking, roadmap/drift review, or multi-session handoff, identify the current program goal state when it is unclear.

Valid states:

- A named program-goal bucket from this directory.
- `none/free-flow`: no active program goal; the user is exploring, developing, researching, or planning without a mid-term coordination bucket.
- `unknown/not-assessed`: temporary state before the agent has enough context to decide whether a named bucket or `none/free-flow` applies.

Do not invent a named program-goal bucket just because one is missing. Propose creating or selecting a bucket only when the work is forming a mid-term coordination surface that would help future agents, architects, or engineers. Otherwise keep the state `none/free-flow` and let the normal source-of-truth layer carry the result.

## Registry

| Goal | Status | Area | Steward(s) | Current focus |
|---|---|---|---|---|
| [Foundation/Studio Consolidation](https://github.com/elsa-workflows/elsa-foundation/issues/2501) | Active; priority one | Essentials, Extensions and Studio in Foundation | Sipke | Isolated rehearsal and qualification under #2510 from captured copies; live cutover remains gated |
| [Elsa 4 Website and Documentation](https://github.com/elsa-workflows/elsa-foundation/issues/2495) | Active in parallel | Foundation-owned documentation and GitBook | Sipke | #2498 source setup and hosted qualification; preserve Elsa 3 publishing |
| [Elsa 4 Simplification](elsa-4-simplification.md) | Active | Whole product: tests, API, language, structure, docs | Sipke | Program #2559, ADR 0080 |
| [BPMN Engine](bpmn-engine.md) | Active; owner exception, 14 October | BPMN composite, interchange, shared `valence-works/bpmn` core | Sipke | Released-semantics adoption #2735 delivered; import safeguards #2736 remain open |
| [Elsa 3.8/3.9 Parity](elsa3-parity.md) | Active; owner exception, 15 October | Identity administration, then tenancy, Elsa 3 import, operations, modules | Sipke | Program #2771, ADR 0085; Phase 1 users and roles |
| [Studio Expression Developer Experience](studio-expression-developer-experience.md) | Active; owner authorization, 23 October | Studio activity-input code authoring and Foundation expression tooling | Sipke | Program #2310; plan #2367 and the permission-hash fix first; milestones 2 and 3 wait on the #3204 read-model ADR |
| [Weaver across Studio](weaver-across-studio.md) | Active; owner authorization, 29 October | Module-owned assistant context, tools, review and effects across Studio | Sipke | Program #3428; M0–M3 complete, M4 module support (#3443, [spec 1203](../../specs/1203-weaver-module-support/spec.md)) current; Project #65 |
| [Elsa Agents](elsa-agents.md) | Paused; owner decision, 9 November (6 November pause confirmed) | Reusable agents, native/BPMN integration and bounded teams | Sipke | Program #3519 parked with its open epics #3524–#3527; resume by owner instruction |
| [External authentication and OIDC connections](https://github.com/elsa-workflows/elsa-foundation/issues/3579) | Active; end-to-end owner authorization, 4 November (recorded 9 November) | Elsa 3 identity parity: external login, managed OIDC connections, identity isolation #2848 | Sipke | Feature #3579 under parity Program #2771; PR #3806 to be resubmitted in reviewable slices |
| [Standalone triggers and workflow subscriptions](https://github.com/elsa-workflows/elsa-foundation/issues/3582) | Active; end-to-end owner authorization, 5 November (recorded 9 November) | Independently managed triggers, subscriptions pinned to serving publications, resource-owned invocation authority | Sipke | Feature #3582, spec 1217; PR #3912 to be resubmitted in reviewable slices |
| [Durable messaging](https://github.com/elsa-workflows/elsa-foundation/issues/3583) | Active; end-to-end owner authorization, 5 November (recorded 9 November) | Durable message inbox with business correlation and per-definition delivery | Sipke | Feature #3583, spec 1216; PR #3904 to be resubmitted in reviewable slices |
| [Standalone background jobs](https://github.com/elsa-workflows/elsa-foundation/issues/3586) | Active; end-to-end owner authorization, 5 November; scoped `Elsa.Jobs` domain adoption 6 November (recorded 9 November) | Durable job runner with standalone hosting, workflow integration and scoped pause | Sipke | Program #3586, spec 1218, ADR 0096; PR #3909 to be resubmitted in reviewable slices |
| [Workflow releases and environment promotion](workflow-release-promotion.md) | Active; end-to-end owner authorization, 5 November (recorded 9 November) | Immutable releases and promotion through Studio and CI, preserving ADR 0043 start authority | Sipke | Program #3590, spec 1225; reviewed foundation slices landing; concrete owners and complete promotion milestones remain open |
| [Optional bpmn-js editor](bpmn-engine.md#active-objectives) | Active; end-to-end owner authorization, 5 November (recorded 9 November) | Optional bpmn-js canvas in Studio with seamless editor switching | Sipke | Feature #3597; spec1224 resumes the closed PR #3950 as reviewable slices; production acceptance pending |
| [AI-authored dashboards](https://github.com/elsa-workflows/elsa-foundation/issues/3604) | Completed; implementation and resulting-main qualification, 13 November | Personal and shared dashboards with saved queries and configurable visuals, one model-agnostic authoring implementation over Weaver | Sipke | Feature #3604; [delivery evidence](https://github.com/elsa-workflows/elsa-foundation/blob/78ada525487368fbbedbf25f1e3fa4016330ea29/specs/1217-ai-dashboards/evidence/2026-11-13/README.md), finishing [PR #4444](https://github.com/elsa-workflows/elsa-foundation/pull/4444) |
| [Timeline workspace and run history](https://github.com/elsa-workflows/elsa-foundation/issues/3849) | Active; end-to-end owner authorization, 5 November (recorded 9 November) | Timeline run view in Studio and durable semantic run history in the runtime | Sipke | Feature #3849, spec 1211; PR #3850 to be resubmitted in reviewable slices |
| [Elsa 4 StateMachine](state-machine.md) | Active; owner authorization, 4 November; design first | Generic root/nested hierarchical and parallel state machines, Studio and durable execution | Sipke | Program #3815; establishment #3826, then M0 contract #3820 before production implementation |
| [Activity Data Selection](activity-data-selection.md) | Active; Foundation first, one implementation worker | Eligible activity-input data selection and causal result bindings | Sipke | Program #3882; research #3884 and production agreement #3885 closed; Foundation #3922 / PR #3948 (T004–T010 integration, qualification and review); reuse #3094 afterward |
| [Entity-aware Integrations](entity-aware-integrations.md) | Active; owner authorization, 6 November; research/design first | Optional source metadata, record references, operations/events and authoring | Sipke | Canonical #3608; service connections first; source proof before production design agreement; record backend explicitly follows in #3916 |
| [Clean-slate execution kernel](clean-slate-kernel.md) | Active; owner goal, 12 November; recorded 17 November | The execution core: actor runtime, durable actors, execution models, storage providers, the API read path and Studio's run views | Sipke | Program #4229, ADR 0099 (accepted with conditions: gate 2 design approval, 18 November, at `addffea7c850063d1ebe710b07866ff1640a93cb`, [verdict](https://github.com/elsa-workflows/elsa-foundation/issues/4229#issuecomment-6990560103), [conditions](clean-slate-kernel.md#gate-2-conditions)); next, release 1 from K1 |
| [Multi-tenancy](multi-tenancy.md) | Active; owner authorization, 11 November 2026 | Shared-database tenant isolation, identity, shared workflow definitions and four-provider GA qualification | Sipke; Codex coordinates | [Program #4131](https://github.com/elsa-workflows/elsa-foundation/issues/4131); reconcile ADR #4156 and tenant-aware identity before qualification |
| [Fixed-tenant embedding](embedding.md) | Active; owner authorization, 11 November 2026 | Workflow backend and selectable Studio authoring and operations in existing ASP.NET Core hosts | Sipke | [Program #4132](https://github.com/elsa-workflows/elsa-foundation/issues/4132); reconcile #4157 with #4156, #4152 and the GA package and reference-app scope |

The Active table above is the complete list of active programs; the eight rows recorded on 9 November 2026 carry owner authorizations given in issue comments between 4 and 6 November and are now recorded in ADR 0080 D0. The
[19 October owner amendment to ADR 0080 D0](../adr/0080-elsa-4-simplification-decisions.md#d0--focus) replaced the
former two-program cap and its run of named exceptions (11, 14, 15 and 18 October). A program is active only
when an owner amendment there names it and states its sequencing. Each authorization covers only its named
scope and reactivates nothing else; linked issues remain the charters and decision records. The goals below
retain their own status and decisions, including the 2026-11-21 review for parked work unless separately
superseded.

| Goal | Status |
|---|---|
| [Elsa 4 Contributor Experience](workspace-launch-readiness.md) | Parked |
| [Elsa Foundation Operating Model](elsa-foundation-operating-model.md) | Parked |
| [Runtime Execution Seam](runtime-execution-seam.md) | Historical objectives parked; its #2892 continuation closed 14 November, superseded by the [clean-slate kernel](clean-slate-kernel.md) |
| [Unified Execution](unified-execution.md) | Closed; Program #2892 closed 14 November, superseded by the [clean-slate kernel](clean-slate-kernel.md) #4229 |
| [Runtime Efficiency](runtime-efficiency.md) | Completed; Program #2531 closed 16 November; old-core objectives superseded by the kernel, M5 handed to #4229 |
| [Runtime Database Access](runtime-db-access.md) | Merged into Runtime Efficiency |
| [Runtime Throughput](runtime-throughput.md) | Merged into Runtime Efficiency |
| [Runtime Execution Evidence](runtime-execution-evidence.md) | Parked |
| [Workflow Incident Troubleshooting](incident-troubleshooting.md) | Delivered |
| [Native Compensation and Saga Recovery](native-compensation.md) | Delivered; Program #3035 closed 9 November, qualification a710adf26 |
| [Named Embedded Blocks](named-embedded-blocks.md) | Delivered; Program #3610 closed 16 November, [resulting-main acceptance](https://github.com/elsa-workflows/elsa-foundation/pull/4697#issuecomment-6930258874) |
| [Runtime Alterations](runtime-alterations.md) | Parked |
| [Groundwork Persistence Readiness](groundwork-persistence-readiness.md) | Completed |
| [EF Core Persistence](ef-core-persistence.md) | Completed |
| [Studio Hosting and Package Reuse](studio-hosting-package-reuse.md) | Completed; Program #3340 / final delivery receipt |
| [Workflow Library Organization](workflow-library-organization.md) | Completed; Program #3499 / delivery #3503 |
| [User Tasks](user-tasks.md) | Completed; Program #3688 / implementation #3691 / closeout #3706 |
| [Unified Workflow Authoring and Execution](unified-workflow-workspace.md) | Delivered; Program #3392 / final qualification #3399 |
| [Zero-EF Persistence](zero-ef-persistence.md) | Superseded |
| [Constitution Readiness](constitution-readiness.md) | Parked |
| [Code Reality And Test Maturity](code-reality-and-test-maturity.md) | Folded into Elsa 4 Simplification |
| [Modular Hosting Upstream Delivery](modular-hosting-upstream-delivery.md) | Parked |
| [Runtime Composition & Configuration](feature-composition-readiness.md) | Parked |
| [First-party REST API Consolidation](first-party-rest-api-consolidation.md) | Parked |
| [Workspace Split Readiness](workspace-split-readiness.md) | Parked |
| [Diagnostics Observability Readiness](diagnostics-observability-readiness.md) | Parked |
| [Elsa 4 Architecture Review Remediation](elsa-4-review-remediation.md) | Folded into Elsa 4 Simplification |
| [First-Request / Cold-Start Readiness](first-request-cold-start-readiness.md) | Superseded |

## Goal File Rules

- Keep program-goal files concise and amendable.
- Record active objectives and roadmap notes here instead of in `AGENTS.md`.
- Treat short-term roadmap notes as temporary coordination aids. When the units they name are implemented or captured in their normal source-of-truth layers, check the result against the program goal and remove, replace, or mark completed short-term objectives.
- Move items between buckets when a better owner emerges. Drop items when carrying them no longer helps; if the concern becomes important later, it can be rediscovered from reports, source evidence, or user intent.
- Link to reports, specs, maps, branches, and PRs instead of copying their content.
- If a goal becomes a ratified gate, move the gate to the constitution and leave a link here.
- If a goal becomes a repeatable workflow, move the workflow to `docs/skills/catalog.md` and leave a link here.
- If a goal is completed, paused, or superseded, update its status rather than deleting history immediately.

## Suggested Goal File Shape

- Status
- Area
- Steward(s)
- Purpose
- In scope
- Out of scope
- Active objectives
- Linked surfaces
- Current roadmap notes
- Drift / review notes
- Removal or completion conditions
