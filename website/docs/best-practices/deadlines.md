---
id: deadlines
title: Act when something takes too long
principles: [diagram-is-the-procedure, failure-and-rejection-differ]
capabilities: [delay, flowchart-paths, finish, send-http-request-timeout, event, http-endpoint-wait, create-user-task, user-task-inbox]
evidence: none
---

# Act when something takes too long

## Problem

A process waits for the first premium payment. Most policyholders pay within a week. Some never pay. Without a rule for them, their runs stay open for ever, the offer stays reserved, and nobody is told.

"How long do we wait, and what do we do then?" is a business question. The answer differs per step: remind after 14 days, cancel after 30; escalate an assessment after two working days; give up on a calculation after 20 seconds. When the answer is missing from the diagram, it ends up in an operator's weekly clean-up.

## Practice

**Give every wait a deadline path next to it. The deadline path is a business path: it reminds, escalates, or ends with its own result.**

```mermaid
flowchart LR
    A[Send payment request] --> B[Wait: first premium paid]
    A --> D[Wait 30 days]
    B --> C{Deadline passed?}
    C -->|No| E[Activate policy]
    C -->|Yes| F[Refund payment]
    D --> G{Paid in the meantime?}
    G -->|No| H[Cancel offer and inform applicant]
    G -->|Yes| I[Nothing to do]
```

Two paths leave "Send payment request" and run side by side. One waits for the payment, the other for 30 days. Both stay alive until one of them ends the run.

Five rules follow:

1. **A deadline is a business rule.** It has a duration, an owner, and an answer to "what then": remind, escalate, or end.
2. **The deadline is a durable Delay on its own path, never a loop that counts.** The run is stored while the Delay runs and survives a restart.
3. **The two paths race, and the diagram says who wins.** The other path is not stopped for you. Each path records in its own variable that it has continued, and checks the other's variable before it acts. For the moment in which both continue together, the system that owns the offer decides: "Cancel offer" answers "Already paid" and "Activate policy" answers "Offer cancelled", as outcomes.
4. **Escalation, "too late" and failure are three different things.** Escalation: the work goes on, and someone else is informed or takes over. "Too late": the process ends with a business result, such as a cancelled offer. Failure: a step could not do its work. Only the last is a fault. See [Tell failure from rejection](fail-and-reject.md).
5. **A deadline is "not before", not "exactly at".** A Delay can complete later than its duration when the host is stopped or busy. Do not build rules that depend on the minute.

## In the workflow

**A deadline on a wait** (an event, a call-back, a person):

1. Let two connections leave the step before the wait. One goes to the wait, the other to a **Delay**.
2. Enter the Delay's duration as a time span, for example `30.00:00:00` for 30 days. When the period differs per product, take the duration from a value of the case, for example the result of a decision. See [Vary behaviour per product or party](vary-per-product.md).
3. Give each path its own variable and set it in the path's first step: "payment received" on the wait path, "deadline passed" on the deadline path. See [Do work in parallel](parallel-work.md) for why each path writes its own variable.
4. After the Delay, check "payment received". If it is set, end the path. If not, continue with the "too late" procedure.
5. After the wait, check "deadline passed". Decide with the business what a late answer means: refund, reopen, or accept anyway. Draw that branch.
6. Connect the outcomes "Already paid" and "Offer cancelled" of the steps that change the offer. They are the answer for the case in which both paths passed their check.
7. End the "too late" procedure with **Finish** when the run has nothing left to do. Finish ends the workflow and whatever still waits in it, so the open wait does not keep the run alive. An open task of the run is withdrawn.
8. End the normal path with **Finish** as well when the process is done long before the Delay, so that the run does not stay open until the Delay completes.

**Remind first, then give up:** put the steps on one deadline path. Delay 14 days, check, send reminder, Delay 16 days, check, cancel. Do not start a second run to do the reminding.

