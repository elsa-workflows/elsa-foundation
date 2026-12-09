---
id: scope-a-process
title: Scope a process before you draw it
principles: [diagram-is-the-procedure, no-process-no-workflow, activity-is-a-technical-capability]
capabilities: [triggers, standalone-triggers, workflow-inputs, outcomes, create-user-task, evaluate-decision, dispatch-workflow, folders-and-tags]
evidence: none
---

# Scope a process before you draw it

## Problem

A team is asked to "automate claims". One person starts drawing at the moment the claim form is sent in. Another starts at the first phone call. One ends at the payment, another at the letter to the claimant. Nobody can say who decides when the process changes.

Without a scope, a diagram grows in every direction. It takes in the work of other departments, it has no result that can be counted, and each exception is added where it happened to come up.

## Practice

**Before you draw, write down the event that starts the process, the business result it delivers, the other ways it can end, and the one person who owns it.**

```mermaid
flowchart LR
    S([Starts: claim received]) --> M[Main path:<br/>register, assess, pay]
    M --> R([Result: claim settled])
    M -.-> X1([Also ends: claim rejected])
    M -.-> X2([Also ends: claim withdrawn])
```

Five rules follow:

1. **A process starts at one business event and ends at a named business result.** "Claim received" to "Claim settled". The other ends are named too.
2. **One process has one business result and one owner.** When a part has another owner or another result, it is another process.
3. **Draw the main path first, then the exceptions.** The main path is what happens most often when nothing is wrong.
4. **Decide per step how much is automated**: automatic, assisted, or by a person. Raise the share of cases that pass without a person one step at a time.
5. **Work without a procedure is not a process.** A query, a calculation or a lookup is a service or an activity. See [principle 7](principles.md) and [Build a process from sub-processes](compose.md).

## In the workflow

**Write the scope.** Answer these on half a page, with the owner, before the first box:

| Question | Example |
|---|---|
| Which event starts it, and who or what causes it? | A claim is received from a policyholder or an intermediary |
| What is the one business result? | The claim is settled: paid, or rejected with a reason |
| In which other ways can it end? | Withdrawn by the claimant; closed after no reply in 60 days |
| Who owns it? | The head of claims. One name or one role |
| What is outside? | Recovering money from another insurer: its own process, its own owner |
| How is success counted? | Claims settled, and the time from received to settled |

**Draw it:**

1. Give the workflow the name of the process, as a verb and an object: "Handle a claim". Put the owner, the start, the result and what is outside in its description.
2. Make the start event the one way in. Use the trigger that matches it: an **HTTP Endpoint** for a request, an **Event** for something that happened elsewhere, a timer or cron trigger for a date. When the same process has several ways in, declare inputs and use standalone triggers. See [Offer a process over HTTP](expose-http-api.md).
3. Draw the main path from the start to the result. Follow [Draw a diagram people can read](readable-diagram.md).
4. List the exceptions with the owner and order them by how often they happen. Add them one at a time, most frequent first. Stop when what remains is rare: send what remains to a person with the facts. See [Hand a case to a person and continue](people-in-the-process.md).
5. Where the work passes to another owner, end your part there. Start the other process and, when you need its result, wait for it. See [Start work in another domain and learn the result](hand-off-between-domains.md) and [Build a process from sub-processes](compose.md).
6. File the workflow in the folder of its domain and tag it with its owner.

**Decide how much to automate.** Mark every step of the main path:

| Level | Meaning | In the workflow |
|---|---|---|
| Automatic | Rules decide and systems act | An activity, or **Evaluate Decision** with a decision table |
| Assisted | The process prepares a proposal and a person confirms or corrects it | **Create User Task** with the proposal in the prefill and actions such as "Confirm" and "Change" |
| By a person | A person decides with the facts in front of them | **Create User Task** with the facts and the business answers as actions |

Then raise the straight-through share stepwise:

1. Start with a person on every decision you are not sure of.
2. Measure how often the person confirms the proposal unchanged, and the reasons when not. See [Measure the process](measure-the-process.md).
3. Move a group of cases to automatic when the rule for it is clear and the owner agrees. Put the rule in a decision table. See [Make a business decision](decide.md).
4. Keep the path to a person for everything the rules do not cover.

**Test whether it is a process at all.** It is a process when it has steps in an order, a decision, a wait or a result that can fail halfway. When it reads data and returns it, build a service. When it is one technical step used by many processes, ask for an activity.

## Provided by the .NET engineer

| What | Why |
|---|---|
| The triggers the start events need, with the standalone trigger features in the host | So the process starts at the business event and not at a technical one |
| Services for queries and calculations that hold no procedure | So these do not become workflows |
| Activities for the technical steps the main path uses | So the first diagram can be the main path and nothing else |
| The user task features, with forms that show a proposal and take a correction | So a step can be assisted before it is automatic |
| A controlled tag for the owner, such as an owning team, with the agreed values | So every workflow has an owner that can be filtered on |
| Figures per step: how often a person changed the proposal, and why | So the owner can decide what to automate next |

Signs that something is missing:

- The process starts with steps that fetch what the trigger should have delivered.
- A third of the workflows return data and have no decision and no wait.
- Every case goes to a person because there is no way to show a proposal.
- Nobody can list the workflows of one owner.

## Elsa 4 capabilities used

- **Triggers**: HTTP Endpoint, Event, Timer and Cron, in the diagram or as **standalone triggers** that fill the declared inputs of a workflow.
- **Outcomes** with **Complete**, and **Finish**: the named ends of a reusable activity and of a workflow.
- **Create User Task**: a title, an assignee or a group, actions that become outcomes, a form and a prefill.
- **Evaluate Decision**: a decision table as the automatic form of a decision.
- **Dispatch Workflow**: starts the process of another owner, and waits for it when asked to.
- **Folders, tags and controlled classifications**: a home for the workflow and an owner that can be filtered on.

## Signs it is going wrong

- Two people give different answers to "where does this process start?".
- The diagram has no end that the business would count.
- A change needs the agreement of three departments, and none of them decides.
- The first version tries to cover every exception and is not finished after months.
- A process is fully automatic on paper and half the cases are repaired by hand afterwards.
- A workflow has one step and returns what that step returns.

## Checks

- [ ] The description names the start event, the business result, the other ends and what is outside.
- [ ] The workflow has one owner, recorded as a tag and in the description.
- [ ] The main path can be pointed out in the diagram, from the start to the result.
- [ ] Every exception in the diagram is on the list agreed with the owner.
- [ ] Every step of the main path is marked automatic, assisted or by a person.
- [ ] A case the rules do not cover goes to a person and does not fail.
- [ ] Work that passes to another owner is another process.
- [ ] The workflow holds a procedure: an order of steps with a decision, a wait or a result that can fail halfway.
