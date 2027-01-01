# Archive finished runs

An application of your own can copy every finished run out of Elsa, for example to keep history longer than Elsa does. This page explains how to read the runs so that none is missed, and when it is safe to delete them.

## Three rules

1. **Overlap your reads.** Start each read some minutes before the last end time you saw, and expect to read runs again.
2. **Turn automatic deletion off.** Elsa deletes finished runs by their age. It does not know whether you have copied them.
3. **Verify the archive before deleting a run.** Keep the source run in Elsa until you have checked that the archive holds every detail you need.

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
4. Store each other run under its `tenantId` and `workflowExecutionId`, with the [details](#read-one-run) you want to keep. Skip it only if the archive has a verified copy with the same status and `completedAt`. Otherwise read it again and replace the copy.
5. Once every page is stored, remember the highest `completedAt`. If the read stops halfway, repeat it from the old time.

Runs that finish while you read do not move the pages that follow. The next read finds them.

The account needs the permissions `workflows/runtime:read` and `workflows/activity-executions:inspect`, and `workflows/activity-executions:inspect-values` to see values such as the correlation id, inputs and outputs. It must be able to inspect every run: Elsa leaves out the others without an error, so you would not notice that they are missing. A list covers one tenant.

## Read one run

The list holds a summary only. Deleting a run deletes everything below too, so read what you need before you count the run as archived.

| Read | Holds |
|---|---|
| `GET /runtime/workflows/instances/{workflowExecutionId}` | The run with its incidents, inputs, variables and outputs |
| The same with `/history` | When each step started and how it ended, in order |
| The same with `/activity-executions` | The steps |
| The same with `/activity-executions/{activityExecutionId}` | One step, with its incidents and the references to its recorded values (`valueSnapshots`) |
| The same with `/activity-executions/{activityExecutionId}/value-evidence/{evidenceId}/payload` | One recorded value. Needs `workflows/activity-executions:resolve-value-payloads` for its content |

History and steps page in different directions. Keep the same `limit` on each request.

- **History** starts at the beginning. Pass `nextContinuationToken` as `cursor` until the token is null, even if a page is empty. Ignore `catchUpToken`. Check that `coverage.state` is `complete` before you count the history as complete.
- **Steps** start on the last page. Request `/activity-executions` without filters or an anchor. Pass `previousCursor` as `cursor` until it is null. Pages can overlap. Keep each `execution.activityExecutionId` once per run and use `position` to restore the order.

For example, with three steps and `limit=2`, the first page contains steps 2 and 3. Its `nextCursor` is already null. Following `previousCursor` gives you steps 1 and 2. Store step 2 just once.

Mark a copy as verified only after the archive has saved the run and the details you need. For a full export, check that the history is complete, the number of distinct steps matches `totalCount` and every requested value is stored. If a read or write fails, leave the copy unverified and retry from the source.

Treat older copies without this check as unverified, even if the status and end time match. In particular, if you followed only `nextCursor` for steps, recheck those runs against Elsa before cleanup.

## Why the overlap is needed

A run gets its end time just before the database transaction that ends it commits, and you can only see it after that commit. So a run that ended at 10:00:00.100 can appear after one that ended at 10:00:00.300. A reader that goes on from 10:00:00.300 never sees the first one.

On PostgreSQL, SQL Server and MySQL the end time comes from the database server, so differences between the clocks of the Elsa hosts do not matter.

Under load the delay is usually less than a second. On PostgreSQL, a host that stalls can add up to about 20 seconds, because after that its transaction is rolled back. The commit itself can take longer when the database server is in trouble, and there is no fixed limit on that, on any database. Use an overlap of five minutes. If you do not have the third rule in place, also compare a longer period regularly, such as the last day.

A failover or a restored backup can set the database back in time, or continue on a server whose clock is behind. A run that you already have can then finish again with another result, which is why a run that you read again replaces the one you have. After such an event, read again from well before it.

## Failed runs

| What you see | What it means |
|---|---|
| `Faulted` with a `completedAt` | Final. It cannot be retried |
| `Faulted` without a `completedAt` | Stopped, and waiting for a person to retry, resume or cancel it |
| `Running` or `Suspended` with `needsAttention` | A step failed and can be retried |

Only the first one is finished. The others get a `completedAt` when they finish, and a read finds them then.

## Delete archived runs

Leave `FinishedRetentionSeconds`, `CancelledRetentionSeconds` and `FaultedRetentionSeconds` of the `WorkflowsEngine` feature empty, which is the default, on every host. The hosts of a tenant share one policy, so a single host with a value can turn deletion on again. `GET /runtime/workflows/retention` shows the policy in force, to an account with the permission `workflows/runtime:manage`.

To keep a week of runs in Elsa, for example, list the runs with `to` set to a week ago and handle each one that has a `completedAt`:

- If the archive has a [verified copy](#read-one-run) for that tenant and run with the same status and `completedAt`, delete the source with `DELETE /runtime/workflows/instances/{workflowExecutionId}`. This needs `workflows/runtime:manage` too.
- Otherwise keep the source run and repeat the export and verification.

**Never delete a run without a `completedAt`.** Deleting a run that has not finished stops it.

A `409` means that the run cannot be deleted yet. Try again in the next round.

## What you cannot archive

- A finished run of an [Ephemeral](persistence-modes.md#what-ephemeral-saves) workflow, because it is never saved.
- Recorded step values that have expired. They are kept for `RecordedValueRetentionDays`, 30 by default, and a workflow can choose a shorter period.
- Test runs, because the list does not show them.

[Edit this page on GitHub](https://github.com/elsa-workflows/elsa-foundation/edit/main/website/docs/essentials/archive-finished-runs.md).
