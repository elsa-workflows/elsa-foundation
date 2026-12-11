# Act when something takes too long

## Problem

A process waits for the first premium payment. Most policyholders pay within a week. Some never pay. Without a rule for them, their runs stay open for ever, the offer stays reserved, and nobody is told.

"How long do we wait, and what do we do then?" is a business question. The answer differs per step: remind after 14 days, cancel after 30; escalate an assessment after two working days; give up on a calculation after 20 seconds. When the answer is missing from the diagram, it ends up in an operator's weekly clean-up.

## What you get without doing anything

- **Delay** suspends a path for a duration. The timer is stored with the run and survives a restart.
- Several connections that leave one step run side by side, so a Delay can run next to a wait.
- **Finish** ends the run with everything that still runs or waits in it, and withdraws its open tasks.
- **Send HTTP Request** gives up after 60 seconds when you set no Timeout, and reports it as the **Timeout** outcome.

Not done for you: no wait in Elsa 4 ends on its event or on a deadline, whichever comes first. A wait without a deadline path waits for ever. A Delay counts calendar time: a business calendar with working days and holidays is not built in.

## Practice

**Give every wait a deadline path next to it. The deadline path is a business path: it reminds, escalates, or ends with its own result.**

For example, in an insurance company:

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

| When the deadline passes | Use | The wait |
|---|---|---|
| Someone must be reminded, and the work goes on | Reminder on the deadline path | Stays open |
| Someone else must be told or take over | Escalation on the deadline path | Stays open |
| The case ends with a business result, such as a cancelled offer | "Too late" procedure, ended with **Finish** | Ends with the run |
| A call to another system takes too long | **Timeout** on the call and its **Timeout** outcome | Not a wait: the call ends |

## Why

