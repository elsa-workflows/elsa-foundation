# Runtime faults and recovery

An activity can finish with an execution fault. The workflow model applies its
incident strategy and records the committed result for inspection. Open the
run's History to see committed activity evidence. See
[how a workflow executes](how-a-workflow-executes.md) for the read path.

## Incident strategies

A workflow chooses what happens when an activity fails, and otherwise takes the default of the host (`Fault`, unless the
host registers `IncidentStrategyCatalogOptions` with another `DefaultStrategy`).

| Strategy | When an activity fails |
| --- | --- |
| `Fault` | The run ends as faulted. |
| `ContinueWithIncidents` | The run records an incident and goes on without the activity. |
| `WaitForRetry` | The activity is held until an operator retries it. The run keeps its progress and other branches go on. |

### Wait for retry

A held run stays active. Studio shows a **Retry** button on the held activity, and
`GET` and `POST runtime/workflows/instances/{id}/recovery` do the same through the API. A retry uses the input values that
the activity had when it failed. Completed activities don't run again. An activity that fails again is held again.

Every retry needs a reason and an operation id. Sending the same operation id again doesn't retry twice. If the answer stays
503, the run turned the retry down: send it with a new operation id. The retry resolves the incident, and the new attempt
shows in its details which attempt it is, which one it repeats and the reason. Only someone who may see values sees the
reason. Each request for a retry also writes an [audit event](reference/audit-events.md).

To retry several runs at once, select them in the Runs list of Studio, or send
`POST runtime/workflows/instances/retry` with `workflowExecutionIds` (at most 100), an `operationId` and a `reason`. It
retries every failed activity that waits in those runs. The answer gives a `status` for each run and doesn't wait for the
activities: `Requested`, `NothingToRetry`, `NotFound`, `Busy` or `Failed`. Send the request again with the same `operationId` for the runs
that are `Busy`, which also happens when the time for one request is over, or when no answer came: an activity that it already
retried isn't retried twice. `Failed` means an unexpected error, which is in the log of the host. Use a new `operationId` to
retry an activity that failed again, or one that still waits because the run turned the retry down.

- It needs persistence mode Balanced or Durable. Publishing and test runs refuse it for an Ephemeral workflow.
- An activity runs again from its start. One that failed after it received an event or a request waits for a new one.
- A held run counts as active for an activation strategy: a singleton workflow doesn't start again until the run ends.
- Publishing a new version doesn't change a held run. It continues in the version it started with.
- A caller that waits for a reply of an HTTP workflow gets no answer while the run is held, until its request times out.
- A held test run can't be retried. Stop it, or let it expire.

An activity can be held when it runs inside a container, such as a sequence, a flowchart, a loop or a reusable activity. So
can a condition or a loop whose input can't be read. Any other failure ends the run as `Fault` does, together with the
activities that are held in other branches. Examples:

- The workflow consists of the failing activity alone. Put it in a sequence or a flowchart.
- A Fault activity ends the run on purpose. An activity of your own does the same with `ActivityFault.IsFinal`.
- The activity fails on the request or event that starts the run.
- A step that sets a variable, an output, the correlation id or the name of the run fails.
- An input or output of a reusable activity fails.
- A loop, or another container, refuses a value it was given, such as a number where it needs a list.
- The activity is in a custom composite that doesn't implement `PrepareRetry`.

An activity that reports a problem as an outcome doesn't fail, so no strategy applies. Send HTTP Request, for example,
completes with `Failed` or `Timeout`. Turn on its setting **Fail when the request fails** to let it fail instead: when the
connection failed, no answer came in time, or the status is not one that the workflow expects. The response is then not kept,
and branches on `Failed`, `Timeout` and `Unmatched status code` are no longer taken.

## Recovery of a parked run

Park records a delivery that the owner cannot safely complete. It preserves the run and the relevant deliveries in the store. Wait
for the host to report the parked run, then select that exact Park for recovery.
Recovery can restore waiting state or retry eligible selected deliveries.
Use the run and Park identity from the current read, since a stale selection
can refer to an earlier failure or creation.

A recovered run gets its messages in the order in which they arrived, whether
that was before, during or after the Park. An operator command has its place in
the same order: a command sent before an event takes effect before the run gets
that event. A command that was sent for the Park, and that is still waiting when
the run has recovered, is refused, because its selection no longer applies.

See the [Park design](architecture/observability.md#what-park-keeps) for the
capture protocol and [program scope](https://github.com/elsa-workflows/elsa-foundation/issues/4229#issuecomment-7142657677)
for the released recovery operations. The [classic fault guide](https://github.com/elsa-workflows/elsa-foundation/blob/18a16dee878106ac525aa9a861d851a200e43c55/docs/runtime-fault-behavior.md)
explains the earlier scheduler's fault and poison records.
