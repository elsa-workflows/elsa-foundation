# Persistence modes

A persistence mode decides how often a workflow run's state is committed to the runtime database, and therefore how much work a crash costs.

| Mode | Commits | After a crash |
|---|---|---|
| `Durable` | After every activity | Resumes at the last completed activity |
| `Balanced` (default) | When the run waits or ends, and after a bounded amount of work | Activities since the last commit can run again |
| `Ephemeral` | As few times as possible; does not keep recorded values | The run starts again from its last commit, which can be the beginning |

Side effects are at least once in every mode. Make the systems you call ignore repeats.

## Choosing a mode

- **Durable** for side effects you want repeated as rarely as possible, at the cost of a commit per activity.
- **Balanced** for most workflows.
- **Ephemeral** for high-volume, short-lived runs whose history you do not need.

## Setting the mode

Choose **Persistence mode** in the workflow's settings in Studio, or set it in the workflow definition:

```json
"strategyOptions": {
  "persistenceMode": "Durable"
}
```

The choice is part of the published workflow: changing it takes a new published version.

A workflow that sets no mode uses the host's default, which is `Balanced`. To change it, configure the `WorkflowsRuntimeKernel` feature of the shell:

```json
"WorkflowsRuntimeKernel": {
  "DefaultPersistenceMode": "Durable"
}
```

A test run always keeps its result, also as `Ephemeral`.

## Where Ephemeral does not apply

Runs started by an HTTP request or a schedule use `Balanced` when the workflow asks for `Ephemeral`. A workflow started by a published event must use `Balanced` or `Durable`: publishing it as `Ephemeral` fails.

---

[Edit this page on GitHub](https://github.com/elsa-workflows/elsa-foundation/edit/main/website/docs/essentials/persistence-modes.md).
