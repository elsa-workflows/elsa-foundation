# BPMN Engine

## Status

Active. Reactivated on 14 October 2026 as a named owner exception to
[ADR 0080 D0](../adr/0080-elsa-4-simplification-decisions.md#d0--focus).

Elsa 4.0 does not run BPMN ([ADR 0099](../adr/0099-workflow-runtime-is-built-on-an-actor-foundation.md)); the delivery history below
describes the removed runtime.

## Area

Executable BPMN 2.0 support: the `BpmnProcess` composite activity, BPMN XML and BPMNDI interchange, the runtime
seams the engine consumes, and the shared `valence-works/bpmn` library that holds the BPMN semantics for both
Elsa 3 and Elsa 4.

## Steward(s)

Sipke plus the active BPMN control-room session and its worker agents.

## Purpose

Make Elsa's BPMN support competitive with a Camunda 7-class engine. BPMN stays an Elsa composite activity next
to Flowchart, not a replacement for it. Models authored elsewhere import and run with the same meaning, or are
refused. The platform capabilities BPMN needs, such as job workers, user tasks, message correlation and FEEL,
are built as general Elsa modules that Flowchart can use too.

## Decisions (13 October 2026)

1. **One semantics core.** Elsa 4 moves onto `Bpmn.Semantics`, the package Elsa 3 already ships on, and its
   own token engine is deleted (ADR 0063).
2. **FEEL plus Zeebe mapping.** FEEL becomes an Elsa expression provider. `zeebe:` task definitions, IO
   mappings and timers map into Elsa bindings. Simple Camunda 7 JUEL is translated; the rest is refused.
3. **Camunda 7-class throughput on a single node.** An explicit target is set together with Runtime
   Efficiency, and no partitioned execution is designed for now.
4. **Refuse rather than degrade.** An imported model whose meaning would change does not publish.

## In scope

- The BPMN runtime module (`modules/Bpmn/src/`) and its interchange adapter.
- Upstream changes to `valence-works/bpmn` that the engine needs, and the package bumps that consume them.
- Studio BPMN authoring and run views (`studio/`).
- Designs for the platform modules BPMN depends on: job workers and external tasks, user tasks and forms,
  message correlation with buffering, and connectors.

## Out of scope

- An operator console. That belongs to Valence Control.
- Zeebe wire-protocol compatibility, CMMN and analytics.

## Delivered Foundation adoption

[#2735](https://github.com/elsa-workflows/elsa-foundation/issues/2735) delivers the ordered parity
[PR #3335](https://github.com/elsa-workflows/elsa-foundation/pull/3335), adoption
[PR #3338](https://github.com/elsa-workflows/elsa-foundation/pull/3338) and accepted
[ADR0063](../adr/0063-bpmn-moves-to-a-host-agnostic-library.md). Adoption main438001406 has
[actual upgraded-host/Studio and exact-main check evidence](https://github.com/elsa-workflows/elsa-foundation/blob/78ada525487368fbbedbf25f1e3fa4016330ea29/specs/1006-bpmn-library-adoption/evidence/resulting-main-qualification.md).
Foundation consumes released0.5.0 semantics and removes the duplicate engine with compatibility
and deletion guards. Broader BPMN import/production objectives below remain open.

The general user-task/forms dependency is implemented by
[Program #3688](https://github.com/elsa-workflows/elsa-foundation/issues/3688) /
[PR #3691](https://github.com/elsa-workflows/elsa-foundation/pull/3691).
[Resulting-main qualification](https://github.com/elsa-workflows/elsa-foundation/blob/0ca147264ba72bca1bfa7b8a6e8aae30e52f418d/specs/1196-user-tasks/resulting-main-qualification.md)
includes a published native User Task worker surviving a host restart and returning its selected
action/data once through the existing BPMN child-result contract. This adds no BPMN token semantics
and does not close the remaining import or production objectives.

## Active objectives

- [#3597](https://github.com/elsa-workflows/elsa-foundation/issues/3597): complete optional bpmn-js authoring
  with seamless editing of the same process in both full-toolbox canvases and the shared Elsa inspector.
  The representative prototype is qualified only on its recorded schema1 source. Production remains
  unmerged and unqualified. After the owner closed aggregate PR #3950, the
  [spec1224 delivery sequence](https://github.com/elsa-workflows/elsa-foundation/blob/2e994579112fb01293ac4055591416990131a8bb/specs/1224-optional-bpmn-js-editor/delivery-slices.md) resubmits
  coherent reviewable slices while preserving complete native configuration, identities, history and DI.
  Current execution admission remains separate from full-spec execution-model delivery; this feature
  does not resume any other owner's paused stream or introduce a replacement engine.
- [#2736](https://github.com/elsa-workflows/elsa-foundation/issues/2736): refuse to import or publish BPMN whose
  meaning changed on import.
- Library follow-ups: [valence-works/bpmn#27](https://github.com/valence-works/bpmn/issues/27) (cycles that
  never wait). [valence-works/bpmn#26](https://github.com/valence-works/bpmn/issues/26) shipped in 0.3.0.

## Linked surfaces

- Gap analysis and roadmap: https://claude.ai/artifact/7mh6yzenWfMvt8smFCnHL6
- Earlier program record: [docs/plans/bpmn-phase2-events-tier.md](https://github.com/elsa-workflows/elsa-foundation/blob/78ada525487368fbbedbf25f1e3fa4016330ea29/docs/plans/bpmn-phase2-events-tier.md)
  (Phases 1 to 3).
- [ADR 0063](../adr/0063-bpmn-moves-to-a-host-agnostic-library.md) and the `valence-works/bpmn` repository.

## Removal or completion conditions

Complete when Elsa 4 runs on the shared semantics core, imported models are refused instead of silently
degraded, and the platform-module designs are either built or explicitly dropped.
