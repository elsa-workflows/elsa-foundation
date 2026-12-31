# Decisions Design

Resolve the scoped `IDecisionAdministration` service to manage assets, publish decisions and run saved tests.
Both `DecisionsDesignFeature` and plain DI register the same protected entry point. Register the compiler,
evaluator, persistence provider and access policy in the host. Missing authority or storage reports unavailability.

Each method checks entry permissions before calling the selected implementation. Use `administration.Can`
to preview that entry decision. Calling the method checks current grants again. Access to sensitive data still depends on the loaded record and current grants.

## Selecting an access policy

`IDecisionAccessPolicy` receives a trusted caller, the operation and its resource. The HTTP adapter supplies a default through `AddDecisionsDesign<HttpDecisionAccessPolicy>()`. It checks the normalized principal and the current permission. A host can select its own scoped policy before or after adding the adapter.

```csharp
services.AddDecisions();
services.AddDecisionsDesign();
services.UseDecisionsAccessPolicy<HostDecisionPolicy>();
services.ValidateDecisionsDesign();
```

Use `UseDecisionsAccessPolicy<TPolicy>()` once. It accepts either order. If you register an unkeyed policy directly, do so before adding Design or replace its descriptor explicitly. Adding another policy leaves two registrations and fails validation. Keyed policies are independent. An application evaluating an artifact without protected asset access can call the Core evaluator directly.

## Source and evaluation

Source is authoritative XML retained verbatim. An update supplies a complete expected-revision source replacement; the normal table editor patches the retained document instead of rebuilding a reduced model. Well-formed unsupported XML can be retained and downloaded with source permission, while compiler eligibility remains separate and publication refuses unsupported semantics. Malformed XML, DTDs, excessive size/depth and invalid source revisions are refused. Metadata-only edits retain the supplied original source bytes.

A test copies exact candidate and case revisions into request memory and evaluates synchronously under a shared one-million-operation budget. It then atomically writes one completed receipt. There is no accepted pending test job, recovery coordinator or scheduler. Existing completed operations replay before mutable case reads; otherwise changed/deleted original revisions conflict. Concurrent equivalent pure computation is harmless and receipt uniqueness chooses one result.

Completed history keeps identities, hashes and safe comparisons by default. Detailed expected/actual values and original case inputs are returned transiently to authorized callers; retaining them requires the host's `RetainDetailedTestHistory` opt-in. Summary-only replay reports `hasDetailedPayload=false` and never reconstructs deleted details by evaluation. Protected history checks current sensitive-value permission; deleting a run keeps only its operation tombstone and cannot recreate its payload. Case and published-version sensitivity is captured independently of later draft changes.

No event handler, background task or recurring cleanup is registered. See [extension points](EXTENSION_POINTS.md), [profile](../../../../docs/reference/decisions-dmn-profile.md) and [execution integration](https://github.com/elsa-workflows/elsa-foundation/blob/2e994579112fb01293ac4055591416990131a8bb/specs/1195-business-decisions/contracts/execution-integration.md).
