# Elsa 3.8/3.9 Parity

## Status

Active. Created on 15 October 2026 as a named owner exception to
[ADR 0080 D0](../adr/0080-elsa-4-simplification-decisions.md#d0--focus). Program issue #2771, label `elsa3-parity`.

## Area

Identity administration first (users, roles, permissions, API keys, external OIDC sign-in), then tenancy, the Elsa 3
identity import, runtime operator controls and the Webhooks and User Tasks modules.

## Steward(s)

Sipke plus Elsa 4 Lead and its worker agents.

## Purpose

Make Elsa 4 do what Elsa 3.8 and 3.9 do, built the Elsa 4 way, so Elsa 3 users can move across without losing
features. Decisions: [ADR 0085](../adr/0085-elsa-3-parity-identity-administration-and-scope.md).

## In scope

- The identity management API and Studio Security area on the existing IAM contracts.
- External OIDC provisioning and several providers, with integrator policies assigning saved existing Elsa roles; the settings of a host can also map a claim to an existing role for one session. Mappings that save memberships are excluded.
- Request tenant resolution and the Elsa 3 identity import.
- Operator controls and the modules ADR 0085 D10 accepts.

## Out of scope

- Activity-surface gaps; #1152 keeps that record.
- StateMachine delivery belongs to the separately owner-authorized [StateMachine program #3815](state-machine.md)
  from 4 November 2026; its previous deferral is superseded only for that scope.
- MQTT (Elsa Integrations), LDAP (use an external IdP).
- Studio-rendered login (ADR 0085 D7).

## Active objectives

Phase 1, users and roles:

- #2773 permission vocabulary alignment (first).
- #2774 user store list, page, delete.
- #2775 API keys and applications.
- #2776 Studio sign-out.
- #2777 users API.
- #2778 roles and permissions API.
- #2779 privilege escalation and last-admin guards.
- #2780 Studio Users pages.
- #2781 Studio Roles pages.
- #2782 Studio permission gating.

Phase 2 external authentication/OIDC is active under the owner's 4 November 2026 scoped authorization:

- #3579 end-to-end external connection management and sign-in, adapted to Elsa 4; design/specification
  [1212](https://github.com/elsa-workflows/elsa-foundation/blob/2e994579112fb01293ac4055591416990131a8bb/specs/1212-external-authentication/spec.md).
- #2848 identity/token scope isolation was delivered separately through [PR #4018](https://github.com/elsa-workflows/elsa-foundation/pull/4018); preserve its current-main behavior while adapting the remaining feature integration.

Phase 1's remaining user/role administration work retains its existing issues and priorities. This feature adds
only the bounded lookup/delegation services it needs; it does not claim the full Phase 1 backlog delivered.

## Linked surfaces

- [ADR 0085](../adr/0085-elsa-3-parity-identity-administration-and-scope.md).
- Planning record and the 99-row assessment: [valence-works/strategy#8](https://github.com/valence-works/strategy/issues/8)
  (maintainers only).
- Related issues: #792 tenant-scoped tagging, #1653 Secrets HTTP journey, #2665 console panel 401 after sign-in.

## Current roadmap notes

Phase 2 is being delivered through #3579, including the explicit override amendment to ADR 0085 D3. Phases 3–5
retain their existing sequencing and are not activated by this authorization. The owner closed whole-feature PR #3806 on 9 November for resubmission as reviewable spec slices. Source preparation resumed on 12 November under a local-only hold. After targeted local qualification, the owner authorized latest-main reconciliation, reviewable sizing, stack publication, reviews, CI, merge and resulting-main verification on 14 November 2026; cloud infrastructure remains excluded. The replacement drafts begin with #4531, and the parent feature stays open through full delivery. Current acceptance is incomplete;
planning or token-isolation tests alone do not close the external-authentication feature.

The User Tasks portion of Phase 5 was delivered separately under owner-authorized
[Program #3688](https://github.com/elsa-workflows/elsa-foundation/issues/3688) and
[implementation #3577 / PR #3691](https://github.com/elsa-workflows/elsa-foundation/pull/3691).
Its [resulting-main qualification](https://github.com/elsa-workflows/elsa-foundation/blob/0ca147264ba72bca1bfa7b8a6e8aae30e52f418d/specs/1196-user-tasks/resulting-main-qualification.md)
records the general task/forms/API/Studio capability. This changes no other parity phase or priority.

StateMachine was revisited on owner demand on 4 November and routed to [Program #3815](state-machine.md),
with hierarchy and parallel regions both in its first-release scope. [ADR 0080 D0](../adr/0080-elsa-4-simplification-decisions.md#d0--focus)
and [ADR 0085 D10](../adr/0085-elsa-3-parity-identity-administration-and-scope.md#d10-non-identity-scope)
record that scoped change. #1152 remains the activity-gap inventory; this does not activate its other rows,
change parity sequencing or imply StateMachine implementation or import support.

## Removal or completion conditions

Complete when the identity phases (1–3) have shipped and the remaining accepted rows are either built or explicitly
dropped.
