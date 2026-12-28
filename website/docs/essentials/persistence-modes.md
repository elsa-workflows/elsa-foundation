# Persistence modes

A persistence mode decides how often a workflow run's state is committed to the runtime database, and therefore how much work a crash costs.

| Mode | Commits | After a crash |
|---|---|---|
| `Durable` | After every activity | Resumes at the last completed activity |
| `Balanced` (default) | When the run waits or ends, and after a bounded amount of work | Activities since the last commit can run again |
| `Ephemeral` | Nothing, unless the run faults or [cannot stay in memory](#what-ephemeral-saves) | The run is lost and does not start again. A run that was saved before the crash continues from its last commit |

Side effects are at least once in every mode. Make the systems you call ignore repeats.

## Choosing a mode

- **Durable** for side effects you want repeated as rarely as possible, at the cost of a commit per activity.
- **Balanced** for most workflows.
- **Ephemeral** for high-volume, short-lived runs whose history you do not need, and whose loss in a crash the caller can handle. It suits workflows whose runs stay in memory. If a workflow runs an activity in the background, such as **Send HTTP Request**, each run is [saved from that moment](#what-ephemeral-saves), and the workflow finishes more runs a second as `Balanced`.

## Setting the mode

Choose **Persistence mode** in the workflow's settings in Studio, or set it in the workflow definition:

```json
"strategyOptions": {
  "persistenceMode": "Durable"
}
```

The choice is part of the published workflow: changing it takes a new published version.

A workflow that sets no mode uses the host's default, which is `Balanced`. To change it, configure the `WorkflowsEngine` feature of the shell:

```json
"WorkflowsEngine": {
  "DefaultPersistenceMode": "Durable"
}
```

A test run that ends keeps its result, also as `Ephemeral`.

## What Ephemeral saves

An Ephemeral run that finishes writes nothing to the database. It does not appear in the list of runs.

A run that faults is always saved, so you can look up what went wrong. The record shows which steps ran, the failed step and its error. It never holds the run's variables, inputs or outputs. An error message can repeat a value, so if the workflow uses any value marked as sensitive, the record leaves out all messages and outcome names. Mark such values as sensitive if you use Ephemeral to keep data out of the database. To see the full error, run the workflow as a test: a test run saves its values.

If the database is not available when the record is saved, a caller that waits still gets the original error, and the host logs that the first attempt to save the record failed.

Some runs cannot stay in memory. From the moment a run does one of these, it is saved with its state, and that state includes its values:

- It runs an activity in the background, such as **Send HTTP Request**.
- It starts a child workflow, or publishes or waits for an event.
- It waits longer than a short time.

If the engine itself fails while it runs a workflow, for example because of a defect, the run is saved with the input it was started with, so that an operator can recover it.

## Where Ephemeral does not apply

| Start | Result |
|---|---|
| Direct start or HTTP request | Runs in memory |
| Timer or Cron | Publishing fails |
| Event | Publishing fails |
| Standalone trigger | The workflow cannot be chosen as a target |
| Child workflow (**Dispatch Workflow**) | The parent's step faults |
| Direct start with an `idempotencyKey` | Refused, because nothing is stored to recognize a repeat |
| Workflow with an [activation strategy](activation-strategies.md) | Publishing fails, because other hosts cannot see a run in memory |

This also holds for a workflow that gets `Ephemeral` from the host's default, except one with an activation strategy: it runs as `Balanced`. If you change the default to `Ephemeral`, workflows with a schedule or event start that were published before keep running as `Balanced` until you publish them again.

---

[Edit this page on GitHub](https://github.com/elsa-workflows/elsa-foundation/edit/main/website/docs/essentials/persistence-modes.md).
