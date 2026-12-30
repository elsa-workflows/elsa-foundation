# Decide whether to orchestrate

> **In one sentence:** use a process when somebody owns an end result that depends on several steps, and use something simpler when nobody does.

## The problem

A team has a workflow tool, so every problem starts to look like a workflow. A simple lookup becomes a diagram with five steps.

Another team only sends events between systems. Each system reacts to the previous one. When a customer asks "where is my order?", nobody can answer. The process exists, but nobody can see it.

## What to do

Ask four questions. The example is a company that hires a new employee.

| Question | If yes | Example |
|---|---|---|
| Does one party own an end result that needs several steps, and must it know if the result was reached? | Orchestrate: one process directs the steps | Hiring one person, from application to contract |
| Do steps depend on each other's answers, or wait for people or other parties? | Orchestrate | The contract waits for the reference check |
| Do others only need to know that something happened? | Send an event, and let them react | The canteen wants to know about new staff |
| Does an expert choose the next step from the full picture of the case? | Support case work: offer possible tasks, not a fixed route | Assessing an unusual candidate |

If no question gets a "yes", you probably need no process. One system that answers one question is a service.

You can combine these forms. One process hires the person. At the end, it tells others with an event.

```mermaid
flowchart LR
    A[Check references] --> B[Agree on contract]
    B --> C[Create employee record]
    C --> D([Employee hired])
    C -. event: employee hired .-> E[Canteen]
    C -. event: employee hired .-> F[Parking]
```

The hiring process does not wait for the canteen. If the canteen fails, the person is still hired.

## When to use this

Use it before you draw a new process, and when you judge an existing one.

It does not apply when a law or a contract already says who coordinates.

## Common mistakes

| Mistake | What happens | Do this |
|---|---|---|
| One central process holds the rules of every team | Each change needs the central team | Leave a rule with the team that owns the subject |
| A chain of events in which every link is necessary | The process is invisible, and a lost link stops it | Give the end result an owner, and orchestrate it |
| Expert work in a fixed route | People work around the system | Offer the possible tasks, and let the expert choose |
| A diagram for a single lookup | More to build, test and run, for no benefit | Use a service |

## Model it in Elsa 4

| Part of the pattern | Elsa 4 |
|---|---|
| One process directs the steps | A workflow. The host keeps its state while it waits |
| Tell others that something happened | **[Publish Event](../reference/activities/primitives/publish-event.md)**. Workflows can start on the event, or wait for it |
| React to an event | A workflow that starts on an **[Event](../reference/activities/primitives/event.md)** |
| Offer an expert the possible tasks | The toolbox has no special activity for case work. A **[Create User Task](../reference/activities/user-tasks/create-user-task.md)** in a loop can offer the next actions, for a short list |

Elsa 4 delivers an event at least once, so a receiver must accept a repeat.

### Building blocks to ask for

If the toolbox does not have these parts, [ask for them](ask-for-a-building-block.md).

| Ask for | Say in your request | Kind |
|---|---|---|
| A start by a message from another system | What counts as one start, and its data | [Trigger](building-blocks.md#trigger) |
| News from another system about an open case | The name of the event, its data, and the reference of the case | [Event source](building-blocks.md#event-source) |
| A lookup in another system | The question, and each possible answer | [Integration activity](building-blocks.md#integration-activity) |
| A calculation or a check that needs no process of its own | The question, and each possible answer | [Business activity](building-blocks.md#business-activity) |

## Check yourself

- [ ] I can name the end result, and who owns it.
- [ ] At least one step depends on the answer of another step, or on a wait.
- [ ] Each event is for parties whose failure does not change my result.
- [ ] I do not force expert work into a fixed order.

## How sure are we?

| Advice | Support | Limits |
|---|---|---|
| Both styles have a place, and you can combine them | **Established practice** | We found no good study that compares their results |
| The four questions | **Our choice** | Suppliers disagree. AWS orchestrates between services, and Microsoft suggests events between domains |
| Case work is a different style | **Defined** | The paper describes the style. It does not compare results |

Suppliers of workflow engines prefer orchestration, and we are one of them. Suppliers of event platforms prefer events.

## Sources

- Microsoft, [Choreography pattern](https://learn.microsoft.com/en-us/azure/architecture/patterns/choreography) (supplier)
- AWS, [Choosing an approach](https://docs.aws.amazon.com/prescriptive-guidance/latest/modernization-integrating-microservices/choosing-approach.html) (supplier)
- G. Hohpe and B. Woolf, [Process Manager](https://www.enterpriseintegrationpatterns.com/patterns/messaging/ProcessManager.html) (book pattern)
- A. Megargel and others, [Microservices orchestration vs. choreography: a decision framework](https://cposkitt.github.io/files/publications/microservices_df_edoc21.pdf), 2021 (research, three cases)
- W. van der Aalst and others, [Case handling](https://www.vdaalst.com/publications/p252.pdf) (original paper)
