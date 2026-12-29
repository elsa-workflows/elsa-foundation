# Hand a case to a person and continue

## Problem

Rules cannot decide every case. An application is outside the acceptance limits, and an underwriter must look at it. A payment above a limit needs a second approval.

The quick way ends the workflow at this point. Someone creates a ticket in another place, and the person decides there. Then someone sends the original application again as a new application, with a reference to the decision. The process is now cut in two. The second half must know what the first half did. And nobody can see in one place where the application stands.

## What Elsa 4 does for you

- **Create User Task** puts a task in an inbox. The run waits for the answer, for minutes or for weeks. The host stores the run while it waits.
- The actions of a task are its outcomes. The run continues along the chosen action, with all data that it already had.
- The inbox has "My tasks" and a "Group queue". A member of a group claims a task and can release it.
- Every task keeps a history: who claimed and completed it, the chosen action, and the time.
- A task can show a published form. The task keeps the form version that it had at creation.
- When the run ends or someone cancels it, the host withdraws its open tasks.

What Elsa 4 does *not* do for you: nothing acts when a task stays open too long. Without a deadline path, the run waits as long as the task is open.

## Practice

**The decision of a person is a step in the process. The step is a user task. Its possible answers are outcomes. The same run continues with the answer.**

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
| A case that no rule covers | The path of the decision for a case that no rule covers, to a task for a person |
| The person needs a document | A reference in the task, not the document itself |

## Why

- **One run keeps the whole case.** While the run waits at the task, nobody must store, find or send data again. Everyone can see where the case stands.
- **Actions as outcomes make the answer a path.** No separate approval record exists that someone must check later.
- **A person cannot decide without facts.** A task with the name "Approval" makes the person search for the case.
- **Four eyes is a rule, not a script.** If each workflow contains the check, someone can switch it off or forget it.
- **A case that nobody modelled is not the most common case.** On the nearest path, it gets the wrong treatment. In a fault, it looks like a technical failure.

## Rules

1. **The need for a person is a business decision.** A rule set or a decision in the diagram makes it, not a failure. See [Make a business decision](decide.md).
2. **The actions of a task are the answers that the business acts on.** "Approve", "Reject", "Request information". Each is an [outcome](../glossary.md#outcome) with its own path.
3. **The task carries what the person needs to decide.** A title that names the case, the facts, and the reason for the question to a person.
4. **The answer returns to the same run.** The workflow does not end and wait for a new submission.
5. **A second approval is a second task for another person.** Four eyes means two tasks, and a rule that the second person is not the first.
6. **Every user task that can stay open has a deadline path.** The path reminds, escalates or ends with a business result. See [Act when something takes too long](deadlines.md).
7. **A case that no rule covers goes to a person.** It does not fault, and it does not go along the nearest path. A technical failure stays a [fault](../glossary.md#fault). See [Tell failure from rejection](fail-and-reject.md).

## In the workflow

1. Add **Create User Task** where you need the person. Give it a title that a person understands in an inbox: "Assess application 2026-00417", not "Task".
2. Assign it to one person or to one group. Prefer a group. Its members see the task in their group queue, and one of them claims it.
3. List the actions. They become the outcomes of the activity. Use the words of the business. Keep the actions few. Connect each action.
4. If the person must enter values, select a published form. Examples are a reason or an adjusted amount.
5. Give the task its facts through the prefill. The prefill holds the fields that the person reads and the fields with a first value.
   For a large document or file, give a reference. The form or the person opens it. See [Keep large and sensitive values safe](payloads.md).
6. Use the results of the task in the next steps. The results are the chosen action, the entered data and the id of the task.
7. For four eyes, add a second Create User Task after the first approval, for a different group or person.
   Do not write the check that the two persons differ as a script. Use the four-eyes rule from the toolbox.
8. If someone must explain the decision later, record it in the business record. See [Leave a business audit trail](audit-trail.md).
9. Give the task a deadline path. Make a second connection from the step before the task to a **Delay** with the agreed period.
   Escalate before you end the case. See [Act when something takes too long](deadlines.md).
10. Send the case that nobody modelled to a person. Connect **NoMatch** of **Evaluate Decision** to a Create User Task.
    Connect the **Default** case of a **Switch** to it too. The task says what no rule covered and carries the facts.

Do not hold a reservation on an entity while a task is open. See [Protect an entity from concurrent change](protect-an-entity.md).

## Building blocks

| Building block | Kind | You need it when |
|---|---|---|
| User tasks in the host, with the inbox and the form editor | Host setting | A workflow creates a ticket in another system through a call and then ends |
| Permissions to read, act on and manage tasks, held by the roles of the business | Permission | People cannot see the tasks that they must decide. Or they can act on tasks of another team |
| Groups that match the teams of the business | Host setting | A task goes to a named person because the team has no group |
| The four-eyes rule: a task access rule that refuses the person who decided the related task, or a check activity with the outcome "Same person" | Permission | A script compares two user ids. Or someone can switch a four-eyes check off |
| Forms, or a form provider for an existing form system | Host setting | A person types a reason or an amount in a free text field without checks |
| Activities that get what a task refers to | Activity | The workflow copies the whole case, with all documents, into the task |
| A task screen in the business application, through the task API | Agreement | Staff do not work in Studio and decide in another application |

When you ask for the four-eyes rule, say which tasks belong together and which persons must differ. Also say what happens when only one person is available.

## Elsa 4 capabilities used

- **[Create User Task](../reference/activities/user-tasks/create-user-task.md)**: a task has a title, a description, one assignee or one group, a prefill and an optional published form version. Up to 20 fixed actions become its outcomes, with the results TaskId, Action and Data. One run can have up to 64 open tasks, each with a prefill and a response of up to 64 KiB.
- **Computed task fields**: any input of Create User Task that comes from the data of the run, such as a title, a prefill or an assignee. *Not yet run by the default host.*
- **User task inbox**: "My tasks" and a "Group queue", where members claim and release group work. Each task keeps a history of the person, the operation and the time.
- **Reassign a task**: a person with the permission to manage user tasks gives an open task to another person or group.
- **Task forms**: a form has drafts and published versions that do not change. Its fields are text, number, yes/no, date and choice, with required, read-only and range rules. An action can allow an empty form.
- **[Delay](../reference/activities/scheduling/delay.md)**: the deadline next to the task.
- **[Evaluate Decision](../reference/activities/decisions/evaluate-decision.md)** and **[Switch](../reference/activities/control-flow/switch.md)**: the decisions before the task, with a path for the case that no rule covers.
- **Evaluate Decision on every start**: the step runs in a run that an HTTP Endpoint, an Event, a schedule, a standalone trigger or **Dispatch Workflow** starts. *Not yet run by the default host.*

## Checks

- [ ] Every point where a person decides is a Create User Task in the workflow that needs the decision.
- [ ] Every action of every task is connected to a path.
- [ ] Every task title names the case.
- [ ] No workflow ends where it waits for a person and continues as a new request.
- [ ] No workflow starts with a question if the request is a new submission of an earlier one.
- [ ] Every four-eyes approval is two tasks.
- [ ] No script checks that the two persons of a four-eyes approval differ.
- [ ] No task carries a document or a file by value.
- [ ] No task carries a secret.
- [ ] The decision if a person is necessary is a decision in the diagram or a decision table.
- [ ] Every user task has a deadline path with a Delay.
- [ ] Every Switch and every Evaluate Decision has a connected path for the case that no rule covers (**Default** or **NoMatch**).
- [ ] Every path for the case that no rule covers goes to a task for a person or to a business result.
