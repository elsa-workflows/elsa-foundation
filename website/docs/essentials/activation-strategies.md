# Activation strategies

An activation strategy decides whether a workflow can start while another run is active. Without one, every start creates a run.

| Strategy | At most one active run per | Needs a correlation id |
|---|---|---|
| `Singleton` | Workflow | No |
| `CorrelatedSingleton` | Workflow and correlation id | Yes |
| `Correlation` | Correlation id, across all workflows that use `Correlation` | Yes |

The rule holds across all hosts of a cluster: when two hosts start the same singleton at the same moment, one run starts and the other start is refused. It applies per tenant, and to all versions of the workflow together.

## Setting the strategy

In Studio, open the workflow's **Properties** and choose an **Activation strategy**. The list holds the strategies of the host, your own included.

In a workflow definition:

```json
"strategyOptions": {
  "activationStrategyType": "Singleton"
}
```

In a [workflow written in C#](https://github.com/elsa-workflows/elsa-foundation/blob/main/extensions/Hosting/src/Elsa.Hosting/README.md), set it in `Build`:

```csharp
protected override void Build(IWorkflowBuilder<OrderRequest> workflow)
{
    workflow.ActivationStrategy = ActivationStrategyBuiltIns.Singleton;
    // ...
}
```

The choice is part of the published workflow: changing it takes a new published version.

## Which runs count

Only runs that started under the same strategy block a new start. Runs from before you switched the strategy on do not count, and neither do test runs.

A run counts until it completes, faults or is cancelled. A run that waits, for example for an event, is active. So is a run that the engine set aside after a failure of its own: resume or cancel it to make room for a new one.

A strategy that uses the correlation id looks at the one that a run started with. Changing it during the run, for example with **Set Correlation Id**, does not change which starts the run blocks.

## When a start is refused

| Start | Answer |
|---|---|
| Execute API | `409` with `reason: "AlreadyRunning"` and the active run in `activeWorkflowExecutionId` |
| `IWorkflowRunner` in C# | A result with status `AlreadyRunning` and the active run in `RunId` |
| Request to an HTTP Endpoint | `409` |
| Request to a standalone HTTP trigger that answers with the workflow's response | `409` with `code: "AlreadyRunning"` |
| Any other standalone trigger | The trigger's delivery shows the start as `Refused` |
| Timer or Cron | None. That time is skipped, the host logs it, and the schedule goes on |
| Event | None. The host logs it |
| **Dispatch Workflow** and **Bulk Dispatch Workflows** | The dispatched run ends as faulted before its first step. An activity that waits for it treats it like any other faulted run |

A refused start is not started later. Only a dispatched workflow leaves a run behind, whose incident names the active run. Repeating a start with the `idempotencyKey` of a run that did start answers `Duplicate` with that run, as it does for every workflow.

Pass the correlation id in the body of the Execute request. A strategy that needs one refuses a start without it with `400`:

```json
{ "inputs": { "orderId": 42 }, "correlationId": "order-42" }
```

In C#, pass it to `RunAsync`, which throws when it is missing.

**Run** in Studio has no field for it, so start such a workflow through the API or with an event.

An event passes on the correlation id that it was published with. One without a correlation id does not start a workflow whose strategy needs one. A dispatched workflow has the correlation id set on **Dispatch Workflow**, or else that of its parent. Without either, its run ends as faulted.

Because of that, do not use `Correlation` for both a workflow and the one it dispatches with the same id. The dispatched run is refused as long as its parent is active, which is always when the parent waits for it.

## Where a strategy does not apply

Publishing fails when the strategy could not hold:

- The host does not have the strategy.
- The workflow is set to [`Ephemeral`](persistence-modes.md), because other hosts cannot see a run in memory. A workflow that sets no mode runs as `Balanced` when the host's default is `Ephemeral`.
- The strategy needs a correlation id and the workflow starts from a Timer, a Cron, an HTTP Endpoint or a trigger of your own module, which carry none.

For the same reason, a standalone trigger cannot target a workflow whose strategy needs a correlation id.

## Write your own strategy

A strategy turns a start into a key. The engine allows one active run per key, so a strategy never has to look for active runs itself. This one groups workflows by the part of the correlation id before the first dash:

```csharp
public sealed class CustomerStrategy : IWorkflowActivationStrategy
{
    public string Alias => "Acme.Customer";
    public string DisplayName => "One per customer";
    public string Description => "Only one run can be active at a time for each customer.";
    public bool RequiresCorrelationId => true;
    public string GetExclusiveKey(WorkflowActivationContext context) => context.CorrelationId!.Split('-')[0];
}
```

Register it on every host:

```csharp
services.AddSingleton<IWorkflowActivationStrategy, CustomerStrategy>();
```

In an app that embeds Elsa, call `AddActivationStrategy<CustomerStrategy>()` in `AddElsa` instead. Without it, the app does not start. A workflow in C# sets the alias: `workflow.ActivationStrategy = "Acme.Customer";`.

A server without the strategy does not serve the workflows that use it, and logs which ones. A Timer or Cron that is already set keeps its strategy, whichever host runs it.

Workflows store the alias. Do not rename it while runs are active, or those runs no longer block new ones.

---

[Edit this page on GitHub](https://github.com/elsa-workflows/elsa-foundation/edit/main/website/docs/essentials/activation-strategies.md).
