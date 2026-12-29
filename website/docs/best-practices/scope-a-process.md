# Scope a process before you draw it

## Problem

A manager asks a team to "automate claims". One person starts the diagram at the moment the claimant sends the claim form. Another starts at the first phone call. One ends at the payment, another at the letter to the claimant. Nobody can say who decides when the process changes.

Without a scope, a diagram grows in every direction. It takes in the work of other departments. It has no result that you can count. The team adds each exception at the place where it first happened.

## What Elsa 4 does for you

Elsa does not scope a process for you. What comes closest:

- a workflow has a name, a description, a folder and tags;
- a controlled tag has a fixed list of values that Studio keeps, so you can select an owner and filter on it;
- a workflow and a reusable activity end with named outcomes, so you can give a name to each end of a process.

## Practice

**Before you draw, write the scope: the start event, the business result, the other ends and the one owner.**

For example, in an insurance company:

```mermaid
flowchart LR
    S([Starts: claim received]) --> M[Main path:<br/>register, assess, pay]
    M --> R([Result: claim settled])
    M -.-> X1([Also ends: claim rejected])
    M -.-> X2([Also ends: claim withdrawn])
```

| Level of automation | Meaning | In the workflow |
|---|---|---|
| Automatic | Rules decide and systems act | An activity, or **Evaluate Decision** with a [decision table](../glossary.md#decision-table) |
| Assisted | The process prepares a proposal and a person confirms or corrects it | **Create User Task** with the proposal in the prefill and actions such as "Confirm" and "Change" |
| By a person | A person decides with the facts in front of them | **Create User Task** with the facts and the business answers as actions |

## Why

- **Without a start and a result, the diagram has no edges.** It grows into the work of other departments.
- **Without one owner, nobody decides.** A change that needs the agreement of three departments, none of which decides, does not happen.
- **A result that you can count makes the process measurable.** For example, you can show "Claims settled, and the time from received to settled". You cannot show "Claims handled".
- **A first version that covers every exception never ends.** If you draw the main path first, you get a process that works and can grow.
- **A process that is automatic on paper and that people repair by hand afterwards is not automatic.** If you make one group of cases automatic at a time, the share that passes without a person stays real.

## Rules

1. **A process starts at one business event and ends at a named business result**, for example "Claim received" to "Claim settled". The other ends are named too.
2. **One process has one business result and one owner.** When a part has another owner or another result, it is another process.
3. **Draw the main path first, then the exceptions.** The main path is what happens most often when nothing is wrong.
4. **Decide per step how much the host does**: automatic, assisted, or by a person. Raise the share of cases that pass without a person one step at a time.
5. **Work without a procedure is not a process.** A query, a calculation or a lookup is a service or an activity. See [principle 7](principles.md) and [Build a process from sub-processes](compose.md).

## In the workflow

1. Write the scope with the owner, before the first step. Answer these on half a page:

   | Question | Example |
   |---|---|
   | Which event starts it, and who or what causes it? | A claim is received from a policyholder or an intermediary |
   | What is the one business result? | The claim is settled: paid, or rejected with a reason |
   | In which other ways can it end? | The claimant withdraws it; it closes after no reply in 60 days |
   | Who owns it? | The head of claims. One name or one role |
   | What is outside? | Recovery of money from another insurer: its own process, its own owner |
   | How do you count success? | Claims settled, and the time from received to settled |

2. Give the workflow the name of the process, as a verb and an object: "Handle a claim". Put the owner, the start, the result, the other ends and what is outside in its description.
3. Make the start event the one way in. Use the trigger that matches it:
   - an **HTTP Endpoint** for a request;
   - an **Event** for something that happened in another place;
   - a timer or cron trigger for a date.

   If the same process has several ways in, declare inputs. Then use [standalone triggers](../glossary.md#standalone-trigger). See [Offer a process over HTTP](expose-http-api.md).
4. Draw the main path from the start to the result. Follow [Draw a diagram people can read](readable-diagram.md).
5. With the owner, list the exceptions in the description of the workflow. Order them by how often they happen. Add them one at a time, most frequent first. When the remaining exceptions are rare, stop. Send the remaining cases to a person with the facts. See [Hand a case to a person and continue](people-in-the-process.md).
6. Where the work passes to another owner, end your part there. Start the other process. If you need its result, wait for it. See [Start work in another domain and learn the result](hand-off-between-domains.md) and [Build a process from sub-processes](compose.md).
7. Put the workflow in the folder of its domain. Tag it with its owner. Select the owner from the controlled values of the owner tag in Studio.
8. Mark every step of the main path as automatic, assisted or by a person, in its description.
9. Raise the straight-through share step by step:
   - Start with a person on every decision that you are not sure of.
   - Measure how often the person confirms the proposal without a change. Record the reasons for each change. See [Measure the process](measure-the-process.md).
   - If the rule for a group of cases is clear and the owner agrees, make that group automatic. Put the rule in a decision table. See [Make a business decision](decide.md).
   - Keep the path to a person for everything the rules do not cover.
10. Test whether it is a process at all. A process has steps in an order, a decision, a wait or a result that can fail halfway. If it reads data and returns it, build a service. If it is one technical step that many processes use, ask for an activity.

## Building blocks

| Building block | Kind | You need it when |
|---|---|---|
| The triggers the start events need, with standalone triggers in the host | Trigger | The process starts with steps that get what the trigger should deliver |
| Services for queries and calculations that hold no procedure | Service | Many workflows return data and have no decision and no wait |
| Activities for the technical steps the main path uses | Activity | The first diagram cannot be the main path alone, because technical steps fill it |
| User task forms that show a proposal and take a correction | Activity | Every case goes to a person because there is no way to show a proposal |
| A controlled owner tag, such as an owning team, with the agreed owners as its values | Pick list | Nobody can list the workflows of one owner |
| Figures per step: how often a person changed the proposal, and why | Report | The owner cannot decide what to automate next |

See [Extending the toolbox](extending-the-toolbox.md).

## Elsa 4 capabilities used

- **Triggers**: HTTP Endpoint, Event, Timer and Cron. Each can be a step in the diagram or a standalone trigger. A standalone trigger fills the declared inputs of a workflow.
- **Outcomes with [Complete](../reference/activities/runtime/complete.md), and [Finish](../reference/activities/primitives/finish.md)**: the named ends of a reusable activity and of a workflow.
- **[Create User Task](../reference/activities/user-tasks/create-user-task.md)**: a task with a title and an assignee or a group. Its actions become outcomes. It shows a form with a prefill.
- **Computed task fields**: any input of Create User Task that comes from the data of the run, such as a title, a prefill or an assignee. *Not yet run by the default host.*
- **[Evaluate Decision](../reference/activities/decisions/evaluate-decision.md)**: a decision table as the automatic form of a decision.
- **Evaluate Decision on every start**: the step runs in a run that an HTTP Endpoint, an Event, a schedule, a standalone trigger or **Dispatch Workflow** starts. *Not yet run by the default host.*
- **[Dispatch Workflow](../reference/activities/runtime/dispatch-workflow.md)**: starts the process of another owner, and waits for it if you set it to wait.
- **Folders, tags and controlled tags**: a home for the workflow and an owner that you can filter on.

## Checks

- [ ] The description names the start event.
- [ ] The description names the business result.
- [ ] The description names the other ends.
- [ ] The description names what is outside.
- [ ] The description names one owner.
- [ ] The workflow has an owner tag whose value is one of the controlled values of that tag in Studio.
- [ ] You can show the main path in the diagram, from the start to the result.
- [ ] Every exception in the diagram is on the list of exceptions in the description of the workflow.
- [ ] The description of every step of the main path marks the step as automatic, assisted or by a person.
- [ ] A case the rules do not cover goes to a person and does not fail.
- [ ] Work that passes to another owner is another process.
- [ ] The workflow holds a procedure: an order of steps with a decision, a wait or a result that can fail halfway.
- [ ] The workflow has more than one step.
