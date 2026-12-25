# Incident and retry checks of the native engine

These checks run whole workflows in the kernel simulator: an activity faults, the run waits for a decision, and a retry continues it. They cover cold takeover, lost writes and lost answers, replayed and conflicting retries, cancellation and late messages.

`dotnet run --project essentials/tests/Workflows/Runtime/Native/Recovery/Run -c Release -- <mode>`

| Mode | Checks |
|---|---|
| none | One small child fault, the fault schedules, the saved-state readers, effect keys and changed material |
| `--minimal` | The small child fault only |
| `--retry`, `--retry-minimal` | A retry of a child under a sequence or a parallel, with every cut or with the steady one |
| `--retry-refusals` | A retry is refused when the workflow no longer describes the failed work the same way |
| `--root-recovery`, `--root-minimal`, `--iteration-minimal` | A fault of the root or of a loop's direct body; the first mode also checks a run that never opted in, and the saved-state readers |
| `--stateful` | A fault of a stateful activity from its start or its resume, and the saved-state readers |
| `--thrown-faults` | An activity that throws instead of returning a fault |
| `--effect-keys`, `--material-changed` | The same key for a retried effect; what counts as changed material |
| `--list` | The names of all checks |

## What the engine guarantees here

- The inputs and the description of the failed work are saved before the activity starts. Changes the activity makes to its inputs don't reach them.
- A retry checks the run's creation, the incident, the saved description and the live parent before it changes anything. It then starts a fresh activation with the saved inputs, tag, iteration and scope, and keeps the logical operation id.
- Finished work, siblings that still run and the values of enclosing activities are untouched.
- A retry id counts once: the same content again is a duplicate, other content is a conflict.
- A run that starts without intervention keeps the ordinary fault routing, whatever is requested later.

Unbound inputs, binding failures before the inputs are saved, background and composite activities, and faults of external stateful activities can't be retried through this path. Selective item retry covers more; `KernelHost/Tests` checks it.
