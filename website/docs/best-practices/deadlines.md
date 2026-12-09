---
id: deadlines
title: Act when something takes too long
principles: [diagram-is-the-procedure, failure-and-rejection-differ]
capabilities: [delay, flowchart-paths, finish, send-http-request-timeout, event, http-endpoint-wait]
evidence: none
---

# Act when something takes too long

## Problem

A process waits for the first premium payment. Most policyholders pay within a week. Some never pay. Without a rule for them, their runs stay open for ever, the offer stays reserved, and nobody is told.

"How long do we wait, and what do we do then?" is a business question. The answer differs per step: remind after 14 days, cancel after 30; escalate an assessment after two working days; give up on a calculation after 20 seconds. When the answer is missing from the diagram, it ends up in an operator's weekly clean-up.

## Practice

**Give every wait a deadline path next to it. The deadline path is a business path with its own end.**

```mermaid
flowchart LR
    A[Send payment request] --> B[Wait: first premium paid]
    A --> D[Wait 30 days]
    B --> C{Already cancelled?}
    C -->|No| E[Activate policy]
    C -->|Yes| F[Refund payment]
    D --> G{Paid in the meantime?}
    G -->|No| H[Cancel offer and inform applicant]
    G -->|Yes| I[Nothing to do]
```

Two paths leave "Send payment request" and run side by side. One waits for the payment, the other for 30 days. Whichever continues first sets a variable; the other checks it when it continues and takes the quiet branch.

Five rules follow:

1. **A deadline is a business rule.** It has a duration, an owner, and an answer to "what then": remind, escalate, or cancel.
2. **The deadline is a durable Delay on its own path, never a loop that counts.** The run is stored while the Delay runs and survives a restart.
3. **The path that continues second checks what the first one did.** The other path is not stopped for you. A payment can still arrive after the deadline has passed, and the diagram says what happens then.
4. **"Too late" ends with a business result.** The applicant is informed, the offer is cancelled, the caller gets a business answer. It is not a fault. See [Tell failure from rejection](fail-and-reject.md).
5. **A deadline is "not before", not "exactly at".** A Delay can complete later than its duration when the host is stopped or busy. Do not build rules that depend on the minute.

## In the workflow

**A deadline on a wait** (an event, a call-back, a person):

1. Let two connections leave the step before the wait. One goes to the wait, the other to a **Delay**.
2. Enter the Delay's duration as a fixed time span, for example `30.00:00:00` for 30 days. When the period differs per product, branch first and give each branch its own Delay.
3. Give each path its own variable and set it in the path's first step: "payment received" on the wait path, "deadline passed" on the deadline path. See [Do work in parallel](parallel-work.md) for why each path writes its own variable.
4. After the Delay, check "payment received". If it is set, end the path. If not, continue with the "too late" procedure.
5. After the wait, check "deadline passed". Decide with the business what a late answer means: refund, reopen, or accept anyway. Draw that branch.
6. End the "too late" procedure with **Finish** when the run has nothing left to do. Finish ends the workflow and whatever still waits in it, so the open wait does not keep the run alive.
7. End the normal path with **Finish** as well when the process is done long before the Delay, so that the run does not stay open until the Delay completes.

**Remind first, then give up:** put the steps on one deadline path. Delay 14 days, check, send reminder, Delay 16 days, check, cancel. Do not start a second run to do the reminding.

**A deadline on a call to another system:** set **Timeout** on **Send HTTP Request** and connect the **Timeout** outcome. Without a value the call is given 60 seconds. Decide what Timeout means for the business step: try a second source, continue without the optional data, or stop. See [Call another system](call-a-system.md).

**A deadline on a task for a person** is drawn the same way, with the task in place of the wait. See [People in the process](people-in-the-process.md).

Do not hold a reservation while a deadline runs. See [Protect an entity](protect-an-entity.md).

## Provided by the .NET engineer

Nothing is needed for the pattern itself. These make it easier to apply well:

| What | Why |
|---|---|
| Connector activities that set their own timeout from the connection and report "no answer in time" in one agreed way | So the process engineer does not tune seconds per call. See [Call another system](call-a-system.md) |
| A "get state" operation for every operation that starts work elsewhere | So the deadline path can ask once before it declares the answer missing |
| An undo for every operation the "too late" path must take back | So "cancel the offer" is a step and not a note for operations. See [Undo partial work](undo-partial-work.md) |
| The agreed periods as named settings, when the business changes them without a new version of the process | So "30 days" is not typed in twelve diagrams. See [Configuration](configuration.md) |

Signs that something is missing:

- The "too late" path ends in a step called "notify operations".
- The same period appears as a literal in many workflows and is changed in some of them.
- A deadline path cannot find out whether the other system did the work after all.

## Elsa 4 capabilities used

- **Delay**: suspends the run for a duration and completes with Done. The timer is stored with the run and survives a restart.
- **Flowchart paths**: several connections that leave one step run side by side; workflow variables are shared between them.
- **Finish**: ends the workflow at that point, with whatever still runs or waits in it.
- **Send HTTP Request**: the Timeout input and the Timeout outcome.
- **Event** and **HTTP Endpoint**, as the waits that a deadline guards. See [Wait for something outside the workflow](wait-for-an-event.md).

The Match deadline input on Event is not a deadline in this sense. It limits until when an event may still resume the wait and does not wake the run; a host accepts or refuses it at publication. Use a Delay path to act.

## Signs it is going wrong

- Runs that have been waiting for longer than any business rule allows.
- A loop that adds one to a counter, waits a minute and asks again.
- A separate scheduled workflow that searches for runs that are "stuck" and ends them.
- A timeout that is reported as a server error to the customer.
- A payment that arrives after the cancellation and is silently lost, or silently activates the policy.
- A deadline whose duration nobody in the business recognises.

## Checks

- [ ] Every wait for an event, a call-back or a person has a deadline path with a Delay.
- [ ] Every deadline path ends in a business result, not in a fault and not in "notify operations".
- [ ] The path after the wait checks whether the deadline has passed, and the path after the Delay checks whether the answer arrived.
- [ ] Each of the two paths writes its own variable.
- [ ] Every Send HTTP Request has a Timeout and a connected Timeout outcome.
- [ ] No loop counts time.
- [ ] The duration of every deadline is named in the description of the step, with the business rule it comes from.
