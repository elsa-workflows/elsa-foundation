# Operate and recover runs

## Problem

At night the policy administration is down for ten minutes. In that time forty runs of "Issue policy" cannot register their policy. Each customer has paid. Nobody is at a desk.

What happens next decides whether this is an incident or a week of repair work. In one setup every run tried again by itself, most succeeded, and three were waiting for a person in the morning. In another setup each workflow had its own retry loop and its own "report the error" steps, none of them the same. Some runs ended as if they had finished. The callers were asked to send their requests again, and some policies were issued twice.

## What you get without doing anything

- A step that cannot do its work [faults](../glossary.md#fault). With the incident strategy Fault, the run stops there with an [incident](../glossary.md#incident) and keeps what it had done.
- Every run has a status: Pending, Running, Suspended, Completed, Faulted or Cancelled.
- The list of runs can be filtered on **Needs attention**, status and incident health.
- Every run shows its **Timeline**, with the committed steps, and an **Issues** tab, with its incidents, a suggested next step and the actions the host offers.
- An operator can retry a step, act on a waiting compensation, recover a parked run, or cancel a running or suspended run. Each action is recorded with who, when and why.
- A run that the host cannot safely deliver to is parked. The host keeps the run and the delivery until someone acts.
- A child run that its parent waits for is cancelled with its parent.

Not done for you: nobody is told when a run faults, nobody owns the incidents, and a failed call is not tried again unless the activity that makes it does so.

## Practice

**A technical failure is retried by the activity, not by the diagram. When retrying does not help, the run stops with an incident, a named team repairs the cause, and the same run continues. The caller does not send the request again.**

```mermaid
flowchart LR
    A[Step cannot do its work] --> B{Did a retry<br/>inside the activity help?}
    B -->|Yes| C[Run goes on.<br/>Nothing to see in the diagram]
    B -->|No| D[Fault: the run stops<br/>with an incident]
    D --> E[Operations sees it<br/>and repairs the cause]
    E --> F[Operator retries or recovers<br/>the same run]
    F --> C
```

| Situation | Use |
|---|---|
| Later steps depend on the failed step | Incident strategy **Fault**: the run waits for operations at the point of failure |
| The remaining work does not depend on the failed step | Incident strategy **Continue with incidents** |
| The case must end for a business reason | A business path in the diagram, such as "Withdraw application" |
| A run must stop and the workflow has no business path for it | **Cancel run** by an operator |

## Why

- **One retry policy per system, not per diagram.** When each workflow draws its own loop, every call behaves differently and nobody can say how often a call is tried.
- **The run already holds the work done.** A new request for the same case repeats that work, and a payment or a letter can happen twice.
- **The incident is the report.** A drawn "report the error" path is one more thing that can fail, and it hides the fault from the run list.
- **An incident without an owner is not seen.** Faulted runs then grow old until a customer calls.
- **Recovery repeats steps.** A step that is not safe to repeat turns a repair into a second problem.

## Rules

1. **Retries and timeouts are settings of an activity or of the host.** No loop, counter or Delay is drawn to try a call again.
2. **A failure that retrying did not solve is a fault.** The run stops where it failed and keeps what it had done. See [Tell failure from rejection](fail-and-reject.md).
3. **Every incident has an owner.** A named team watches open incidents every working day and knows what to do for each fault code.
4. **A run is recovered, not replaced.** The operator repairs the cause and retries the failed step in the same run. A new request for the same case is the last resort.
5. **Every step can run a second time without harm.** Recovery repeats steps. See [Survive a repeated request](repeat-safely.md).
6. **Ending a case is a business path; stopping a run is Cancel.** Deleting a run is not the way to stop it.

## In the workflow

The [workflow engineer](../glossary.md#workflow-engineer):

1. Choose the [incident strategy](../glossary.md#incident-strategy) in the workflow's **Properties**, under **Failure handling**, field **Incident strategy**. Choose **Fault** when later steps depend on the failed one. Choose **Continue with incidents** only when the remaining work is independent of the failed step. "Use host default" leaves the choice to the host. Write the reason for the choice in the workflow's description.
2. Do not draw a retry loop and do not draw a path that reports a failure to operations. The incident is the report.
3. On **Send HTTP Request**, set **Timeout** to what the business can wait for this call. It is 60 seconds when you set nothing. When 60 seconds is what the business wants, write that in the step's description. Connect the **Timeout** and **Failed** outcomes only when the business has a different path for them. When there is none, end them with **Fault** so that an incident is opened.
4. Make each step safe to repeat before you rely on recovery: a write carries an [operation key](../glossary.md#operation-key) that the receiving system recognises. See [Survive a repeated request](repeat-safely.md).
5. Put writes that a later failure must undo in a **Compensation Scope**. See [Undo partial work](undo-partial-work.md).
6. Give a long process its own business path to stop a case, for example "Withdraw application". Ending a case is a business decision and belongs in the diagram. See [Keep a process alive for days or months](long-running-process.md).
7. Write in the workflow's description who owns its incidents, how soon an incident is repaired, and what the caller is told while a run waits for repair.

Operations:

1. Open the list of runs each working day. Use **Needs attention**, or under **More filters** set **Status** to Faulted or **Incident health** to "Needs intervention" or "Active incidents".
2. Open the run. The **Timeline** shows the committed steps. The **Issues** tab lists the incidents. **Open incident details** shows a next step, the message and the technical details.
3. Repair the cause first: the system that was down, the connection, the data.
4. Act on the incident with **Retry**, or with the decision the incident offers. A compensation that waits for a person offers **Retry**, **Resolve…** and **Abandon recovery…**, each with a reason that stays on the run.
5. For a run that shows "This run is parked", choose **Recover**.
6. To stop a running or suspended run that must not go on, choose **Cancel run** in the run's header or in the row menu of the Runs list, and confirm. The run ends as Cancelled and keeps its history. A child run that it waits for is cancelled with it. When the workflow has a business path to end the case, start that path instead, so that the caller and the system of record are told.
7. Delete a run only when it has ended and is no longer needed. Deleting cannot be undone and removes the run's history.

These actions need the `workflows/runtime:manage` permission. Reading runs needs `workflows/runtime:read`. See [Control who may start, act, see and change](control-access.md).

## Building blocks

| Building block | Kind | You need it when |
|---|---|---|
| Retry with back-off inside every connector activity, for failures that can pass: a time-out, a refused connection, a "try again later" answer | Connector activity | A loop with a counter and a Delay is drawn around a call, or nobody can say how many times a call is tried |
| The number of attempts, the waiting time and the time-out per connection or per system | Host setting | A time-out is found in production because nobody set one, or changing a retry needs a new version of a workflow |
| A fault with a stable code, a category and "can be retried", raised only when the attempts are used up | Connector activity | Every incident has the same code and a technical message |
| Operation keys passed to the receiving system on every write | Connector activity | An operator retries a run and the customer gets two letters |
| An alert when a run faults, an incident stays open or a run is parked | Report | Operations hears about a faulted run from the customer, or faulted runs are weeks old |
| A runbook per fault code: what it means, who repairs it, whether to retry | Agreement | Recovery depends on one person |
| An incident strategy for fault categories that need other handling than stop or continue | Host setting | Neither Fault nor Continue with incidents fits a category of failure |
| The reply deadline of HTTP endpoints, and how long finished, cancelled and faulted runs are kept | Host setting | Callers wait too long for an answer, or old runs are removed by hand |
| Roles that give operations `workflows/runtime:manage` without the right to change or publish workflows | Permission | The people who recover runs can also change the process |

When you ask for a connector activity, say which failures of the system can pass, how long the business can wait for an answer, and which fault codes an operator must be able to tell apart. See [Extending the toolbox](extending-the-toolbox.md).

## Elsa 4 capabilities used

- **Incident strategies Fault and Continue with incidents**: chosen per workflow under Failure handling, with a host default. The choice is part of the published version.
- **Other incident strategies**: a strategy built in code for certain fault categories, chosen like the built-in ones. *Not yet run by the default host.*
- **Incidents**: each has a status (Open, Blocking, Resolved, Suppressed), a severity, a failure type, a message and the activity it belongs to. A blocking incident needs a person.
- **Run statuses**: Pending, Running, Suspended, Completed, Faulted, Cancelled.
- **Run list filters**: Needs attention, Running, Status, Incident health, correlation and date range.
- **Timeline and Issues on a run**: the committed steps, the incidents, a suggested next step and the actions the host offers.
- **Operator actions**: Retry on an incident that waits for an operator; Retry, Resolve and Abandon recovery on a waiting compensation; each recorded with who, when and why.
- **Cancel run**: an operator cancels a running or suspended run from the run's header, from the Runs list or through the API.
- **Park and recovery**: a parked run keeps its state and its deliveries; Recover continues it. Parked runs are not removed by the retention rule.
- **[Send HTTP Request](../reference/activities/http/send-http-request.md)**: a Timeout input and the outcomes Done, Failed, Timeout, "Unmatched status code" and ResponseTooLarge. It does not try a failed call again.
- **[Dispatch Workflow](../reference/activities/runtime/dispatch-workflow.md)**: a child run that the parent waits for is cancelled with its parent.
- **[Compensation Scope](../reference/activities/compensation/compensation-scope.md)**: retries a failed compensation by itself, with a set number of attempts and back-off, before it asks an operator. *Not yet run by the default host.*
- **[HTTP Endpoint reply deadline](../reference/activities/http/http-endpoint.md)**: a host setting, 30 seconds unless changed; a run that does not answer in time is answered with 408.
- **Run retention**: host settings per end state.

## Checks

- [ ] No loop in the diagram exists only to try a failed call again.
- [ ] No path in the diagram exists only to report a technical failure to operations.
- [ ] No failure path dispatches a workflow whose only job is to report the failure.
- [ ] The workflow's description gives the reason for its incident strategy.
- [ ] Every Send HTTP Request has a Timeout, or its step description says that the default of 60 seconds is meant.
- [ ] No Timeout outcome leads to a normal end.
- [ ] No Failed outcome leads to a normal end.
- [ ] No run of the workflow completed while a step in it faulted, unless the workflow uses Continue with incidents.
- [ ] Every step that writes to another system is safe to repeat.
- [ ] The workflow's description names the team that owns its incidents.
- [ ] Every fault code the workflow can raise has an entry in the runbook.
- [ ] An alert exists for faulted runs.
- [ ] An alert exists for open incidents.
- [ ] An alert exists for parked runs.
- [ ] No faulted run of the workflow is older than the repair period in the workflow's description.
- [ ] No faulted or cancelled run of the workflow is followed by a run for the same case that was started by hand.
- [ ] Operations holds `workflows/runtime:manage`.
- [ ] Operations does not hold the right to publish.