**Escalate:** put the escalation on the deadline path and leave the wait open. After the Delay, check whether the work is done. If not, inform the person who is responsible for the team, with the case and the reason. The path does not set "deadline passed" and does not end the run: the task or the wait is still valid. For a task, the manager reassigns it in the inbox and the run continues with the answer of the new assignee. See [Hand a case to a person and continue](people-in-the-process.md). Give the escalation its own period, shorter than the period after which the process ends.

**A deadline on a call to another system:** set **Timeout** on **Send HTTP Request** and connect the **Timeout** outcome. Without a value the call is given 60 seconds. Decide what Timeout means for the business step: try a second source, continue without the optional data, or stop. See [Call another system](call-a-system.md).

Do not hold a reservation while a deadline runs. See [Protect an entity from concurrent change](protect-an-entity.md).

## Provided by the .NET engineer

| What | Why |
|---|---|
| Operations that refuse a change that comes too late, with an outcome: "Already paid", "Offer cancelled" | So the system that owns the entity decides when both paths act at the same moment. See [Protect an entity from concurrent change](protect-an-entity.md) |
| An "escalate" activity that informs the responsible person of a team, with the case, the step and the reason | So escalation is one step with a business name, and not a mail composed in a script |
| Connector activities that set their own timeout from the connection and report "no answer in time" in one agreed way | So the process engineer does not tune seconds per call. See [Call another system](call-a-system.md) |
| A "get state" operation for every operation that starts work elsewhere | So the deadline path can ask once before it declares the answer missing |
| An undo for every operation the "too late" path must take back | So "cancel the offer" is a step and not a note for operations. See [Undo partial work](undo-partial-work.md) |
| The agreed periods as named settings, when the business changes them without a new version of the process | So "30 days" is not typed in twelve diagrams. See [Use configuration, constants and feature flags](configuration.md) |

Signs that something is missing:

- The "too late" path ends in a step called "notify operations".
- An offer is cancelled and activated in the same minute, and nobody was told.
- The same period appears as a literal in many workflows and is changed in some of them.
- A deadline path cannot find out whether the other system did the work after all.
- An overdue task is found by a manager who scrolls through the group queue.

## Elsa 4 capabilities used

- **Delay**: suspends the run for a duration and completes with Done. The timer is stored with the run and survives a restart.
- **Flowchart paths**: several connections that leave one step run side by side; workflow variables are shared between them.
- **Finish**: ends the workflow at that point, with whatever still runs or waits in it.
- **Send HTTP Request**: the Timeout input and the Timeout outcome.
- **Event**, **HTTP Endpoint** and **Create User Task**, as the waits that a deadline guards. See [Wait for something outside the workflow](wait-for-an-event.md).
- **User task inbox**: a manager reassigns an open task to another person or group.

The Match deadline input on Event is not a deadline in this sense. It limits until when an event may still resume the wait. It does not wake, time out or cancel the wait. Use a Delay path to act.

## Signs it is going wrong

- Runs that have been waiting for longer than any business rule allows.
- A loop that adds one to a counter, waits a minute and asks again.
- A separate scheduled workflow that searches for runs that are "stuck" and ends them.
- A timeout that is reported as a server error to the customer.
- A payment that arrives after the cancellation and is silently lost, or silently activates the policy.
- An escalation that ends the task, so that the work of the first person is lost.
- A deadline whose duration nobody in the business recognises.

## Checks

- [ ] Every wait for an event, a call-back or a person has a deadline path with a Delay.
- [ ] Every deadline path reminds, escalates or ends in a business result. None ends in a fault or in "notify operations".
- [ ] The path after the wait checks whether the deadline has passed, and the path after the Delay checks whether the answer arrived.
- [ ] Each of the two paths writes its own variable.
- [ ] The steps that change the entity on either path have a connected outcome for "the other side was first".
- [ ] An escalation leaves the wait or the task open.
- [ ] Every Send HTTP Request has a Timeout and a connected Timeout outcome.
- [ ] No loop counts time.
- [ ] The duration of every deadline is named in the description of the step, with the business rule it comes from.
