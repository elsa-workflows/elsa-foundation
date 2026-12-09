---
id: people-in-the-process
title: Hand a case to a person and continue
principles: [diagram-is-the-procedure, routing-and-criteria-together, pass-data-narrowly]
capabilities: [create-user-task, user-task-inbox, user-task-forms, outcomes, decisions]
evidence: field
---

# Hand a case to a person and continue

## Problem

Not every case can be decided by rules. An application is outside the acceptance limits and an underwriter has to look at it. A payment above a limit needs a second approval.

When the process cannot wait for that person, it ends at this point. A ticket is created somewhere else, the person decides there, and the original request is sent in again as a new request with a reference to the decision. The process is now cut in two, the second half has to find out what the first half did, and nobody can see in one place where the application stands.

## Practice

**A person's decision is a step in the process. The step is a user task, its possible answers are outcomes, and the same run continues with the answer.**

```mermaid
flowchart LR
    A[Assess application] -->|Accepted| B[Issue policy]
    A -->|Rejected| C[Inform applicant]
    A -->|To be assessed| T[Task: assess application]
    T -->|Approve| B
    T -->|Reject| C
    T -->|Request information| D[Ask applicant for information]
    D --> T
```

The run waits at the task for as long as it takes: minutes or weeks. When the underwriter chooses an action, the run goes on along that path, with everything it already knew.

Five rules follow:

1. **Whether a person is needed is a business decision.** It is made by a rule set or a decision in the diagram, not by a failure. See [Make a business decision](decide.md).
2. **The actions of a task are the answers the business acts on.** "Approve", "Reject", "Request information". Each is an outcome with its own path.
3. **The task carries what the person needs to decide.** A title that names the case, the facts, and the reason why a person is asked.
4. **The answer returns to the same run.** The process does not end and wait to be submitted again.
5. **A second approval is a second task for someone else.** Four eyes means two tasks and a rule that the second person is not the first.

## In the workflow

1. Add **Create User Task** where the person is needed. Give it a title that a person understands in an inbox: "Assess application 2026-00417", not "Task".
2. Assign it to one person or to one group. Prefer a group: its members see the task in their group queue and one of them claims it.
3. List the actions. They become the outcomes of the activity. Use the words of the business, keep them few, and connect every one.
4. Select a published form when the person must enter values, such as a reason or an adjusted amount. A task keeps the form version it was created with.
5. Give the task its facts through the prefill: the fields the person reads and the fields with a starting value. For a large document or file, pass a reference and let the form or the person open it. See [Handle large or sensitive values](payloads.md).
6. Use the results of the task in the steps after it: the chosen action, the entered data and the id of the task.
7. For four eyes, add a second Create User Task after the first approval, for a different group or person. Do not write the check that the two persons differ as a script; use the rule or the check that the .NET engineer provides.
8. Record the decision in the business record when it must be explained later. See [Leave a business audit trail](audit-trail.md).
9. When the task must not stay open for ever, give the wait a deadline. When the task is overdue, escalate before you end it. See [Act when something takes too long](deadlines.md).
10. Send the case that nobody modelled to a person. Connect **NoMatch** of Evaluate Decision and the **Default** case of a Switch to a Create User Task that says what was not covered and carries the facts. Do not let such a case fault, and do not send it down the nearest path. A technical failure stays a fault. See [Tell failure from rejection](fail-and-reject.md).

Do not hold a reservation on an entity while a task is open. See [Protect an entity from concurrent change](protect-an-entity.md).

## Provided by the .NET engineer

| What | Why |
|---|---|
| The user task features in the host, with the inbox and the form editor, and the permissions to read, act on and manage tasks | So people can find and complete their work |
| Groups that match the teams of the business | So a task is assigned to "Underwriting" and not to a named person |
| The four-eyes rule: a task access rule that refuses the person who decided the related task, or a check activity with the outcome "Same person" | So the rule holds for every process and is not a script |
| Forms, or a form provider for an existing form system | So the person enters values that are validated |
| Activities that fetch what a task refers to | So tasks stay small and the data stays in its own system |
| A task screen in the business application, when people do not work in Studio | So staff decide where they already work; the same tasks are available through the API |

Signs that something is missing:

- A workflow creates a ticket in another system through a call and then ends.
- A workflow starts with "is this a re-submit?" and looks up an earlier decision.
- A script compares two user ids.

## Elsa 4 capabilities used

- **Create User Task**: a title, a description, one assignee or one group, a fixed list of actions that become outcomes, an optional published form version, a prefill, and the results TaskId, Action and Data.
- **User task inbox**: "My tasks" and "Group queue"; claim and release of group work; reassignment by a manager; a history per task with the person, the operation and the time.
- **Task forms**: drafts and published versions that do not change; text, number, yes/no, date and choice fields with required, read-only and range rules; actions for which the form may stay empty.
- **Outcomes** and **decisions**, for the paths before and after the task.

A task holds up to 20 actions. One run can have up to 64 open tasks, and the prefill and the response of a task hold up to 64 KiB each. A task is not a place for secrets. When the run ends or is cancelled, its open tasks are withdrawn.

## Signs it is going wrong

- A process that ends with "ticket created" and a second process that starts with "ticket approved".
- The original request is stored so that it can be sent in again after approval.
- A case that needs a person is reported to the caller as a server error.
- A case that no rule covers is treated as the most common case, because that was the default branch.
- A task with the title "Approval" and no facts, so the person has to search for the case.
- A four-eyes rule that can be switched off in a script.
- The whole case, with all documents, copied into the task.

## Checks

- [ ] Every point where a person decides is a Create User Task in the process that needs the decision.
- [ ] Every action of every task is connected to a path.
- [ ] Every task title names the case.
- [ ] No process ends where it waits for a person and continues as a new request.
- [ ] Every four-eyes approval is two tasks, and the rule that the persons differ is not a script.
- [ ] No task carries a document or a file by value.
- [ ] The decision whether a person is needed is a decision in the diagram or a decision table.
- [ ] Every decision and every Switch has a connected path for the case that no rule covers, and that path leads to a task for a person or to a business result.
