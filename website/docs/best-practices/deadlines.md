# Act when something takes too long

## Problem

A process waits for the first premium payment. Most policyholders pay within a week. Some never pay. Without a rule for them, their runs stay open for ever. The offer stays reserved, and nobody gets a message.

"How long do we wait, and what do we do then?" is a business question. The answer is different for each step. For example, remind after 14 days and cancel after 30. Escalate an assessment after two working days. Stop a calculation after 20 seconds. When the diagram does not give the answer, an operator must find and close these runs each week.

## What Elsa 4 does for you

- **Delay** suspends a path for a duration. The host stores the timer with the run, and the timer survives a restart.
- Several connections that leave one step run side by side, so a Delay can run next to a wait.
- **Finish** ends the run with all that still runs or waits in it. It also withdraws the open tasks of the run.
- If you set no Timeout, **Send HTTP Request** stops after 60 seconds. It then gives the **Timeout** outcome.

Elsa 4 does not do this for you: Studio offers no way to let a wait end on its event or on a deadline, whichever comes first, and cancel the other. A wait without a deadline path waits for ever. A Delay counts calendar time. Elsa 4 has no business calendar with working days and holidays.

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
| A person must get a reminder, and the work continues | Reminder on the deadline path | Stays open |
| Another person must know, or must do the work | Escalation on the deadline path | Stays open |
| The case ends with a business result, such as a cancelled offer | "Too late" procedure, ended with **Finish** | Ends with the run |
| A call to another system takes too long | **Timeout** on the call and its **Timeout** outcome | Not a wait: the call ends |

## Why

