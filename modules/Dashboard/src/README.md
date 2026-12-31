# Saved questions and dashboards

Dashboard defines validated module-owned queries and saved definition resources alongside Studio Home. It supplies the query and resource management, the native API and EF definition persistence.

## Embedding without a shell

Install `Elsa.Studio.Dashboard.Core`. Import `Elsa.Studio.Dashboard.Core` and `Elsa.Studio.Dashboard.Core.Query`, then register the services your host needs.

| Registration | What the host supplies |
| --- | --- |
| `services.AddDashboardQueries()` | An `IInlineEventPublisher` that awaits all handlers. Add dataset contributors for the sources you want to query. |
| `services.AddDashboardResources()` | An `IDashboardResourceStore`. Without a validator the service refuses question validation and disclosure. This extension moved from `Elsa.Studio.Dashboard.Management.Resources` to `Elsa.Studio.Dashboard.Core`. |
| `services.AddDashboardManagement()` | The publisher and store above. The query service validates saved questions. |

Pass a trusted scope or actor to each operation. To replace a default, call `UseDashboardQueryService<T>()`, `UseDashboardResourceService<T>()` or `UseDashboardDefinitionValidator<T>()` before or after adding the defaults. Each selection is scoped. A second explicit selection fails. After all registrations, call `services.ValidateDashboardManagement()` for the combined setup to catch missing defaults and conflicting host registrations before building the provider.

## Native composition

`StudioDashboardManagement` calls the same registration and validates it during shell initialization. It supplies one scoped `IDashboardQueryService`, structural and visualization validation, bounded read concurrency, resource authorization and definition validation. The [definition store](Persistence/EntityFrameworkCore/README.md) adds conditional durable definitions and history. Dataset modules contribute declaration, validation, execution and drill through the [named extension points](Management/EXTENSION_POINTS.md). No dataset-specific branch belongs in generic management.

A host must supply its trusted actor context, audience directory and durable resource store for the native API. [StudioDashboardApi](Api/README.md) diagnoses missing or duplicate required registrations. An absent dependency does not grant access. A source authorizes records, fields and aggregate operations before computation, ordering or pagination. Missing or duplicate dataset ownership fails closed.

No module source or HTTP route is enabled by adding this package alone. Home keeps its existing widgets and layout preferences. Native queries do not invoke a provider; the optional authoring implementation delegates to the assistant through the SDK-free Core contract.

## Qualification

The code defines the behavior. The design records are the [query contract](https://github.com/elsa-workflows/elsa-foundation/blob/0ca147264ba72bca1bfa7b8a6e8aae30e52f418d/specs/1217-ai-dashboards/contracts/query.md) and [resource contract](https://github.com/elsa-workflows/elsa-foundation/blob/0ca147264ba72bca1bfa7b8a6e8aae30e52f418d/specs/1217-ai-dashboards/contracts/resources.md). Query and composition tests verify generic semantics with controlled module contributions.
