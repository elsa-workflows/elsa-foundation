# Studio Expression Developer Experience

- **Status:** Active; owner authorization, 23 October 2026 ([ADR 0080 D0 amendment](../adr/0080-elsa-4-simplification-decisions.md#d0--focus)). First approved for end-to-end implementation on 2026-10-02.
- **Area:** Foundation Studio activity-input code authoring and Foundation expression tooling.
- **Stewards:** Sipke as product owner; the incoming program-lead session as delivery owner.
- **Program issue:** [Foundation #2310](https://github.com/elsa-workflows/elsa-foundation/issues/2310).
- **Project:** [Studio expression developer experience, project 53](https://github.com/orgs/elsa-workflows/projects/53).

## Purpose

Deliver syntax coloring and useful IntelliSense whenever an author selects an installed supported text syntax for an activity input. Make compact and expanded expression editing smooth, readable and helpful, with correct workflow scope and runtime-compatible assistance.

## Scope and ownership

Studio owns module/editor discovery, the shared CodeMirror presentation/session substrate, syntax-specific adapters, completion/help interaction and accessibility. Foundation owns language/runtime metadata, authoring scope, permission boundaries and authoritative validation. Existing Studio spec 094 and Foundation spec 143 remain the baseline to reconcile. Keep their module boundaries; do not create a second editor system.

Reference and structured expression types retain their appropriate editors. No runtime-value evaluation for completion, unsolicited language addition, unrelated editor replacement, or new performance-measurement program belongs in this bucket.

## Active objectives

1. Verify and protect normally composed studio/backend expression editing, adopting Studio #546's existing host-discovery fix.
2. Define installed-syntax conformance and align JavaScript editor grammar/help with runtime semantics.
3. Deepen JavaScript language/member/type assistance and Liquid interpolation/filter/tag assistance, with useful runtime-owned diagnostics.
4. Polish themed colors, compact previews, help panels, signatures, formatting, keyboard behavior and editing continuity; demonstrate the complete real workflow journey.

The incoming lead progressively elaborates these milestones into one cross-repository issue hierarchy and project queue after the next milestone's readiness check. No implementation leaf is assigned by this bootstrap. Keep one integration lane and bounded isolated workers; the program issue is the public record of state changes and evidence.

## Canonical surfaces

- [Product requirements](studio-expression-developer-experience/prd.md).
- [Decision log](studio-expression-developer-experience/decision-log.md).
- [Repository responsibility map](studio-expression-developer-experience/repository-responsibility-map.md).
- [Executable milestone validation](studio-expression-developer-experience/milestone-validation.md).
- [Assessment and staged delivery plan](https://github.com/elsa-workflows/elsa-foundation/blob/78ada525487368fbbedbf25f1e3fa4016330ea29/docs/reports/studio-expression-editing/assessment.md).
- [Independent source-audit findings](https://github.com/elsa-workflows/elsa-foundation/blob/78ada525487368fbbedbf25f1e3fa4016330ea29/docs/reports/studio-expression-editing/source-audit.md).
- [Restart checkpoint and current sequencing](#restart-checkpoint--2026-10-23).
- [Studio spec 094](https://github.com/elsa-workflows/elsa-foundation/blob/0ca147264ba72bca1bfa7b8a6e8aae30e52f418d/studio/specs/094-expression-code-intelligence/spec.md).
- [Foundation spec 143](https://github.com/elsa-workflows/elsa-foundation/blob/2e994579112fb01293ac4055591416990131a8bb/specs/143-expression-code-intelligence/spec.md).
- [Existing host-discovery fix, Studio #546](https://github.com/elsa-workflows/elsa-foundation-studio/pull/546).

## Readiness and completion

The user approved the complete assessment plan and requested a fresh implementation session. Retain CodeMirror and existing ownership boundaries. The choice of a deeper JavaScript language service is a bounded technical spike owned by the lead before milestone 3; it does not block baseline proof. Formatting must preserve behavior, including Liquid whitespace. Unsupported unknown shapes are reported honestly rather than treated as known errors.

The initial browser evidence is fixture evidence only. Full persisted-workflow integration remains unverified; the local backend stopped during the assessment. Revalidate current refs, composition and service availability before implementation and before claiming a gate.

Complete only after real studio/backend user journeys demonstrate every scoped milestone, applicable review/build/test/architecture/map gates pass, and the issue/project records contain the actual evidence. Do not substitute closed issue counts, synthetic fixtures or historical results for this outcome. Route any justified scope change through the program issue and owner decision where material.

## Readiness checkpoint — 2026-10-02

The requirements-interrogation gate passes for milestone 1. The product outcome, actors, repository boundaries, security posture, compatibility constraints, acceptance journey and validation strategy are fixed by the approved assessment, Studio ADRs 0002/0006, Studio spec 094 and Foundation spec 143. Discovery found no competing implementation. Studio #546 and #545 are merged prerequisites, not work to duplicate. The deeper JavaScript language-service technology remains safely deferred behind a bounded spike before milestone 3 because baseline integration, grammar conformance and local/runtime completion merging do not depend on it.

## Delivery scope checkpoint — 2026-10-06

The owner requests end-to-end delivery of all four milestones and explicitly removes only actual current-head Chrome+VoiceOver and Safari+VoiceOver observation from acceptance. Both remain **SKIPPED BY OWNER DECISION — NEVER PASSED**; native screen-reader behavior is a delivery limitation, not a passing result. See the [canonical decision](studio-expression-developer-experience/decision-log.md#2026-10-06--remove-native-voiceover-verification-from-delivery-acceptance).

Resume the existing Foundation/Studio specs, tasks and PR stack, preserving historical exact-head proof and avoiding competing implementations. Resolve stack integration and reverify affected heads; keep all other technical, review, keyboard, automated accessibility and runtime gates. Merge in dependency order, verify required green post-merge main and synchronize public completion records. (The earlier rule to keep PRs draft until explicit final owner acceptance is superseded; see the 2026-10-23 restart checkpoint.) No package publication or deployment is included. The program issue holds live evidence and ownership; earlier bootstrap checkpoints above remain historical.

## Restart checkpoint — 2026-10-23

The owner restarted the program on 23 October 2026 under the [ADR 0080 D0 amendment](../adr/0080-elsa-4-simplification-decisions.md#d0--focus).
Studio now lives in this repository under `studio/`, and the server in `foundation/`, `engine/` and `modules/`; the program's
records point there.

- **First units.** This plan (#2367) merges with current `main`. The expression-tooling permission-hash fix from
  #2373 (commit `f81be4be`) ships on its own as a small PR on `main`, because the authoring context it protects
  is broken on `main` today.
- **Gate for milestones 2 and 3.** #2378 (JavaScript tooling) and #2380 (Liquid help) are rebuilt on current
  `main` only after the [#3204](https://github.com/elsa-workflows/elsa-foundation/issues/3204) ADR decides how
  scripts read variables: declared parameters or ambient variables, and whether `get<Name>()` stays. That ADR is
  [ADR 0089](../adr/0089-scripts-read-variables-by-name-and-publish-pins-them-as-declared-parameters.md), which now governs
  milestones 2 and 3: authors read variables by name (`variables.X`), publish pins each read as a declared
  parameter, and `get<Name>()` leaves the runtime and the tooling. The rebuild starts once ADR 0089 is accepted. See the
  [decision log](studio-expression-developer-experience/decision-log.md#2026-10-23--gate-milestones-2-and-3-on-the-3204-read-model-adr).
- **Milestone 1.** The rest of #2373 is rebased separately onto the new layout; it is not part of this restart.
- **Review and merge.** Review and merge follow the [ADR 0080 D7](../adr/0080-elsa-4-simplification-decisions.md#d7--recurring-review-and-fix-routines) review loop as amended on 15 October (org-wide Issue Bus Lite): the Code Review app merges once a review round leaves nothing actionable and CI is green on the exact head. There is no separate owner acceptance before Ready or merge.
- The 6 October delivery-scope checkpoint above is historical. Its PR stack and evidence predate the move into
  this repository, and its heads must be reverified before any gate is claimed.
