# Elsa.Workflows.Runtime.Api

Serves the workflow runtime API's Runs list, run summaries and activity timelines on an engine shell.

- `WorkflowsRuntimeApi` serves the engine routes with the shared Runtime HTTP package.
- The host registers `EngineRuns` with the selected engine store and tenant. An ordinary Runs list
  shows that tenant's engine runs, filtered by definition, status, date and run kind. The shared Runtime
  HTTP projection applies paging and per-run authorization.
- Each run maps to a `WorkflowExecutionState`. Its actor reference is the execution id. The executable it pins comes
  from the shell's executable store, by the workflow the run executes (an artifact on a publishing host); an artifact
  the store does not hold shows no version or hash. Its status
  maps Finished to Completed and a suspended run to Suspended. Its start is the time of the turn that created its state,
  which the workflow actor keeps in its header (a run started before the actor kept it shows the epoch: start unknown),
  and its end is the actor's end. Its correlation ID and instance name are the `correlationId` and `instanceName`
  labels a Correlate or Set Name left on the instance. The summary carries no activity, incident or incident health
  counts: they are null, and Studio shows them as not reported. Clients can load the activity timeline separately.
- Run details authorize structure and sensitive values for the exact committed engine run. The retained
  API admits an isolated Test Run only through its matching scope and engine binding. Balanced runs
  report boundary-level inspection because one turn can commit several activities.
- Run details list each workflow variable's current value (`variables`, spec 1266): the value the run's last commit
  holds, read from the committed Native state through the foundation's optional `IActorCommittedStateReads`, while the
  run runs, is suspended or has ended. A reader without the sensitive-inspect permission sees each variable redacted, as
  outputs are; a sensitive declaration is redacted for every reader. A run whose state or executable cannot be read
  (a store read that timed out or failed transiently included), and an activity's Test Run, carry no
  `variables`.
- Run details list the run's incidents, each on the step that raised it, in the order they were raised. They come from the
  journal the activity timeline reads, so the run and its steps report the same incidents, with the same step names and
  redaction. A container that faults with its child names the child as the cause; a reader that withholds text a sensitive
  input could be echoed in follows it. The journal is read only when the run can have an incident: the committed state of a
  run that goes on or completed under the Fault strategy shows that none was raised. When the
  journal is needed and cannot be read, the details request fails, because an empty list would say that nothing went wrong.
  A run without a Full journal lists none.
- Run details mark the activity timeline for separate loading in Studio. Browse and point inspection use the Native model's committed Full journal,
  including Flowchart runs. The timeline uses turn times and shows activity order and nesting. For runs already in
  progress when this evidence was introduced, the timeline begins with the first recorded frame start.

## Cancel

`POST runtime/workflows/instances/{workflowExecutionId}/cancel` cancels a running or suspended run. The host advertises it
as the runtime capability link `workflow-instance-cancel`, beside `workflow-instance-delete`,
`workflow-instance-recovery` and `workflow-instances-retry`, when it serves the engine's operator ingress.

- The caller needs the runtime manage permission (`workflows/runtime:manage`) and the run's resource policy must let it
  manage the run, in its own tenant. A caller without the permission gets `403`. A caller the run's policy refuses, a
  missing run and an isolated Test Run get `404`; a Test Run stops through its own scope. The policy is asked once per
  request, before the first Terminate, so a policy that denies managing an ended run still lets this request report its
  own cancellation.
- The route sends the foundation's Terminate operator for the run's selected revision, the same path Delete takes for an
  active run, and answers `200` with `{ workflowExecutionId, status: "Cancelled" }` once the run reads as Cancelled. The
  Runs list then finds it under the Cancelled status.
- Cancelling a run that is already Cancelled answers the same `200` when the caller may still manage the Cancelled run;
  a caller whose policy denies managing ended runs gets `404` on that repeat. A run that completed or faulted answers `409` and
  stays as it is; a faulted run that is parked says to recover or delete it instead. A run with no selected revision to
  terminate also answers `409`. A run that keeps changing answers `503`, as does a cancellation that does not settle
  within 5 seconds or whose Terminate the foundation reports as timed out: the Terminate may have been admitted, so the
  outcome is unknown, and the problem detail says to refresh and try again. Any other refusal of the Terminate answers
  `409`, for example when too many operator requests for the run are already waiting for a reply.

## While the database is away

`DatabaseFailures.IsTemporary` in Primitives decides for every route whether a failure is a short outage or a
defect, also when Entity Framework wraps the provider's error. An outage answers `503` and a defect answers `500`.
The answer to a `POST` has no `Retry-After`, because the request may have been carried out before the connection was lost.
Every other method can be repeated without harm and gets one.

## Read boundaries

A Runs list request reads the tenant's engine runs, restricted to a definition when the request names one, before projecting the API page.
Activity browse replays the requested run's journal through the committed
revision captured by its first read and fixes that revision across cursors. Point inspection keeps only the requested frame
and can stop when that frame reaches a terminal status. Both confirm the exact run still exists before returning.

Point inspection of a frame that has an incident or a warning also reads the run's source reference, which holds the
names the author gave the steps. A step the message names is shown as `'Name' (id)`; the journal keeps the id alone.
A run without a source reference, a reference of another executable (a Test Run's child carries its parent's), and a
step without a name read as stored. An id is read whole, among every step of the run's executable, before its name is
looked up: a named id inside a longer one that has no name is not named.

The engine run details defer activities. Workbench retains named JSON results at the terminal
workflow history checkpoint, up to the checkpoint byte and JSON depth limits. Final results are available even when
the workflow records no step values. The run details authorize inspection before reading values. Structure-only
callers see redacted output names. Retirement removes the result with its history. Engine headers and journal reads carry
no output values.

The shipped store uses [`StoreFormat.Current`](../../../../../../../foundation/Actors/src/Persistence/EntityFrameworkCore/Commits/EfStore.Versions.cs).
EF migrations create its tables on PostgreSQL and SQLite.
