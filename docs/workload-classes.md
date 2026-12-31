# Workload classes

By default all workflows share the workers of a host. When one workflow starts ten thousand others, everything that starts after it
waits behind them. A workload class gives such work a part of the engine of its own, so that other workflows don't wait for it.

Workflows don't know about classes. The host decides, and a host without classes works as before. Classes need PostgreSQL, SQL Server or MySQL.

## Set up a class

Add `WorkloadClasses` to the settings of the feature `WorkflowsRuntimeHosting` or `WorkflowsEngineHosting`:

```json
"WorkloadClasses": {
  "batch": {
    "Number": 1,
    "Workers": 1,
    "Workflows": [ "nightly-import", "recalculate" ],
    "Sources": [ "Elsa.Cron" ]
  }
}
```

| Setting | Meaning |
|---|---|
| `Number` | 1 to 4, different for each class, 1 by default. It decides where the database keeps the work of the class. A class keeps its number when you add or remove others. |
| `Workers` | How many engine workers of this host only serve this class, beside the ones for other work. 0 to 4, 1 by default. Each has database connections of its own. |
| `Workflows` | The ids of the workflow definitions in the class, whatever starts them. |
| `Sources` | The activity types of triggers in workflows. Every workflow that such a trigger starts is in the class, unless `Workflows` gives it another one. A [standalone trigger](standalone-triggers.md) isn't in a workflow, so name the workflows that it starts under `Workflows`. |

A start that matches nothing is ordinary work. The name of a class has 1 to 64 letters, digits, dashes and underscores.

## What to know

- **Everything that a workflow starts follows it.** Give the class to the workflow that starts the batch. The class of a child has no
  effect.
- **A class is only as fast as its workers.** They don't help other classes, and idle workers of other work don't help this class.
  Several batches at once can take longer than without a class. Raise `Workers` when a batch must finish sooner.
- **A class shares the host's processor and database.** It takes away the queue, not the load.
- **Background jobs aren't separated.** Steps that run as [background jobs](architecture/job-workers.md#worker-pools) share the job slots
  of the host, unless you give those jobs a worker pool.
- **A full class refuses its own starts only.** When new work of a class would wait too long, the host refuses more of it with
  `NodeBusy`, and still takes other work. Timers, schedules and events are never refused.
- **A tenant's request rate counts all classes together** (`TenantRequestsPerSecond`).
- **A class doesn't move work that has started.** A new setting applies to new starts.
- **Runs in memory and test runs are ordinary work.** That covers workflows with the persistence mode Ephemeral.

## Roll it out

1. Bring every host to a release with workload classes, before you add the first one. An older host refuses to start on a database that
   has a class. One that still runs could start a scheduled workflow a second time.
2. Give every host the same classes, one host at a time if you like. Only `Workers` may differ, for example 0 on hosts that shouldn't
   run batches. Until every host has the setting, some starts still run as ordinary work. Nothing stops.

When no host has workers for a class, the other workers take its waiting work over after about ten seconds. That is also what happens when you
remove a class from the settings, so no work is left behind. Until it is done, it competes with other work again.

The database keeps the partitions of a class that you removed. That costs nothing, but it means that you can't go back to a release
without workload classes: its hosts refuse to start.

## Watch it

The metrics `elsa.engine.starts.waiting`, `elsa.engine.starts.wait`, `elsa.engine.starts.braked` and `elsa.engine.instance.outcomes` have the
tag `workload_class` with the name of the class. Ordinary work has no such tag. See [Monitor an Elsa host](monitoring.md).

## Decide in code

To use another rule, such as the way you name your workflows, register your own `IWorkloadClassifier` in a shell feature. It replaces the
rule that reads `Workflows` and `Sources`:

```csharp
internal sealed class PrefixClassifier : IWorkloadClassifier
{
    public string? Classify(WorkloadStart start) => start.DefinitionId.StartsWith("batch-", StringComparison.Ordinal) ? "batch" : null;
}

services.AddSingleton<IWorkloadClassifier, PrefixClassifier>();
```

`WorkloadStart` has the id of the workflow definition and the activity type of the trigger. The class itself still needs its entry under
`WorkloadClasses`. Every start waits for the answer, so give it from memory, and make sure that all hosts give the same one. A
name that the host has no class for means ordinary work, and the host logs that name once.

How it works inside is in [Partition groups](architecture/ownership-and-fencing.md#partition-groups).
