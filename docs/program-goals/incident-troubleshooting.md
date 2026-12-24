# Workflow Incident Troubleshooting

Status: delivered on 2026-10-04.

Area: workflow-runtime diagnostics and Foundation Studio operator triage.

Steward(s): Sipke plus the incident-troubleshooting program lead and bounded workers.

## Purpose

Make a run with incidents visibly actionable and provide a coherent journey from run list to affected activity/input and root cause. Preserve lifecycle policy while separating incident health from execution state.

## In Scope

- Structured causal association and failed-input evidence for scheduler/start-time failures.
- Authoritative incident-health summaries/filtering with existing permission/tenant scope.
- Shared designer node cues, run list/header visibility, nested incident navigation and clear diagnostic reading.
- Rebuilt normally composed studio/Workbench proof, regression protection and exact-head delivery gates.

## Out Of Scope

- New recovery/strategy policy or blanket workflow Faulted conversion.
- Expression-editor/IntelliSense work owned by Program #2310.
- Dashboard, authentication and authoring-toolbar redesign; performance measurement; production deployment.

## Delivered Objectives

1. [Program #2334](https://github.com/elsa-workflows/elsa-foundation/issues/2334) — lead, delivery and completion evidence.
2. [Epic #2335](https://github.com/elsa-workflows/elsa-foundation/issues/2335) — operator incident triage.
3. [Feature #2336](https://github.com/elsa-workflows/elsa-foundation/issues/2336) — recognize and diagnose activity incidents.

## Linked Surfaces

- [Project 54](https://github.com/orgs/elsa-workflows/projects/54): cross-repository scheduling/readiness/verification.
- [Specification](https://github.com/elsa-workflows/elsa-foundation/blob/e9dc08bb677e5f2712e0d9cc97eef0f23f20eb37/specs/192-incident-troubleshooting/spec.md): approved observable behavior.
- [QA assessment](https://github.com/elsa-workflows/elsa-foundation/blob/78ada525487368fbbedbf25f1e3fa4016330ea29/docs/reports/incident-troubleshooting/analysis-and-plan.md): original before-state screenshots and source investigation.
- [Runtime fault behavior](../runtime-fault-behavior.md): authoritative existing intervention/lifecycle policy.

## Roadmap and Completion

Establish additive backend contracts first; deliver dependent Studio triage against them; integrate and demonstrate the real undefined-variable scenario plus controls. Keep one integration/merge lane and no more than two implementation workers. Complete only after both repositories merge with green gates and real operator acceptance passes. Issue checkpoints record ownership and evidence; Project fields mirror them.

No existing goal owns this human-facing cross-repository outcome: Runtime Execution Evidence explicitly excludes Studio UI, and expression developer experience owns authoring assistance. This bucket therefore preserves those boundaries.

## Delivered outcome (2026-10-04)

Foundation [PR2371](https://github.com/elsa-workflows/elsa-foundation/pull/2371) merged as `dca9d07951f8b1f53245b21daaa6221e0913640a`; Studio [PR556](https://github.com/elsa-workflows/elsa-foundation-studio/pull/556) merged as `3ada1a540384c2de9d7af29dea0125e1dbd9a1a0`. Both normal merge gates and resulting-main CI passed; Foundation Maps passed. Real undefined-JavaScript dispatch, visible run/node health and exact incident/activity/input navigation passed, alongside nested/repeated/BPMN, healthy/history/unassociated, paging, keyboard/themes and responsive layouts. [Acceptance and final screenshots](https://github.com/elsa-workflows/elsa-foundation/blob/78ada525487368fbbedbf25f1e3fa4016330ea29/docs/reports/incident-troubleshooting/acceptance.md) distinguish real-host proof from compiled/synthetic controls and unavailable current Copilot review. All23 spec tasks are complete.

The completion criteria above are satisfied. [Lead QA issue2340](https://github.com/elsa-workflows/elsa-foundation/issues/2340) tracks the evidence follow-through and its resulting-main gate before public issue/Project closure. No deployment is included.
