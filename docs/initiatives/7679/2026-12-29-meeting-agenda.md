# Backend maintainability · Alignment agenda

Use the [initial input](https://github.com/elsa-workflows/elsa-foundation/issues/7679#issuecomment-8182277359),
[Wave 0 evidence](https://github.com/elsa-workflows/elsa-foundation/issues/2559#issuecomment-8182439969)
and the [shared paths](https://github.com/elsa-workflows/elsa-foundation/issues/7553#issuecomment-8182308495).
The sole approver closed input early. This is a written agenda and proposed read-back.
It records no meeting, vote or approval of a commit.

| Anchor | Question | Proposed read-back |
|---|---|---|
| A1 · Capability boundaries | What should a developer need to rotate a secret? | A normal protected service call through plain DI. Keep the corresponding HTTP operation optional. Follow the capability name across projects. |
| A2 · Enforceable rules | What belongs on the initiative branch? | Decide the boundaries, update the binding guidance and prove the revised checks against positive and negative examples. Use a small rotation experiment to test feasibility. Keep the production rollout under the existing simplification program. |
| A3 · Parallel delivery | When may two modules move at once? | Complete Secrets first. Then require independent write scopes, stable shared contracts, one owner for each shared edit and verification of common consumers. A handoff can release part of a module. |
| A4 · GA boundary | Which work must finish before release? | Review and restructure the entire backend, including internals and tests. Verify the integrated actor worker and store. Keep the previously deferred actor-only migrations, standalone host and durable counter restart proof after 4.0. |

Record any change against the matching anchor on the [initiative board](https://github.com/elsa-workflows/elsa-foundation/issues/7679).
The [proposal set](kick-off.md) gives the scope and dependency order for review.
