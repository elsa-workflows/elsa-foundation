# Elsa.Hosting

Adds Elsa to a .NET app and runs workflows written in C#. The [HelloElsa sample](https://github.com/elsa-workflows/elsa-foundation/tree/main/samples/HelloElsa) is a complete app.

```csharp
using Elsa.Hosting;

builder.Services.AddElsa(elsa => elsa
    .UseEmbedded()
    .UsePostgreSql(connectionString)
    .AddActivity<PriceOrder>()
    .AddWorkflow<OrderWorkflow>());

var app = builder.Build();
if (args.Contains("--migrate-elsa")) { await app.MigrateElsaAsync(); return; }
await app.RunAsync();
```

`MigrateElsaAsync` is in the namespace `Elsa.Persistence.EntityFramework.HostMigration`.

## Write a workflow

A workflow takes a request and returns a result. Both are ordinary C# types. An activity is a class that does one step.

```csharp
using Elsa.Activities;
using Elsa.Workflows.Design.CodeGeneration.Generated; // a method per activity, such as PriceOrder(...)
using Elsa.Workflows.Design.Core.Authoring;

public sealed record OrderRequest(string OrderId, int Quantity);

[Activity("Shop.PriceOrder")]
public sealed class PriceOrder(IPriceList prices) : Activity<decimal>
{
    [ActivityInput] public string OrderId { get; set; } = "";
    [ActivityInput] public int Quantity { get; set; }

    protected override ValueTask<ActivityTransition> ExecuteAsync(ActivityExecutionContext context) =>
        ValueTask.FromResult(Complete(prices.PriceOf(OrderId) * Quantity));
}

public sealed class OrderWorkflow : WorkflowDefinition<OrderRequest, decimal>
{
    protected override void Build(IWorkflowBuilder<OrderRequest, decimal> workflow)
    {
        var total = workflow.Sequence.PriceOrder(
            orderId: workflow.From(order => order.OrderId),
            quantity: workflow.From(order => order.Quantity));
        workflow.Return(total.Result);
    }
}
```

`Build` describes the workflow. It runs when the app starts, not when the workflow runs, so read request values with `From` and step results with `Result`.

## Run it

```csharp
var result = await runner.RunAsync<OrderWorkflow, OrderRequest, decimal>(new("A-1", 3), cancellationToken); // IWorkflowRunner
```

`result.Status` is `Completed`, `Suspended`, `Faulted` or `Cancelled`. A suspended run waits for something, such as an event or a timer. It goes on by itself, also after a restart, but `RunAsync` has returned by then.

## What to know

- **Starting.** Elsa starts and stops with the host. By default it only checks its tables and refuses to start when a migration is missing. For development, `UseEmbedded(options => options.SchemaMode = ElsaSchemaMode.ApplyMigrations)` applies them at start.
- **Changing a workflow.** The app publishes its workflows when it starts. New runs use the new code. Runs that started before keep the version they started with. While two releases of an app run side by side, the one that started last decides.
- **Renaming a workflow class** makes it a new workflow. The old one stays published.
- **Databases.** PostgreSQL can be shared by any number of instances. SQLite is for development and single-process apps. The engine keeps its runs in a second file: `app.db` gets `app.engine.db`.
- **Logging.** Elsa logs through the app's logging, SQL statements included. Set `Microsoft.EntityFrameworkCore` to `Warning` to leave those out.