- **A deadline is a business rule.** It has a duration, an owner and an answer to "what then". Left out of the diagram, it is decided by an operator case by case.
- **A loop that counts is work in every run.** A Delay is stored and does nothing until its time.
- **The two paths race.** The other path is not stopped for you. Without a check on each side, a late payment can activate a cancelled offer, or be lost.
- **Escalation, "too late" and failure are three different things.** Escalation: the work goes on, and someone else is informed or takes over. "Too late": the process ends with a business result. Failure: a step could not do its work. Only the last is a [fault](../glossary.md#fault). See [Tell failure from rejection](fail-and-reject.md).
- **A Delay is "not before", not "exactly at".** It can complete later than its duration when the host is stopped or busy.

## Rules

1. **Every wait has a deadline path with a duration, an owner and a "what then".** Remind, escalate or end.
2. **The deadline is a durable Delay on its own path, never a loop that counts.**
3. **The diagram says who wins the race.** Each path records in its own variable that it has continued, and checks the other's variable before it acts. For the moment in which both continue together, the system that owns the offer decides: "Cancel offer" answers "Already paid" and "Activate policy" answers "Offer cancelled", as [outcomes](../glossary.md#outcome). See [Protect an entity from concurrent change](protect-an-entity.md).
4. **A deadline path never ends in a fault.** "Too late" is a business result. See [Tell failure from rejection](fail-and-reject.md).
5. **Do not build rules that depend on the minute.** A deadline is "not before".
6. **A period the business may change is a named setting.** A period in working days, such as "two working days", is a named setting with the duration the business agreed for it. See [Use configuration, constants and feature flags](configuration.md).
7. **Do not hold a reservation while a deadline runs.** See [Protect an entity from concurrent change](protect-an-entity.md).

## In the workflow

**A deadline on a wait** (an event, a call-back, a person):

1. Let two connections leave the step before the wait. One goes to the wait, the other to a **Delay**.
2. Enter the Delay's duration as a time span, for example `30.00:00:00` for 30 days. When the period is a named setting, read it in the duration. When the period differs per product, take the duration from a value of the case, for example the result of a decision. See [Vary behaviour per product or party](vary-per-product.md).
3. Give each path its own variable and set it in the path's first step: "payment received" on the wait path, "deadline passed" on the deadline path. See [Do work in parallel](parallel-work.md) for why each path writes its own variable.
4. After the Delay, check "payment received". If it is set, end the path. If not, continue with the "too late" procedure.
5. After the wait, check "deadline passed". Decide with the business what a late answer means: refund, reopen, or accept anyway. Draw that branch.
6. Connect the outcomes "Already paid" and "Offer cancelled" of the steps that change the offer. They are the answer for the case in which both paths passed their check.
7. End the "too late" procedure with **Finish** when the run has nothing left to do. Finish ends the workflow and whatever still waits in it, so the open wait does not keep the run alive. An open task of the run is withdrawn.
8. End the normal path with **Finish** as well when the process is done long before the Delay, so that the run does not stay open until the Delay completes.
9. Write the duration in the description of the Delay, with the business rule it comes from.

**Remind first, then give up:** put the steps on one deadline path. Delay 14 days, check, send reminder, Delay 16 days, check, cancel. Do not start a second run to do the reminding.

**Escalate:** put the escalation on the deadline path and leave the wait open. After the Delay, check whether the work is done. If not, inform the person who is responsible for the team, with the case and the reason. The path does not set "deadline passed" and does not end the run: the task or the wait is still valid. For a task, the manager reassigns it in the inbox and the run continues with the answer of the new assignee. See [Hand a case to a person and continue](people-in-the-process.md). Give the escalation its own period, shorter than the period after which the process ends.

**A deadline on a call to another system:** set **Timeout** on **Send HTTP Request** and connect the **Timeout** outcome. Without a value the call is given 60 seconds. Decide what Timeout means for the business step: try a second source, continue without the optional data, or stop. See [Call another system](call-a-system.md).

The match deadline on **Event** is not a deadline in this sense. It limits until when an event may still resume the wait. It does not wake, time out or cancel the wait. Use a Delay path to act.

## Building blocks

| Building block | Kind | You need it when |
|---|---|---|
| Operations that refuse a change that comes too late, with an outcome such as "Already paid" or "Offer cancelled" | Connector activity | An offer is cancelled and activated in the same minute, or a late payment is lost or activates the policy |
| An "escalate" activity that informs the responsible person of a team, with the case, the step and the reason | Activity | An escalation is a mail composed in a script, or a manager finds an overdue task by scrolling through the group queue |
| Connector activities that set their own timeout from the connection and report "no answer in time" in one agreed way | Connector activity | Seconds are tuned per call in many workflows. See [Call another system](call-a-system.md) |
| A "get state" operation for every operation that starts work elsewhere | Connector activity | A deadline path cannot find out whether the other system did the work after all |
| An undo for every operation the "too late" path must take back | Undo activity | The "too late" path ends in a step called "notify operations". See [Undo partial work](undo-partial-work.md) |
| The agreed periods as named settings, including periods in working days | Setting | The same period appears as a literal in many workflows and is changed in some of them |

When you ask for a named period, give its name, its value, who in the business owns it, and whether it is counted in calendar days or in working days.

## Elsa 4 capabilities used

- **[Delay](../reference/activities/scheduling/delay.md)**: suspends the path for a duration and completes with Done. The timer is stored with the run and survives a restart.
- **[Flowchart paths](../reference/activities/flowchart/flowchart.md)**: several connections that leave one step run side by side; workflow variables are shared between them.
- **[Finish](../reference/activities/primitives/finish.md)**: ends the workflow at that point, with whatever still runs or waits in it.
- **[Send HTTP Request](../reference/activities/http/send-http-request.md)**: the Timeout input and the Timeout outcome.
- **[Event](../reference/activities/primitives/event.md)**, **HTTP Endpoint** and **Create User Task**, as the waits that a deadline guards. See [Wait for something outside the workflow](wait-for-an-event.md).
- **User task inbox**: a manager reassigns an open task to another person or group.
- **Named settings**: read through a host function when the step runs.

## Checks

- [ ] Every wait for an event, a call-back or a person has a deadline path with a Delay.
- [ ] Every deadline path reminds, escalates or ends in a business result.
- [ ] No deadline path ends in a fault.
- [ ] No deadline path ends in a step whose only job is to notify operations.
- [ ] The path after the wait checks whether the deadline has passed.
- [ ] The path after the Delay checks whether the answer arrived.
- [ ] Each of the two paths writes its own variable.
- [ ] The steps that change the entity on either path have a connected outcome for "the other side was first".
- [ ] No escalation path ends the wait or the task.
- [ ] Every Send HTTP Request has a Timeout.
- [ ] Every Send HTTP Request has a connected Timeout outcome.
- [ ] No loop counts time.
- [ ] No separate scheduled workflow searches for stuck runs and ends them.
- [ ] The description of every Delay names its duration and the business rule it comes from.
- [ ] No Delay duration that the business may change is typed as a literal.
- [ ] No run of the workflow has waited longer than its longest deadline.
