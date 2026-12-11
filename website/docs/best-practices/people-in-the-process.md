# Hand a case to a person and continue

## Problem

Not every case can be decided by rules. An application is outside the acceptance limits and an underwriter has to look at it. A payment above a limit needs a second approval.

The quick way ends the process at this point. A ticket is created somewhere else, the person decides there, and the original request is sent in again as a new request with a reference to the decision. The process is now cut in two. The second half has to find out what the first half did, and nobody can see in one place where the application stands.

## What you get without doing anything

- **Create User Task** puts a task in an inbox and lets the run wait for the answer, for minutes or for weeks. The run is stored while it waits.
- The actions of a task are its outcomes. The run continues along the chosen action, with everything it already knew.
- The inbox has "My tasks" and a "Group queue". A member of a group claims a task and can release it. A manager can reassign it.
- Every task keeps a history: who claimed, reassigned and completed it, the chosen action, and the time.
- A task can show a published form. The task keeps the form version it was created with.
- When the run ends or is cancelled, its open tasks are withdrawn.

What is *not* done for you: nothing acts when a task stays open too long. Without a deadline path, the run waits for as long as the task is open.

## Practice

**A person's decision is a step in the process. The step is a user task, its possible answers are outcomes, and the same run continues with the answer.**

For example, in an insurance company:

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

| Situation | Use |
|---|---|
| A person must decide on a case | **Create User Task**, assigned to a group, with the business answers as actions |
| A second person must approve | A second **Create User Task**, and the four-eyes rule |
| A case that no rule covers | The uncovered-case path of the decision, leading to a task for a person |
| The person needs a document | A reference in the task, not the document itself |

## Why

- **One run keeps the whole case.** When the run waits at the task, nothing has to be stored, looked up or submitted again. Everyone can see where the case stands.
- **Actions as outcomes make the answer a path.** There is no approval record to verify afterwards.
- **A person cannot decide without facts.** A task called "Approval" makes the person search for the case.
- **Four eyes is a rule, not a script.** A check that is written in each workflow can be switched off or forgotten.
- **A case nobody modelled is not the most common case.** Sent down the nearest path, it is handled wrongly. Sent to a fault, it looks like a technical failure.

## Rules

1. **Whether a person is needed is a business decision.** It is made by a rule set or a decision in the diagram, not by a failure. See [Make a business decision](decide.md).
2. **The actions of a task are the answers the business acts on.** "Approve", "Reject", "Request information". Each is an [outcome](../glossary.md#outcome) with its own path.
3. **The task carries what the person needs to decide.** A title that names the case, the facts, and the reason why a person is asked.
4. **The answer returns to the same run.** The process does not end and wait to be submitted again.
5. **A second approval is a second task for someone else.** Four eyes means two tasks and a rule that the second person is not the first.
6. **Every user task that can stay open has a deadline path.** The path reminds, escalates or ends with a business result. See [Act when something takes too long](deadlines.md).
7. **A case that no rule covers goes to a person.** It does not fault, and it does not follow the nearest path. A technical failure stays a [fault](../glossary.md#fault). See [Tell failure from rejection](fail-and-reject.md).

## In the workflow

1. Add **Create User Task** where the person is needed. Give it a title that a person understands in an inbox: "Assess application 2026-00417", not "Task".
2. Assign it to one person or to one group. Prefer a group: its members see the task in their group queue and one of them claims it.
3. List the actions. They become the outcomes of the activity. Use the words of the business, keep them few, and connect every one.
4. Select a published form when the person must enter values, such as a reason or an adjusted amount.
5. Give the task its facts through the prefill: the fields the person reads and the fields with a starting value. For a large document or file, pass a reference and let the form or the person open it. See [Handle large or sensitive values](payloads.md).
6. Use the results of the task in the steps after it: the chosen action, the entered data and the id of the task.
7. For four eyes, add a second Create User Task after the first approval, for a different group or person. Do not write the check that the two persons differ as a script; use the four-eyes rule from the toolbox.
8. Record the decision in the business record when it must be explained later. See [Leave a business audit trail](audit-trail.md).
9. Give the task a deadline path: a second connection from the step before the task to a **Delay** with the agreed period. Escalate before you end the case. See [Act when something takes too long](deadlines.md).
10. Send the case that nobody modelled to a person. Connect **NoMatch** of **Evaluate Decision** and the **Default** case of a **Switch** to a Create User Task that says what was not covered and carries the facts.

Do not hold a reservation on an entity while a task is open. See [Protect an entity from concurrent change](protect-an-entity.md).

## Building blocks

| Building block | Kind | You need it when |
|---|---|---|
| User tasks in the host, with the inbox and the form editor | Host setting | A workflow creates a ticket in another system through a call and then ends |
| Permissions to read, act on and manage tasks, held by the roles of the business | Permission | People cannot see the tasks they must decide, or can act on tasks of another team |
| Groups that match the teams of the business | Host setting | A task is assigned to a named person because there is no group for the team |
| The four-eyes rule: a task access rule that refuses the person who decided the related task, or a check activity with the outcome "Same person" | Permission | A script compares two user ids, or a four-eyes check can be switched off |
| Forms, or a form provider for an existing form system | Host setting | A person types a reason or an amount in a free text field without checks |
| Activities that fetch what a task refers to | Activity | The whole case, with all documents, is copied into the task |
| A task screen in the business application, through the task API | Agreement | Staff do not work in Studio and decide in another application |

When you ask for the four-eyes rule, say which tasks are related, which persons must differ, and what happens when only one person is available.

## Elsa 4 capabilities used

- **[Create User Task](../reference/activities/primitives/create-user-task.md)**: a title, a description, one assignee or one group, a fixed list of actions that become outcomes, an optional published form version, a prefill, and the results TaskId, Action and Data. A task holds up to 20 actions, and the prefill and the response hold up to 64 KiB each. One run can have up to 64 open tasks.
- **User task inbox**: "My tasks" and "Group queue"; claim and release of group work; reassignment by a manager; a history per task with the person, the operation and the time.
- **Task forms**: drafts and published versions that do not change; text, number, yes/no, date and choice fields with required, read-only and range rules; actions for which the form may stay empty.
- **[Delay](../reference/activities/scheduling/delay.md)**: the deadline next to the task.
- **[Evaluate Decision](../reference/activities/runtime/evaluate-decision.md)** and **Switch**: the decisions before the task, with a path for the case no rule covers.

## Checks

- [ ] Every point where a person decides is a Create User Task in the process that needs the decision.
- [ ] Every action of every task is connected to a path.
- [ ] Every task title names the case.
- [ ] No process ends where it waits for a person and continues as a new request.
- [ ] No workflow starts by asking whether the request is a re-submit of an earlier one.
- [ ] Every four-eyes approval is two tasks.
- [ ] No script checks that the two persons of a four-eyes approval differ.
- [ ] No task carries a document or a file by value.
- [ ] No task carries a secret.
- [ ] The decision whether a person is needed is a decision in the diagram or a decision table.
- [ ] Every user task has a deadline path with a Delay.
- [ ] Every Switch and every Evaluate Decision has a connected path for the case that no rule covers (**Default** or **NoMatch**).
- [ ] Every path for the case that no rule covers leads to a task for a person or to a business result.
