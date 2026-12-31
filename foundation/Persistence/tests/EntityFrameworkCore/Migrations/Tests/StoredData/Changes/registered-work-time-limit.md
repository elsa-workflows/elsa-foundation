## What changes and why

`Engine.txt` stores `TimeLimit` with every job that a module registers. It limits each attempt. Before, a job of
`Wait.ForJob` had only a deadline, which also passed while no host ran, and the workflow failed. Detached work already had
a `TimeLimit`. It moves into the `Work` that both kinds of jobs share.

## What happens to stored data

No table changes. A job that an earlier preview stored has no `TimeLimit` in this place, so its first attempt ends at once with
a timeout. Such a database has to be created again, as for the other changes before 4.0.
