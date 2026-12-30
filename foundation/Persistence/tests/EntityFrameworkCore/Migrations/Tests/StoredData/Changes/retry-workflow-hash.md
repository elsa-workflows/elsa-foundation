## What changes and why

`Engine.txt` replaces `RecoveryMaterial` with `WorkflowDescriptionHash`, in the frames, the agenda and the retries of a run.
Every step that can be retried saved a full description of its workflow, and every retry saved another one, so the state of a
run grew with the size of the workflow. The description was only compared, so its hash is enough.

## What happens to stored data

A run of an earlier preview with a step that can be retried, such as Bulk Dispatch Workflows with "Retry failed items", keeps
running but refuses the retry. A run that has already accepted a retry, or that saved an unfinished evaluation of its inputs,
can't continue at all. Start with an empty database: nothing converts these runs, because no database of an earlier preview is
in real use. `WorkflowDescriptionTests` pins the description and `RetryAfterUpgradeTests` the hash of one, so that later builds
accept the retries.
