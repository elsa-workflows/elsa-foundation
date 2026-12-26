# Elsa.Workflows.Engine.Model

What a workflow does in one turn, for structured workflows and flowcharts. It gets the saved state and a message and gives back
the new state and the effects. It does no I/O, so a turn can be repeated and tested without a host.

- `Activities`: the contracts of the engine's own activities, bindings, and the activities every workflow can use.
- `Actor`: connects the model to the engine, one actor for each run.

[What the engine's packages do](https://github.com/elsa-workflows/elsa-foundation/blob/main/engine/README.md)
