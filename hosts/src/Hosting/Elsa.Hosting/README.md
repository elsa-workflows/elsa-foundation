# Elsa.Hosting

Adds Elsa to a .NET app and runs workflows written in C#. The [HelloElsa sample](https://github.com/elsa-workflows/elsa-foundation/tree/main/samples/HelloElsa) is a complete app.

```csharp
using Elsa.Hosting;

builder.Services.AddElsa(elsa => elsa
    .UsePostgreSql(connectionString)
    .AddActivity<PriceOrder>()
    .AddWorkflow<OrderWorkflow>());

var app = builder.Build();
if (args.Contains("--migrate-elsa")) { await app.MigrateElsaAsync(); return; }
await app.RunAsync();
```

## Write a workflow

A workflow takes a request and returns a result. Both are ordinary C# types. An activity does one step. Usually it is a class; [a source](#activities-that-you-dont-write-as-classes) can also supply it.

```csharp
using Elsa.Activities;
using Elsa.Workflows; // brings a method per activity, such as PriceOrder(...)

public sealed record OrderRequest(string OrderId, int Quantity);

public sealed class PriceOrder(IPriceList prices) : Activity<decimal>
{
    public required string OrderId { get; set; }
    public int Quantity { get; set; } = 1;

    protected override ValueTask<ActivityTransition> ExecuteAsync(ActivityExecutionContext context) =>
        ValueTask.FromResult(Complete(prices.PriceOf(OrderId) * Quantity));
}

public sealed class OrderWorkflow : WorkflowDefinition<OrderRequest, decimal>
{
    protected override void Build(IWorkflowBuilder<OrderRequest, decimal> workflow)
    {
        var total = workflow.PriceOrder(
            orderId: workflow.From(order => order.OrderId),
            quantity: workflow.From(order => order.Quantity));
        workflow.Return(total.Result);
    }
}
```

An activity's inputs are its public properties with a public setter. An input that isn't set keeps the value the class gives it, and a `required` one must be set. The public properties of the result are its outputs. `[ActivityIgnore]` keeps a property out.

