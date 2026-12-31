# Workflow dashboard queries

Reference `Elsa.Workflows.Dashboard.Core` for the portfolio and retained run health queries.
An embedded host authorizes the caller and supplies the trusted tenant before querying.
The HTTP feature checks `workflows/dashboard:read` and takes the tenant from the authenticated identity.

## Plain DI

```csharp
using Elsa.Workflows.Dashboard.Core;
using Elsa.Workflows.Dashboard.Core.RunHealth;
using Microsoft.Extensions.DependencyInjection;

var services = new ServiceCollection();
services.AddWorkflowDashboard();
await using var provider = services.BuildServiceProvider(validateScopes: true);
await using var scope = provider.CreateAsyncScope();
var health = scope.ServiceProvider.GetRequiredService<IWorkflowRunHealthService>();
```

All four services below are scoped. Register a replacement before `AddWorkflowDashboard()`.
The defaults use the host's `TimeProvider` when present. Invalid queries raise
`WorkflowDashboardQueryException`.

## Portfolio

- `IWorkflowPortfolioService` counts definitions, publications, drafts and validation failures.
  When a reader is available, register `IInlineEventPublisher` for draft validation. Set a positive
  `WorkflowPortfolioOptions.MaximumConcurrentValidations` to limit parallel validation.
- `IWorkflowPortfolioDataSource` reads counts and streams `IWorkflowDefinitionDraft` values for a single tenant.
  Choose a reader with `UseWorkflowPortfolioDataSource<TSource>()` before or after
  `AddWorkflowDashboard()`. Selecting the same reader again is safe. Selecting a competing
  reader throws. Without a reader, the portfolio reports unavailable.

For the EF reader, register the Design and Runtime artifact EF backends first, then call
`AddWorkflowPortfolioEntityFrameworkCore()`. The reader uses their existing contexts.

## Run health

- `IWorkflowRunHealthService` validates the time interval and time zone and returns bucketed counts.
- `IWorkflowRunHealthDataSource` returns only runs the caller may inspect. The default needs
  `IWorkflowRetainedRunSource` and `IActivityInspectionContextAsync`. Missing dependencies
  or a refusal for every matching run produce an unavailable result. A genuinely empty interval
  with an available reader returns zero counts.

## Optional HTTP and CShells

Enable `WorkflowsDashboardRetained` for the two HTTP routes. It calls the same registration.
Enable `WorkflowsDashboardPortfolioEntityFrameworkCore` separately to select the EF reader.
