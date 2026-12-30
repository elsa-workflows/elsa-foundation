# Archive finished runs

An application of your own can copy every finished run out of Elsa, for example to keep history longer than Elsa does. This page explains how to read the runs so that none is missed, and when it is safe to delete them.

## Three rules

1. **Overlap your reads.** Start each read some minutes before the last end time you saw, and expect to read runs again.
2. **Turn automatic deletion off.** Elsa deletes finished runs by their age. It does not know whether you have copied them.
3. **Delete a run only after your archive has stored it.** What is still in Elsa and not in the archive then shows what is missing, whatever went wrong before.

## Read the finished runs

`GET /runtime/workflows/instances/page` lists runs, newest first. A finished run is listed by its end time, and any other run by its start time.

| Parameter | Use |
|---|---|
| `from`, `to` | The first and last time to list, both included |
| `take` | Runs per page, at most 100 |
| `cursor` | The `nextCursor` of the previous page |

One read goes like this:

1. Set `from` to the last end time of the previous read, minus the overlap. Leave it out in the first read.
2. Follow `nextCursor` until it is null. A page can be empty and still have a `nextCursor`.
3. Skip runs without a `completedAt`. They have not finished.
4. Store each other run under its `tenantId` and `workflowExecutionId`. If you already have it, replace it.
5. Once every page is stored, remember the highest `completedAt`. If the read stops halfway, repeat it from the old time.

Runs that finish while you read do not move the pages that follow. The next read finds them.

The account needs the permissions `workflows/runtime:read` and `workflows/activity-executions:inspect`, and `workflows/activity-executions:inspect-values` to see values such as the correlation id. Elsa leaves out runs that the account may not inspect, without an error. A list covers one tenant.

## Why the overlap is needed

A run gets its end time just before the database transaction that ends it commits, and you can only see it after that commit. So a run that ended at 10:00:00.100 can appear after one that ended at 10:00:00.300. A reader that goes on from 10:00:00.300 never sees the first one.

The end time comes from the database server. The clocks of the Elsa hosts have no influence on it.

Under load the delay is usually less than a second. On PostgreSQL, a host that stalls can add up to about 20 seconds, because after that its transaction is rolled back. The commit itself can take longer when the database server is in trouble, and there is no fixed limit on that. Use an overlap of five minutes. If you do not have the third rule in place, also compare a longer period regularly, such as the last day.

A failover or a restored backup can set the database back in time. A run that you already have can then finish again with another result, which is why a run that you read again replaces the one you have. After such an event, read again from before the moment that the database went back to.

## Failed runs

| What you see | What it means |
|---|---|
| `Faulted` with a `completedAt` | Final. It cannot be retried |
| `Faulted` without a `completedAt` | Stopped, and waiting for a person to retry, resume or cancel it |
| `Running` or `Suspended` with `needsAttention` | A step failed and can be retried |

Only the first one is finished. The others get a `completedAt` when they finish, and a read finds them then.

## Delete archived runs

Leave `FinishedRetentionSeconds`, `CancelledRetentionSeconds` and `FaultedRetentionSeconds` of the `WorkflowsEngine` feature empty, which is the default. Elsa then keeps every run until you delete it.

To keep a week of runs in Elsa, for example, list the runs with `to` set to a week ago and handle each one that has a `completedAt`:

- If your archive has it, delete it with `DELETE /runtime/workflows/instances/{workflowExecutionId}`. This needs the permission `workflows/runtime:manage`.
- If your archive does not have it, store it first.

**Never delete a run without a `completedAt`.** Deleting a run that has not finished stops it.

A `409` means that the run cannot be deleted yet. Try again in the next round.

## What you cannot archive

- A finished run of an [Ephemeral](persistence-modes.md#what-ephemeral-saves) workflow, because it is never saved.
- Recorded step values that are older than `RecordedValueRetentionDays`, 30 by default. They are deleted before the run is, so copy them in time.

[Edit this page on GitHub](https://github.com/elsa-workflows/elsa-foundation/edit/main/website/docs/essentials/archive-finished-runs.md).
