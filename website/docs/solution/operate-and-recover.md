# Operate and recover runs

## Problem

At night, the policy administration is not available for ten minutes. In that time, forty runs of "Issue policy" cannot register their policy. Each customer has paid. Nobody is at a desk.

What happens next decides if this is one incident or a week of repair work. In one organisation, each run retried automatically, and most runs continued. In the morning, three runs waited for a person. In another organisation, each workflow had its own retry loop and its own "report the failure" steps, all different. Some runs ended as if they were complete. The callers had to send their requests again, and the policy administration issued some policies twice.

## What Elsa 4 does for you

- If a step cannot do its work, it [faults](../glossary.md#fault). With the incident strategy Fault, the run ends Faulted with an [incident](../glossary.md#incident). It keeps the work that it did before.
- Each run has a status: Running, Suspended, Completed, Faulted or Cancelled.
- You can filter the list of runs on the workflow, status, correlation and date. The list shows how many runs match.
- Each run shows its **Timeline** with the committed steps. An incident shows on the step that faulted, in the Timeline and in the inspection of that step.
- An operator can recover a parked run, or cancel a running or suspended run.
- If the host cannot safely deliver to a run, it parks the run. The host keeps the run and the delivery until a person acts.
- If a parent waits for a child run, the host cancels the child run with its parent.

Elsa does not do this for you: nobody gets a message when a run faults, and nobody owns the incidents. The host does not retry a failed call, unless the activity that makes the call does so.

## Practice

**The activity retries a technical failure, not the diagram. If the retry does not help, the run stops with an incident. A named team repairs the cause. Then the operator recovers the run, or starts the case again if the run has ended. The caller does not send the request again.**

```mermaid
flowchart LR
    A[Step cannot do its work] --> B{Did a retry<br/>inside the activity help?}
    B -->|Yes| C[Run goes on.<br/>Nothing to see in the diagram]
    B -->|No| D[Fault: the run stops<br/>with an incident]
    D --> E[The operator sees it<br/>and repairs the cause]
    E --> F[Operator recovers the run,<br/>or starts the case again]
    F --> C
```

| Situation | Use |
|---|---|
| Later steps depend on the failed step | Incident strategy **Fault**: the run ends as Faulted at the step that failed, with an incident |
| The remaining work does not depend on the failed step | Incident strategy **Continue with incidents** |
| A person can repair the cause, and the case must then continue | Incident strategy **Wait for retry**: the failed step waits until an operator retries it |
| The case must end for a business reason | A business path in the diagram, such as "Withdraw application" |
| A run must stop, and the workflow has no business path for it | **Cancel run** by an operator |

## Why

- **One retry policy for each system, not for each diagram.** If each workflow draws its own loop, each call behaves differently. Then nobody knows how many attempts a call gets.
- **The run already holds the work that it did.** A new request for the same case does that work again. A payment or a letter can happen twice.
- **The incident is the report.** A drawn "report the failure" path is one more thing that can fail. It also hides the fault from the list of runs.
- **If an incident has no owner, nobody sees it.** Then faulted runs get old until a customer calls.
- **Recovery repeats steps.** If a step is not safe to repeat, a repair causes a second problem.

## Rules

1. **The activity or the host sets the number of attempts and the timeouts.** Do not draw a loop, a counter or a Delay to retry a call.
2. **A failure that a retry did not solve is a fault.** The run stops where it failed and keeps the work that it did. See [Separate refusals, exceptions and failures](../best-practices/refusals-exceptions-failures.md).
3. **Each incident has an owner.** A named team looks at open incidents each working day. The team knows what to do for each fault code.
4. **Recover a run if the host offers it.** The operator repairs the cause first. If the run ended as Faulted, only the operator starts the case again.
5. **Each step can run a second time without harm.** Recovery repeats steps. See [Stay consistent across systems](../best-practices/stay-consistent.md).
6. **A business path ends a case. Cancel stops a run.** Do not delete a run to stop it.

## In the workflow

The [workflow engineer](../glossary.md#workflow-engineer):

1. Choose the [incident strategy](../glossary.md#incident-strategy) in the **Properties** of the workflow, under **Failure handling**, field **Incident strategy**.
2. If later steps depend on the failed step, choose **Fault**. Choose **Continue with incidents** only if the remaining work does not depend on the failed step. Choose **Wait for retry** if an operator must continue the same run after the repair. It needs the persistence mode Balanced or Durable. With "Use host default", the host makes the choice. Write the reason for the choice in the description of the workflow.
3. Do not draw a retry loop. Do not draw a path that reports a failure to the operator. The incident is the report.
4. On **Send HTTP Request**, set **Timeout** to the time that the business can wait for this call. If you set nothing, it is 60 seconds. If the business wants 60 seconds, write that in the description of the step.
5. Connect the **Timeout** and **Failed** outcomes only if the business has a different path for them. If it has none, turn on **Fail when the request fails**. Then the step faults, and the incident strategy applies.
6. Before you depend on recovery, make each step safe to repeat. A write carries an [operation key](../glossary.md#operation-key) that the other system recognises. See [Stay consistent across systems](../best-practices/stay-consistent.md).
7. If a later failure must undo a write, use the form with two workflows in [Stay consistent across systems](../best-practices/stay-consistent.md). The default host does not run **Compensation Scope** yet.
8. Give a long workflow its own business path to stop a case, for example "Withdraw application". To end a case is a business decision, so it belongs in the diagram. See [Plan for cancellation and changes of mind](../best-practices/cancel-and-change.md).
9. In the description of the workflow, write who owns its incidents and how soon the team repairs an incident. Also write what the caller gets as an answer until the case is repaired.

The operator:

1. Open the list of runs each working day. Use **Needs attention**. Or set the filter **Status** to Faulted.
2. Open the run. The **Timeline** shows the committed steps. The **Issues** tab lists the incidents. **Open incident details** shows a next step, the message and the technical details.
3. Repair the cause first: the system that was not available, the connection or the data.
4. If the incident offers **Retry**, use it. It does so for a failed step under **Wait for retry**. It also does so for a failed item of **Bulk Dispatch Workflows** with **Retry failed items** on. To retry several runs at once, select them in the Runs list. With the incident strategy **Fault**, any other fault ends the run. Check which writes that run did. Then start the case again, or complete it by hand.
5. A compensation that waits for a person offers **Retry**, **Resolve…** and **Abandon recovery…**. Give a reason for each. The reason stays on the run.
6. If a run shows "This run is parked", choose **Recover**.
7. A running or suspended run must sometimes stop. To stop it, choose **Cancel run** in the header of the run. Or choose it in the row menu of the Runs list. Then confirm.
8. The run ends as Cancelled and keeps its history. If it waits for a child run, the host cancels that child run too.
9. If the workflow has a business path to end the case, start that path instead. Then the caller and the system of record get the result.
10. Delete a run only if it has ended and nobody needs it. You cannot undo a delete, and it removes the history of the run.

These actions need the `workflows/runtime:manage` permission. To read runs, you need `workflows/runtime:read`. See [Control who may start, act, see and change](control-access.md).

## Building blocks

| Building block | Kind | You need it when |
|---|---|---|
| Retries with back-off in each connector activity, for failures that can pass: a time-out, a refused connection, a "try again later" answer | Connector activity | A person draws a loop with a counter and a Delay around a call. Or nobody knows how many attempts a call gets |
| The number of attempts, the waiting time and the time-out for each connection or system | Host setting | Somebody finds a missing time-out in production. Or a change to a retry needs a new version of a workflow |
| A fault with a stable code, a category and "can be retried", only after the last attempt | Connector activity | Each incident has the same code and a technical message |
| Operation keys that each write gives to the other system | Connector activity | An operator retries a run, and the customer gets two letters |
| A warning when a run faults, when an incident stays open or when the host parks a run | Report | The operator learns about a faulted run from the customer. Or faulted runs are weeks old |
| A runbook for each fault code: what it means, who repairs it, and if a retry helps | Agreement | Recovery depends on one person |
| An incident strategy for fault categories that need an answer other than stop, continue or wait for a retry | Host setting | None of the three ready strategies fits a category of failure |
| The reply deadline of HTTP endpoints, and how long the host keeps finished, cancelled and faulted runs | Host setting | Callers wait too long for an answer. Or a person removes old runs by hand |
| Roles that give the operator `workflows/runtime:manage` without the right to change or publish workflows | Permission | The people who recover runs can also change the workflow |

When you ask for a connector activity, say which failures of the system can pass. Say how long the business can wait for an answer. Say which fault codes an operator must be able to tell apart. See [Catalogue of building blocks](../best-practices/building-blocks.md).

## Elsa 4 capabilities used

- **Incident strategies Fault, Continue with incidents and Wait for retry**: chosen for each workflow under Failure handling, with a host default. The choice is part of the published version.
- **Other incident strategies**: a strategy built in code for specific fault categories, which you choose like the built-in strategies. *Not yet run by the default host.*
- **Incidents**: each has a status, Open or Blocking, a severity, a failure type, a message and the activity that it belongs to. A blocking incident needs a person.
- **Run statuses**: Running, Suspended, Completed, Faulted, Cancelled.
- **Run list filters**: the workflow, Running, Status, execution id, executable, correlation and date range.
- **Needs attention**: lists the faulted runs and the runs that wait for a retry.
- **Timeline of a run**: the committed steps, with the incident on the step that faulted.
- **Issues tab**: the incidents of a run in one list, with a suggested next step and the actions that the host offers.
- **Operator actions**: Cancel and Recover.
- **Operator action records**: the host records who did each action, when and why. *Not yet run by the default host.*
- **Retry of a failed item**: with **Retry failed items** on, a **Bulk Dispatch Workflows** step waits at the failed item, and an operator retries it. It needs the persistence mode Balanced or Durable.
- **Retry of a failed step**: under **Wait for retry**, the failed step waits with its input values, and an operator retries it. The run shows the attempts. It needs the persistence mode Balanced or Durable.
- **Compensation operator actions**: Retry, Resolve and Abandon recovery on a waiting compensation. *Not yet run by the default host.*
- **Cancel run**: an operator cancels a running or suspended run from the header of the run, from the Runs list or through the API.
- **Park and recovery**: a parked run keeps its state and its deliveries. Recover continues it. The retention rule does not remove parked runs.
- **[Send HTTP Request](../reference/activities/http/send-http-request.md)**: has a Timeout input and the outcomes Done, Failed, Timeout and ResponseTooLarge. With expected status codes, each code is an outcome and "Unmatched status code" replaces Done. It does not retry a failed call. With **Fail when the request fails** on, it faults instead of the outcomes Failed, Timeout and Unmatched status code.
- **[Dispatch Workflow](../reference/activities/runtime/dispatch-workflow.md)**: if the parent waits for a child run, the host cancels the child run with its parent.
- **[Compensation Scope](../reference/activities/compensation/compensation-scope.md)**: retries a failed compensation automatically, with a set number of attempts and back-off, before it asks an operator. *Not yet run by the default host.*
- **[HTTP Endpoint reply deadline](../reference/activities/http/http-endpoint.md)**: a host setting of 30 seconds by default. If a run does not answer in time, the caller gets 408.
- **Run retention**: host settings for each end state.

## Checks

- [ ] No loop in the diagram exists only to try a failed call again.
- [ ] No path in the diagram exists only to report a technical failure to the operator.
- [ ] No failure path dispatches a workflow whose only job is to report the failure.
- [ ] The description of the workflow gives the reason for its incident strategy.
- [ ] Each Send HTTP Request has a Timeout, or the description of its step says that the business wants the default of 60 seconds.
- [ ] No Timeout outcome goes to a normal end.
- [ ] No Failed outcome goes to a normal end.
- [ ] No run of the workflow completed while a step in it faulted, unless the workflow uses Continue with incidents.
- [ ] Each step that writes to another system is safe to repeat.
- [ ] The description of the workflow names the team that owns its incidents.
- [ ] Each fault code that the workflow can raise has an entry in the runbook.
- [ ] A warning exists for faulted runs.
- [ ] A warning exists for open incidents.
- [ ] A warning exists for parked runs.
- [ ] No faulted run of the workflow is older than the repair period in the description of the workflow.
- [ ] For each faulted or cancelled run of the workflow, only the operator started a new run for the same case, after the repair.
- [ ] The operator holds `workflows/runtime:manage`.
- [ ] The operator does not hold the right to publish.