Workflows store the names of the activity, its inputs and its outputs. Before you rename a class or a property, fix the old name: `[Activity("Shop.PriceOrder")]` (the first part of the assembly's name and the class name), `[ActivityInput(Key = "OrderId")]` or `[Output(Key = "Total")]`.

An input that holds a secret needs `[ActivityInput(IsCredential = true)]`, or its value can be recorded. The workflow then names the secret: `workflow.SendInvoice(apiKey: workflow.Secret("billing-key"))`. Your app looks up the value with an `IRuntimeSecretResolver` that you register, for example [from its configuration](https://github.com/elsa-workflows/elsa-foundation/blob/main/samples/ApiActivities/ConfiguredSecrets.cs).

`Build` describes the workflow. It runs when the app starts, not when the workflow runs, so read request values with `From` and step results with `Result`.

A workflow that has no result derives from `WorkflowDefinition<OrderRequest>`. One that promises a result but never calls `Return` is refused when the app starts.

## When your app also uses Secrets Core

The optional Secrets module has its own scoped `ISecretValueResolver`. If you implement it, return
`Task<ResolvedSecret>` from `ResolveAsync` and recompile. The workflow `IRuntimeSecretResolver`
shown above is unchanged. See [custom secret resolvers](../../../../modules/Secrets/src/Core/EXTENSION_POINTS.md#custom-secret-resolvers)
for registration and the ownership check.

## Creating connections at startup

If your app creates a connection with an inline credential, it must authorize that setup operation.
Register a scoped `ISecretCaller` **before** `AddSecrets()`. A missing identity stops creation before the
connection is saved. An existing workflow can use its bound credential without that setup identity.

Here the host supplies a trusted `ClaimsPrincipal` per scope. The installer identity exists only in
the provisioning scope. In a background scope the host supplies an empty principal.
Register `services.AddScoped<ISecretCaller, PayrollSetupCaller>()` and use the following adapter
for a host that only provisions the API key of the `payroll` connection in tenant `north`.

```csharp
using System.Security.Claims;
using Elsa.Connections.Core;
using Elsa.Foundation.Identity.Core.Authorization;
using Elsa.Secrets.Core.Management;

internal sealed class PayrollSetupCaller(ClaimsPrincipal principal) : ISecretCaller
{
    public string? ActorId => principal.Identity?.Name;

    public Task<OperationAuthorization> AuthorizeIntegrationAsync(
        string permission, string integrationPermission, string tenantId,
        string normalizedName, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var allowed = principal.Identity?.IsAuthenticated == true
            && principal.IsInRole("NorthPayrollInstaller")
            && tenantId == "north" && normalizedName == "connection:payroll:apikey"
            && integrationPermission == PermissionKey.NormalizeRequirement(ConnectionsPermissions.Manage)
            && (permission == PermissionKey.NormalizeRequirement(SecretAdministration.ReadPermission)
                || permission == PermissionKey.NormalizeRequirement(SecretAdministration.WritePermission));

        return Task.FromResult(allowed ? OperationAuthorization.Granted : OperationAuthorization.Forbidden);
    }
}
```

This example permits the lookup and initial write. It grants no direct secret administration,
rotation, deletion or binding to an existing secret. In a host with multiple integrations, use
your scoped permission service to evaluate the caller, tenant, integration and named resource.

## Activities that you don't write as classes

When you already have a list of what can be done, such as the operations of an API, a source can make an activity of each. It returns a descriptor per activity, which has what Elsa reads from a class otherwise, and a function that creates the activity from its input values.

```csharp
public sealed class ShopOperations : IActivitySource
{
    public IEnumerable<ActivityRegistration> Activities() => Operations.Select(operation =>
        new ActivityRegistration(Describe(operation), (services, inputs) => new CallOperation(operation, inputs)));
}
```

Add it with `AddActivitySource<ShopOperations>()`. A workflow places such an activity by its key and version, because there is no method for it:

```csharp
var price = workflow.Add<object, decimal>("Shop.Products.GetPrice@1.0.0", step => step
    .From("Product", workflow.From(order => order.Product)));
```

- The [ApiActivities sample](https://github.com/elsa-workflows/elsa-foundation/tree/main/samples/ApiActivities) makes its activities from a JSON file. One takes a secret, and waits for an answer that comes after a restart.
- A key has two or three parts, such as `Shop.GetPrice` or `Shop.Products.GetPrice`. Give the activity a new version when its inputs or result change. An activity that a waiting run needs must still be there when the run goes on.
- Elsa asks for the activities in every service scope, so read a file or call a server once and keep the result. Changes show after a restart.
- Inputs and results have the built-in types, such as `String`, `Int32` and `Decimal`, or `Any` for JSON. An activity with a type of your own, or with branches, needs a class.

## Branches, loops and expressions

```csharp
var total = workflow.Variable("Total", 0m);
workflow.ForEach(workflow.From(order => order.Lines), (body, line) =>
{
    var price = body.PriceLine(line: line);
    body.Set(total, workflow.Expression<decimal>("JavaScript", "variables.Total + args.price", ("price", price.Result)));
});
workflow.If(
    workflow.Expression<bool>("JavaScript", "variables.Total > 1000"),
    then => then.Event(eventName: "order-approved"));
workflow.Return(total.Value);
```

- `If`, `Switch`, `While`, `DoWhile`, `For`, `ForEach`, `ParallelForEach` and `Parallel` take their branches and bodies as delegates. A delegate describes the steps once. The condition is evaluated when the workflow runs.
- A small computation is a JavaScript expression. It reads variables as `variables.Name`, and what you pass to it as `args.name`. Property names are in camel case there, as in JSON: `args.line.quantity`. Everything larger belongs in an activity, which is plain C#.

## One run at a time

```csharp
workflow.ActivationStrategy = ActivationStrategyBuiltIns.Singleton;
```

A second start is refused while a run is active. `CorrelatedSingleton` allows one active run of the workflow per correlation id, and `Correlation` one across all workflows that use it. Pass the correlation id to `RunAsync`. For a strategy of your own, set its alias here and add its class with `AddActivationStrategy<T>()`. The [guide](https://github.com/elsa-workflows/elsa-foundation/blob/main/website/docs/essentials/activation-strategies.md) has all the rules.

## Run it

```csharp
var result = await runner.RunAsync<OrderWorkflow, OrderRequest, decimal>(new("A-1", 3), cancellationToken: cancellationToken); // IWorkflowRunner
```

`result.Status` is `Completed`, `Suspended`, `Faulted`, `Cancelled` or `AlreadyRunning`. With `AlreadyRunning` nothing was started, and `result.RunId` is the active run. A suspended run waits for something, such as an event or a timer. It goes on by itself, also after a restart, but `RunAsync` has returned by then.

## What to know

- **Starting.** Elsa starts and stops with the host. By default it only checks its tables and refuses to start when a migration is missing. For development, `ApplyMigrationsAtStart()` applies them at start.
- **Changing a workflow.** The app publishes its workflows when it starts. New runs use the new code. Runs that started before keep the version they started with. While two releases of an app run side by side, the one that started last decides.
- **Renaming a workflow class** makes it a new workflow. The old one stays published.
- **Running on a separate Elsa server.** A server knows only the types that its installed activities use as inputs or outputs. It refuses a run whose request uses any other class of yours ([#7215](https://github.com/elsa-workflows/elsa-foundation/issues/7215)). An app with `AddElsa` has no such limit.
- **Databases.** PostgreSQL (`UsePostgreSql`), SQL Server (`UseSqlServer`) and MySQL (`UseMySql`) can be shared by any number of instances. On SQL Server the app checks two settings of the database at start, and says how to turn them on. SQLite is for development and single-process apps. The engine keeps its runs in a second file: `app.db` gets `app.engine.db`.
- **Azure databases without a password.** Your app can sign in with a [managed identity or workload identity](https://github.com/elsa-workflows/elsa-foundation/blob/main/docs/azure-database-identity.md).
- **PostgreSQL that stops answering.** Its driver, Npgsql, then blocks a pool thread for each command that times out, for up to 30 seconds, and .NET adds threads slowly. Set `<ThreadPoolMinThreads>128</ThreadPoolMinThreads>` in your app's project, or the whole app can stand still until the server answers again. On a busy app that costs up to a tenth of its throughput.
- **Logging.** Elsa logs through the app's logging, SQL statements included. Set `Microsoft.EntityFrameworkCore` to `Warning` to leave those out.
