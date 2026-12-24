# Primitive release owner extension points

This optional adapter specializes the actual [primitive module](../Elsa.Activities.Primitives/README.md) through Releases.Core.
It reads the pinned registration and does not reference the module.

| Strategy | Contract / layer | Signature and identity | Registration / callers / replacement |
|---|---|---|---|
| `PrimitiveReleaseOccurrenceInspector` | `IReleaseOccurrenceInspector` from Releases.Core | `ValueTask<ReleaseOccurrenceFacts> InspectAsync(ReleaseSemanticSite site, IReleaseContentReader content, CancellationToken cancellationToken = default)`; `Identity` is `elsa.primitive-release-profile/1`; `SupportedSites` claims the `Elsa.WriteLine` at `runtime.registered-activity/1` | Scoped `TryAddEnumerable` by `ActivitiesPrimitivesReleaseVerificationFeature`; the semantic builder/verifier dispatch it for exact captured sites. Replace the selected registration explicitly; duplicate claims fail registry composition. No default owner or event is introduced. |

Feature `ActivitiesPrimitivesReleaseVerification` depends on `WorkflowReleaseRuntime` and `ActivitiesPrimitives`.
It contributes the owning activity-module prerequisite and supplies no persistence, compiler or activation service.
