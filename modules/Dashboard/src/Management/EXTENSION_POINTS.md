# Dashboard extension points

`Elsa.Studio.Dashboard.Core` owns the contracts and defaults. `Elsa.Studio.Dashboard.Management` connects them to CShells. See the [domain guide](../README.md) for composition and the linked source for exact signatures. Implementations are internal and scoped unless explicitly described otherwise.

## Overridable contracts

| Contract / signature authority | Kind / layer | Default, lifetime and dependants |
| --- | --- | --- |
| [`IDashboardQueryService`](../Core/Query/DashboardQueryContracts.cs) | Replacement, Core | `DashboardQueryService`, scoped; native discovery/validate/execute/drill. API/resource validation/authoring consume it. Exactly one. |

Saved definitions use scoped services `IDashboardResourceService` (`DashboardResourceService`), `IDashboardDefinitionValidator` (`DashboardDefinitionValidator`, or the fail-closed unavailable fallback for standalone resource composition) and `IDashboardResourceStore` (`EfDashboardResourceStore<TContext>` in the EF package). The host supplies the actor context and audience directory. `Elsa.Studio.Dashboard.Api` provides their HTTP defaults. `Elsa.AI.Dashboard` adds optional assistant authoring. Resource operations use current access/CAS and store definitions only, never result caches or transcripts.

Use deliberate replacement registrations preserving current authority, cancellation, domain errors, bounds and identity. Management's shell initializer rejects duplicate registrations for every replacement above, including when the feature is composed without the API. It requires its query, resource and definition-validator registrations; actor, audience, persistence and authoring remain optional for query-only composition. The native API and the optional assistant authoring are separate modules. A caller attachment never supplies identity authority.

## Implementable contributor interfaces

All four are additive scoped **Sources**, layer **Core**. Their exact async signatures, cancellation and `Ownership: IReadOnlyCollection<DashboardDatasetOwner>` are defined in [DashboardQueryContracts.cs](../Core/Query/DashboardQueryContracts.cs). Register through `TryAddEnumerable(ServiceDescriptor.Scoped<TContract,TSource>())`; do not add another aggregator or central dataset registry.

| Contributor / method | Named event / single fan-in | Implementations |
| --- | --- | --- |
| `IDashboardDatasetExtension.CollectAsync(DashboardDatasetsCollecting, CancellationToken)` | `DashboardDatasetsCollecting` / `CollectDashboardDatasets` | `WorkflowDashboardQuerySource`, `Elsa.Workflows.Dashboard.Queries` (cross-domain); `ProcessingDashboardSource`, `Acme.Processing` (cross-domain independent reference example). |
| `IDashboardQueryValidationExtension.ValidateAsync(DashboardQueryValidating, CancellationToken)` | `DashboardQueryValidating` / `ValidateDashboardQuery` | Same source modules; source meaning/authority supplements generic structural validation. |
| `IDashboardQueryExecutionExtension.ExecuteAsync(DashboardQueryExecuting, CancellationToken)` | `DashboardQueryExecuting` / `ExecuteDashboardQuery` | Same source modules; authorize records/fields/aggregate before computation, order or pagination. |
| `IDashboardQueryDrillExtension.DrillAsync(DashboardQueryDrilling, CancellationToken)` | `DashboardQueryDrilling` / `DrillDashboardQuery` | Same source modules; recompute current authorized membership and bound periods/cursors. |

Each method returns `ValueTask`. [The four aggregators](../Core/Query/DashboardQueryHandlers.cs) are registered once by [AddDashboardQueries](../Core/Query/DashboardQueryRegistration.cs) using `TryAddEventHandler`. Every contributor declares module/dataset ownership; duplicate claims fail even if a claimant would withhold discovery. A source cannot take over another dataset silently.

## Events

[DashboardQueryEvents.cs](../Core/Query/DashboardQueryEvents.cs) defines the named Core `IEvent` types. Payload collections are initialized/get-only and mutable only for contribution. Delivery uses the existing Sequential inline publisher: source failure propagates through the owning domain boundary and cannot become empty discovery or a partial successful aggregate.

| Event | Payload | Single aggregator | Publication site |
| --- | --- | --- | --- |
| `DashboardDatasetsCollecting` | `Scope: DashboardRequestScope`; `Datasets: ICollection<DashboardDatasetDeclaration>` | `CollectDashboardDatasets` | [DashboardQueryService.DiscoverCoreAsync](../Core/Query/DashboardQueryService.cs), before catalog validation. |
| `DashboardQueryValidating` | `Query: DashboardQueryContext`; `Results: ICollection<DashboardQueryValidation>` | `ValidateDashboardQuery` | [DashboardQueryService.PrepareAsync](../Core/Query/DashboardQueryService.cs), after generic shape/support/parameter/period resolution. |
| `DashboardQueryExecuting` | `Query: DashboardQueryContext`; `Limits: DashboardQueryLimits`; `Results: ICollection<DashboardQueryResult>` | `ExecuteDashboardQuery` | [DashboardQueryService.ExecuteAsync](../Core/Query/DashboardQueryService.cs), after current validation. |
| `DashboardQueryDrilling` | `Query: DashboardQueryContext`; `Request: DashboardDrillRequest`; `Limits: DashboardQueryLimits`; `Results: ICollection<DashboardQueryResult>` | `DrillDashboardQuery` | [DashboardQueryService.DrillAsync](../Core/Query/DashboardQueryService.cs), after current validation and descriptor/period binding. |

Query/result records and scope live in [DashboardQueryModels.cs](../Core/Query/DashboardQueryModels.cs); `DashboardQueryLimits` holds the limits (design record: [query contract](https://github.com/elsa-workflows/elsa-foundation/blob/0ca147264ba72bca1bfa7b8a6e8aae30e52f418d/specs/1217-ai-dashboards/contracts/query.md)). The planned assistant authoring profile discloses declarations/definitions only. Future model-visible source facts require a separately reviewed original-evidence contract.

The independently packaged [Acme Processing module](../../../Examples/src/Acme.Processing/Module/EXTENSION_POINTS.md) now implements the four contributor contracts using only public Core contracts. It owns business fields/record access and adds no Workflow or central-query branch.
