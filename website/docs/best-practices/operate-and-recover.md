---
id: operate-and-recover
title: Operate and recover runs
principles: [failure-and-rejection-differ, diagram-is-the-procedure]
capabilities: [incident-strategies, incidents, run-statuses, run-filters, operator-actions, park-recovery, send-http-request-timeout, run-retention, runtime-permissions]
evidence: field
---

# Operate and recover runs

## Problem

At night the policy administration is down for ten minutes. In that time forty runs of "Issue policy" cannot register their policy. Each customer has paid. Nobody is at a desk.

What happens next decides whether this is an incident or a week of repair work. In one setup every run tried again by itself, most succeeded, and three were waiting for a person in the morning. In another setup each workflow had its own retry loop and its own "report the error" steps, none of them the same. Some runs ended as if they had finished. The callers were asked to send their requests again, and some policies were issued twice.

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

Five rules follow:

1. **Retries and timeouts are settings of an activity or of the host.** No loop, counter or Delay is drawn to try a call again.
2. **A failure that retrying did not solve is a fault.** The run stops where it failed and keeps what it had done. See [Tell failure from rejection](fail-and-reject.md).
3. **Every incident has an owner.** A named team watches open incidents every working day and knows what to do for each fault code.
4. **A run is recovered, not replaced.** The operator repairs the cause and retries the failed step in the same run. A new request for the same case is the last resort.
5. **Every step can run a second time without harm.** Recovery repeats steps. See [Repeat safely](repeat-safely.md).

## In the workflow

The process engineer:

1. Choose the incident strategy in the workflow's **Properties**, under **Failure handling**, field **Incident strategy**. Choose **Fault** when later steps depend on the failed one. The run then waits for operations at the point of failure. Choose **Continue with incidents** only when the remaining work is independent of the failed step. "Use host default" leaves the choice to the host.
2. Do not draw a retry loop and do not draw a path that reports a failure to operations. The incident is the report.
3. On **Send HTTP Request**, set **Timeout** to what the business can wait for this call. It is 60 seconds when you set nothing. Connect the **Timeout** and **Failed** outcomes only when the business has a different path for them. When there is none, end them with **Fault** so that an incident is opened.
4. Make each step safe to repeat before you rely on recovery: a write carries a key that the receiving system recognises. See [Repeat safely](repeat-safely.md).
5. Put writes that a later failure must undo in a **Compensation Scope**. See [Undo partial work](undo-partial-work.md).
6. Give a long process its own business path to stop a case, for example "Withdraw application". Ending a case is a business decision and belongs in the diagram. See [Keep a process alive for days or months](long-running-process.md).
7. Write in the workflow's description who owns its incidents and what the caller is told while a run waits for repair.

Operations:

1. Open the list of runs each working day. Use **Needs attention**, or under **More filters** set **Status** to Faulted or **Incident health** to "Needs intervention" or "Active incidents".
2. Open the run. The **Timeline** shows the committed steps. The **Issues** tab lists the incidents. **Open incident details** shows a next step, the message and the technical details.
3. Repair the cause first: the system that was down, the connection, the data.
4. Act on the incident with **Retry**, or with the decision the incident offers. A compensation that waits for a person offers **Retry**, **Resolve…** and **Abandon recovery…**, each with a reason that stays on the run.
5. For a run that shows "This run is parked", choose **Recover**. The host parks a run when it cannot safely complete a delivery to it, and keeps the run and the delivery until someone acts.
6. Delete a run only when the case is handled another way. An active run is stopped first, and the deletion cannot be undone.

These actions need the `workflows/runtime:manage` permission. Reading runs needs `workflows/runtime:read`. See [Control who may start, act, see and change](control-access.md).

## Provided by the .NET engineer

