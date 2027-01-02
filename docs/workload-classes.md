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
| `JobPool` | The [worker pool](architecture/job-workers.md#worker-pools) for the background jobs of the class. Unset is the pool `default`. A job that has a `Pool` of its own under `Jobs` keeps it. [Give a host that pool first](#give-the-jobs-of-a-class-a-pool). |

A start that matches nothing is ordinary work. The name of a class has 1 to 64 letters, digits, dashes and underscores.

## What to know

- **Everything that a workflow starts follows it.** Give the class to the workflow that starts the batch. The class of a child has no
  effect.
- **A class is only as fast as its workers.** They don't help other classes, and idle workers of other work don't help this class.
  Several batches at once can take longer than without a class. Raise `Workers` when a batch must finish sooner.
- **A class shares the host's processor and database.** It takes away the queue, not the load.
- **Background jobs need a pool to be separate.** Steps such as an HTTP call run as background jobs, and those of all classes wait in
  one queue. With a `JobPool` the class has a [queue of its own](#give-the-jobs-of-a-class-a-pool).
- **A full class refuses its own starts only.** When new work of a class would wait too long, the host refuses more of it with
  `NodeBusy`, and still takes other work. Timers, schedules and events are never refused.
- **A tenant's request rate counts all classes together** (`TenantRequestsPerSecond`).
- **A class doesn't move work that has started.** A new setting applies to new starts.
- **Runs in memory and test runs are ordinary work.** That covers workflows with the persistence mode Ephemeral.

## Give the jobs of a class a pool

1. Put at least one host in the pool, for example with `"JobPools": [ "default", "batch" ]`. A host that has `JobPools` is only in the
   pools that it lists, so leave `default` in the list unless another host has it.
2. Then set `"JobPool": "batch"` on the class, with the same value on every host. The jobs of the class don't run while no host is in
   their pool. The metric `elsa.engine.jobs.stranded` counts them.

A host in both pools starts jobs from each in turn, and its `JobsPerHost` counts both. That is about starting: long batch jobs can still
hold most of the slots for as long as they run. A host that is only in the pool `batch`, with other hosts only in `default`, prevents that.

A job keeps the pool that it got. So when you change or remove the `JobPool` or the class, do that on every host first, and leave a host
in the old pool until no job waits or runs there.

## Roll it out

1. Bring every host to a release with workload classes, before you add the first one. An older host refuses to start on a database that
   has a class. One that still runs could start a scheduled workflow a second time.
2. Give every host the same classes, one host at a time. Only `Workers` may differ, for example 0 on hosts that shouldn't
   run batches. Until every host has the setting, some starts still run as ordinary work.
   [Check ownership and workflow progress](monitoring.md#replace-a-host) before replacing the next host.

## Retire a class

1. Pause new batches at their source.
2. Keep a worker for the class until the accepted batches and their children finish. Even with an empty start queue,
   runs can still be waiting for a timer or a background job.
3. Remove the class from each host. If it had a `JobPool`, [keep a host in that pool](#give-the-jobs-of-a-class-a-pool)
   until its jobs finish.

If the last worker leaves early, ordinary workers take over the class partitions after a delay. A large backlog can then
slow down ordinary starts or cause Elsa to refuse them with `NodeBusy`. The database keeps the extra partitions even after
the class is gone. Hosts from releases without workload classes still refuse to start on that database.

## Watch it

The metrics `elsa.engine.starts.waiting`, `elsa.engine.starts.wait`, `elsa.engine.starts.braked`,
`elsa.engine.instance.starts` and `elsa.engine.instance.outcomes` have the tag `workload_class` with the name of the class.
Ordinary work has no such tag. See [Monitor an Elsa host](monitoring.md).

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