- **A deadline is a business rule.** It has a duration, an owner and an answer to "what then". If the diagram does not show it, an operator decides it case by case.
- **A loop that counts is work in every run.** The host stores a Delay, and the Delay does nothing until its time.
- **The two paths race.** Studio offers no way to let the first path stop the other. Without a check on each side, a late payment can activate a cancelled offer. Or the late payment can get lost.
- **Escalation, "too late" and failure are three different things.** Escalation: the work continues, and another person gets the information or does the work. "Too late": the process ends with a business result. Failure: a step could not do its work. Only the last is a [fault](../glossary.md#fault). See [Tell failure from rejection](fail-and-reject.md).
- **A Delay is "not before", not "exactly at".** It can complete later than its duration when the host stops or is busy.

## Rules

1. **Every wait has a deadline path with a duration, an owner and a "what then".** Remind, escalate or end.
2. **The deadline is a durable Delay on its own path, never a loop that counts.**
3. **The diagram says who wins the race.** Each path records in its own variable that it has continued, and checks the other's variable before it acts. Both paths can continue at the same moment. Then the system that owns the offer decides. For example, "Cancel offer" answers "Already paid" and "Activate policy" answers "Offer cancelled", as [outcomes](../glossary.md#outcome). See [Protect an entity from concurrent change](protect-an-entity.md).
4. **A deadline path never ends in a fault.** "Too late" is a business result. See [Tell failure from rejection](fail-and-reject.md).
5. **Do not build rules that depend on the minute.** A deadline is "not before".
6. **A period the business may change is a named setting.** A period in working days, such as "two working days", is a named setting with the duration the business agreed for it. See [Use configuration, constants and feature flags](configuration.md).
7. **Do not hold a reservation while a deadline runs.** See [Protect an entity from concurrent change](protect-an-entity.md).

## In the workflow

**A deadline on a wait** (an event, a call-back, a person):

1. Let two connections leave the step before the wait. One goes to the wait, the other to a **Delay**.
2. Enter the duration of the Delay as a time span, for example `30.00:00:00` for 30 days. If the period is a named setting, read the setting in the duration. If the period is different for each product, get the duration from a value of the case. For example, use the result of a decision. See [Vary behaviour per product or party](vary-per-product.md).
3. Give each path its own variable. Set the variable in the first step of the path. Use "payment received" on the wait path and "deadline passed" on the deadline path. See [Do work in parallel](parallel-work.md) for why each path writes its own variable.
4. After the Delay, check "payment received". If the variable has a value, end the path. If not, continue with the "too late" procedure.
5. After the wait, check "deadline passed". Decide with the business what a late answer means: refund, reopen, or accept it all the same. Draw that path.
6. Connect the outcomes "Already paid" and "Offer cancelled" of the steps that change the offer. They are the answer for the case in which both paths passed their check.
7. When the run has nothing more to do, end the "too late" procedure with **Finish**. Finish ends the workflow and all that still waits in it. Thus the open wait does not keep the run alive. Finish also withdraws an open task of the run.
8. If the process completes long before the Delay, also end the normal path with **Finish**. Then the run does not stay open until the Delay completes.
9. Write the duration in the description of the Delay, with the business rule it comes from.

**Remind first, then stop:** put the steps on one deadline path. The order is: Delay 14 days, check, send a reminder, Delay 16 days, check, cancel. Do not start a second run to send the reminder.

**Escalate:** put the escalation on the deadline path. Leave the wait open. After the Delay, check if the work is complete. If not, inform the person who is responsible for the team. Give the case and the reason. The path does not set "deadline passed". It does not end the run, because the task or the wait is still valid. For a task, the manager gives the task to another person in the inbox. The run then continues with the answer of the new assignee. See [Hand a case to a person and continue](people-in-the-process.md). Give the escalation its own period, shorter than the period after which the process ends.

**A deadline on a call to another system:** set **Timeout** on **Send HTTP Request**. Connect the **Timeout** outcome. If you set no value, the call gets 60 seconds. Decide what Timeout means for the business step: try a second source, continue without the optional data, or stop. See [Call another system](call-a-system.md).

The match deadline on **Event** is not a deadline in this sense. It sets the last moment at which an event can resume the wait. It does not wake, stop or cancel the wait. Use a Delay path to act.

## Building blocks

| Building block | Kind | You need it when |
|---|---|---|
| Operations that refuse a change that comes too late, with an outcome such as "Already paid" or "Offer cancelled" | Connector activity | One step cancels an offer and another activates it in the same minute. Or a late payment gets lost or activates the policy |
| An "escalate" activity that informs the responsible person of a team, with the case, the step and the reason | Activity | A script writes the escalation mail. Or a manager must search the group queue to find an overdue task |
| Connector activities that set their own timeout from the connection and report "no answer in time" in one agreed way | Connector activity | Many workflows set their own seconds for each call. See [Call another system](call-a-system.md) |
| A "get state" operation for every operation that starts work elsewhere | Connector activity | A deadline path cannot know if the other system did the work after all |
| An undo for every operation that the "too late" path must cancel | Undo activity | The "too late" path ends in a step called "notify operations". See [Undo partial work](undo-partial-work.md) |
| The agreed periods as named settings, also the periods in working days | Setting | The same period is a literal in many workflows, and some workflows change it |

When you ask for a named period, give its name and its value. Give the owner of the period in the business. Say if it counts calendar days or working days.

## Elsa 4 capabilities used

- **[Delay](../reference/activities/scheduling/delay.md)**: suspends the path for a duration and completes with Done. The host stores the timer with the run, so the timer survives a restart.
- **Delay with a computed duration**: the duration of a Delay comes from a named setting or from a value of the case. *Not yet run by the default host.*
- **[Flowchart paths](../reference/activities/flowchart/flowchart.md)**: several connections that leave one step run side by side. They share the workflow variables.
- **[Finish](../reference/activities/primitives/finish.md)**: ends the workflow at that point, with all that still runs or waits in it.
- **[Send HTTP Request](../reference/activities/http/send-http-request.md)**: the Timeout input and the Timeout outcome.
- **[Event](../reference/activities/primitives/event.md)**, **[HTTP Endpoint](../reference/activities/http/http-endpoint.md)** and **[Create User Task](../reference/activities/primitives/create-user-task.md)**: the waits that a deadline guards. See [Wait for something outside the workflow](wait-for-an-event.md).
- **Reassign a task**: a manager reassigns an open task to another person or group. *Not yet run by the default host.*
- **Named settings**: a step reads them through a host function when it runs.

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
