## What changes and why

`Engine.txt` replaces `RecoveryMaterial` with `WorkflowHash`, in the frames, the agenda and the retries of a run. Every step
that can be retried saved a full description of its workflow, and every retry saved another one, so the state of a run grew
with the size of the workflow. The description was only compared, so its hash is enough.

## What happens to stored data

A failed item of Bulk Dispatch Workflows that waits for a retry in a database of an earlier preview can't be retried any
more: its description is not read. Nothing converts it, because no database of an earlier preview is in real use. Other runs
don't hold a description. `RetryAfterUpgradeTests` pins the hash, so that a later build keeps accepting the retries.
