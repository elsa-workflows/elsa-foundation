# Extension points — activity graph Runtime consumer

This project owns the Runtime consumer for compiled reusable activity graphs. The canonical behavior and boundary are specified by [spec 221](../../../../../specs/221-reusable-activity-definitions/spec.md) and its [provider/runtime contract](../../../../../specs/221-reusable-activity-definitions/contracts/provider-runtime-seams.md).

## Registration inventory

| Contribution | Stable identity | Registration | Status |
|---|---|---|---|
| Graph activity Runtime consumer | `elsa.graph-activity` | `IRuntimeActivityConsumerCapability` from `GraphActivitiesRuntimeHostingFeature` | Implemented |
| Complete activity | `Elsa.Activities.Graph.Runtime.Activities.Complete` | registered activity (input `outcome`, a literal `outcomes` list, or a `computedOutcome` expression checked at run time, spec 1248); returns a `BodyExit` effect per outcome, which the kernel applies at the nearest reusable-activity boundary ([spec 237](../../../../../specs/237-graph-boundary-completion/contracts/complete-activity.md)) | Implemented |

The Runtime consumer may reference only Activity/Workflow Runtime contracts and models. It must not reference Activity Design, Workflow Design, Publishing, the graph Design provider, Elsa 3 compatibility projects, or concrete persistence providers.

## Implementable contributor interfaces

- `IRuntimeActivityConsumerCapability` advertises the stable consumer/schema pair used by publication preflight.