| What | Why |
|---|---|
| Retry with back-off inside every connector activity, for failures that can pass: a time-out, a refused connection, a "try again later" answer | So the diagram has no retry loop and every call to a system behaves the same |
| The number of attempts, the waiting time and the time-out as host settings per connection or per system | So operations can change them without a new version of a workflow |
| A fault with a stable code, a category and "can be retried", raised only when the attempts are used up | So the operator knows whether a retry after repair makes sense |
| Operation keys passed to the receiving system on every write | So a retried step does not write twice. See [Repeat safely](repeat-safely.md) |
| An alert when a run faults, an incident stays open or a run is parked, built on the runs API and on the host's logs and telemetry | So the owning team is told and does not have to look |
| A runbook per fault code: what it means, who repairs it, whether to retry | So recovery does not depend on one person |
| A custom incident strategy, when certain fault categories need other handling | The two built-in ones cover stop and continue |
| Host settings for the reply deadline of HTTP endpoints and for how long finished, cancelled and faulted runs are kept | So callers get an answer in time and old runs are removed by rule, not by hand |
| Roles that give operations `workflows/runtime:manage` without the right to change or publish workflows | So recovering a run and changing a process stay apart |

Signs that something is missing:

- A process engineer asks how many times a call is tried, and nobody can say.
- An operator retries a run and the customer gets two letters.
- Operations hears about a faulted run from the customer.
- Every incident has the same code and the message of an exception.

## Elsa 4 capabilities used

- **Incident strategies**: Fault and Continue with incidents, chosen per workflow under Failure handling, with a host default. The choice is part of the published version.
- **Incidents**: each has a status (Open, Blocking, Resolved, Suppressed), a severity, a failure type, a message and the activity it belongs to. A blocking incident needs a person.
- **Run statuses**: Pending, Running, Suspended, Completed, Faulted, Cancelled.
- **Run list filters**: Needs attention, Running, Status, Incident health, correlation and date range.
- **Timeline and Issues on a run**: the committed steps, the incidents, a suggested next step and the actions the host offers.
- **Operator actions**: Retry on an incident that waits for an operator; Retry, Resolve and Abandon recovery on a waiting compensation; each recorded with who, when and why.
- **Park and recovery**: a parked run keeps its state and its deliveries; Recover continues it. Parked runs are not removed by the retention rule.
- **Send HTTP Request**: a Timeout input and the outcomes Done, Failed, Timeout and "Unmatched status code".
- **Dispatch Workflow**: a child run that the parent waits for is cancelled with its parent.
- **Compensation Scope**: retries a failed compensation by itself, with a set number of attempts and back-off, before it asks an operator.
- **HTTP Endpoint reply deadline**: a host setting, 30 seconds unless changed; a run that does not answer in time is answered with 408.
- **Run retention**: host settings per end state.

Retrying a failed call to a system is the work of the activity that makes the call. Send HTTP Request reports a failure through its outcomes; for a system that needs retries, use a connector activity. See [Call a system](call-a-system.md).

## Signs it is going wrong

- A loop with a counter and a Delay around a call.
- The same "report the error" steps after many activities, or a dispatch to an "incident" workflow on every failure path.
- Faulted runs that are weeks old.
- Callers are asked to send the request again after a failure.
- Runs that completed while a step in them failed, and nobody chose Continue with incidents on purpose.
- Operators delete faulted runs and start new ones by hand.
- A time-out is discovered in production because nobody set one.

## Checks

- [ ] No loop in the diagram exists only to try a failed call again.
- [ ] No path in the diagram exists only to report a technical failure to operations.
- [ ] The incident strategy is chosen on purpose and the reason is in the description.
- [ ] Every Send HTTP Request has a Timeout that the business agreed, or uses the default on purpose.
- [ ] Timeout and Failed outcomes lead to a business path or to a Fault, never to a normal end.
- [ ] Every step that writes to another system is safe to repeat.
- [ ] The description names the team that owns the workflow's incidents.
- [ ] Every fault code the workflow can raise has a runbook entry.
- [ ] An alert exists for faulted runs, open incidents and parked runs.
- [ ] Operations holds `workflows/runtime:manage` and does not hold the right to publish.
