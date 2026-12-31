<a id="workspace-launch-readiness"></a>

> **Parked until 2026-11-21** by [ADR 0080 D0](../adr/0080-elsa-4-simplification-decisions.md#d0--focus). No new child work until it is reactivated.

# Elsa 4 Contributor Experience

Status: Parked until 2026-11-21 (ADR 0080 D0). Before parking: technical delivery accepted; operational handover tracked in [#2428](https://github.com/elsa-workflows/elsa-foundation/issues/2428#issuecomment-6042085990). Evolved from Workspace Launch Readiness on 6 October 2026.

Area: human contributor onboarding and review across `elsa-foundation` and `elsa-foundation-studio`.

Steward: Sipke (product owner and accepted ongoing maintenance owner for both repositories; [owner decision](https://github.com/elsa-workflows/elsa-foundation/issues/2428#issuecomment-6033046110)). Final integration, review, verification and closeout are tracked in [#2428](https://github.com/elsa-workflows/elsa-foundation/issues/2428#issuecomment-6042085990). Repository reviewer coverage must be confirmed on scoped issues before it is promised.

Program: [Foundation #2416](https://github.com/elsa-workflows/elsa-foundation/issues/2416). Scheduling: [Project 56](https://github.com/orgs/elsa-workflows/projects/56). Requirements and decisions: [program PRD](https://github.com/elsa-workflows/elsa-foundation/blob/78ada525487368fbbedbf25f1e3fa4016330ea29/docs/plans/contributor-experience-program.md).

## Purpose

A new contributor can independently run Elsa 4, find suitable work, make and validate a change, and receive a helpful review without private maintainer knowledge or an AI subscription.

This is the successor to the first-user workspace handoff effort at this same path. Existing links and Git history are retained; the former bucket is not a second active queue. Architecture-tour and source-of-truth orientation remain useful parts of the human contributor path.

## In scope

- A short human entrance and verified backend/Studio source-development journeys.
- Clear contribution/validation guidance, genuinely available starter issues, and willing reviewer coverage.
- Discoverable support, ownership and active work.
- Tested server–Studio preview pairs and repeatable setup checks. Two unfamiliar-contributor trials remain deferred follow-up, not a current delivery blocker; no date is promised. Resume only after Sipke explicitly resumes them and two willing participants are available ([owner decision](https://github.com/elsa-workflows/elsa-foundation/issues/2428#issuecomment-6037784871)).
- Optional branch housekeeping is deferred in [#2427](https://github.com/elsa-workflows/elsa-foundation/issues/2427#issuecomment-6042012612); current settings, naming and publishing filters remain unchanged. Revisit only on a concrete owner-reviewed proposal.

## Out of scope

Broad constitution/architecture grooming, performance benchmark gates, silently relaxed merge gates, invented legal/support commitments, or age-only branch deletion. Runtime/product defects remain owned by their engineering program/spec and are linked here as dependencies. Personal operating preferences remain local.

## Delivery state

The technical milestones are accepted ([#2417](https://github.com/elsa-workflows/elsa-foundation/issues/2417#issuecomment-6041522835), [#2418](https://github.com/elsa-workflows/elsa-foundation/issues/2418#issuecomment-6041525600)). The preview checkpoint and release-event verification are recorded in [#2426](https://github.com/elsa-workflows/elsa-foundation/issues/2426#issuecomment-6041469774); cross-repository conduct publication is recorded in [#2483](https://github.com/elsa-workflows/elsa-foundation/issues/2483#issuecomment-6040760334). Operational handover and closeout tracking are recorded in [#2428](https://github.com/elsa-workflows/elsa-foundation/issues/2428#issuecomment-6042085990); record closeout only after final PR and resulting-main verification.

The [program issue](https://github.com/elsa-workflows/elsa-foundation/issues/2416) and its native children contain executable scope, current claims and evidence. The [Project](https://github.com/orgs/elsa-workflows/projects/56) presents scheduling; this file does not duplicate the live status ledger.

## Maintenance and routing

Sipke accepted ongoing maintenance ownership; the accepted roles, triggers and final closeout evidence are in the [#2428 handover packet](https://github.com/elsa-workflows/elsa-foundation/issues/2428#issuecomment-6042085990). Existing PR, CI and Maps gates remain authoritative. No new cadence or response-time SLA is promised.

- For setup, toolchain or guide changes, run the affected documented path and hosted checks; record outcomes on the owning issue. Before compatibility promotion, verify the immutable server/Studio pair and workflow; checkpoints are on demand.
- Route ordinary questions to Foundation Discussions Q&A, actionable work to the owning repository's Issues, and private security/conduct reports to the approved routes. Keep Project 56 aligned with issue state.
- Before advertising starter work, confirm scope, prerequisites and willing reviewer coverage.
- The two unfamiliar-human trials and unsigned/nonmember CLA observation remain unperformed deferred follow-up, not delivery or handover gates. Resume trials only when Sipke explicitly resumes them and two willing participants are available. Branch housekeeping remains open and deferred in [#2427](https://github.com/elsa-workflows/elsa-foundation/issues/2427); preserve current settings, naming and publishing filters, and revisit only through a concrete owner-reviewed proposal.

## Linked surfaces and history

- [Architecture tour](../architecture-tour.md), [skill catalog](../skills/catalog.md), and [issue-tracker workflow](../agents/issue-tracker.md).
- [Earlier workspace launch readiness review](https://github.com/elsa-workflows/elsa-foundation/blob/78ada525487368fbbedbf25f1e3fa4016330ea29/docs/reports/workspace-launch-readiness-review.md) and [agent maturity audit](https://github.com/elsa-workflows/elsa-foundation/blob/78ada525487368fbbedbf25f1e3fa4016330ea29/docs/reports/agent-maturity-audit.md) remain historical evidence, not current contributor proof.
- [First-user prompt options](../reference/first-user-prompts.md) remain optional assistance; they are not prerequisites for human contributors.
- [Unfinished-work inventory](https://github.com/elsa-workflows/elsa-foundation/blob/78ada525487368fbbedbf25f1e3fa4016330ea29/docs/reports/unfinished-work.md) and [program-goals registry](README.md).
- [Constitution Readiness](constitution-readiness.md) owns draft-section ratification; [Code Reality And Test Maturity](https://github.com/elsa-workflows/elsa-foundation/blob/4efe0661c6b85501f6f714c310576dcdca0a5eb6/docs/program-goals/code-reality-and-test-maturity.md) owns broader code verification.
- Historical [First-Request / Cold-Start Readiness](https://github.com/elsa-workflows/elsa-foundation/blob/4efe0661c6b85501f6f714c310576dcdca0a5eb6/docs/program-goals/first-request-cold-start-readiness.md) is superseded. Its performance measurement remains retired; applicable persistence/activation history is in [EF Core Persistence](https://github.com/elsa-workflows/elsa-foundation/blob/4efe0661c6b85501f6f714c310576dcdca0a5eb6/docs/program-goals/ef-core-persistence.md).

## Drift and completion

Keep the program focused on the path from repository choice to reviewed contribution. Reuse existing canonical docs instead of growing a parallel architecture manual. Current delivery is complete when nondeferred milestone evidence passes, five to ten genuinely available starter issues have reviewer coverage, both repositories publish the approved conduct policy and contact guidance with a verified confidential-reporting route, and ongoing checks/triage ownership has completed handover. Record closeout in the [#2428 handover packet](https://github.com/elsa-workflows/elsa-foundation/issues/2428#issuecomment-6042085990) only after final PR and resulting-main verification. The two unfamiliar-human trials remain unperformed deferred follow-up, not passed evidence or a delivery/handover blocker; resume only after Sipke explicitly resumes the trials and two willing participants are available ([owner decision](https://github.com/elsa-workflows/elsa-foundation/issues/2428#issuecomment-6037784871)).
