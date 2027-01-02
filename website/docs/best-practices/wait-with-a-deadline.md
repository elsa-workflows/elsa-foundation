# Wait with a deadline

> **In one sentence:** decide for every wait what happens if nothing comes, and let the first of the answer and the deadline decide.

## The problem

A school asks parents for permission for a trip. The process waits for the answer. Some parents never answer. On the morning of the trip, nobody knows if these pupils may come.

Another process has a deadline, but it closes the case at the moment that the answer arrives. The parent gets "too late" and "thank you" on the same day.

## What to do

Fill in one line for each wait, together with the business:

| Waiting for | Normal | Remind | Escalate | End |
|---|---|---|---|---|
| Permission of parents | 5 days | Day 10 | – | Day 14: "Does not take part" |

```mermaid
flowchart LR
    S([Trip planned]) --> W
    subgraph W[Get permission]
        direction TB
        L[Listen for the answer]
        A[Ask for permission] --> R[Day 10: send reminder] --> X[Day 14: stop]
    end
    W -->|Answered| B[Add answer to list]
    W -->|Too late| C[List pupil as: does not take part]
```

Most parents answer in five days. So a reminder on day 10 reaches only the few who forgot.

1. **Listen before you ask.** Otherwise a fast answer can be lost.
2. **Only one side wins.** The answer and the deadline race. The first one decides, and it stops the other.
3. **A reminder does not close the door.** The process continues to listen.
4. **The end has a business name.** "Too late" is a result, with its own path.
5. **Say what a late answer means.** The answer can arrive one minute after the deadline. Accept it, refuse it, or start again.
6. **Say how you count.** Calendar days or working days? From which moment? For one step, or for the full case?

**When more than two things can happen**, use the same pattern. An offer can be accepted, refused, withdrawn or expired. All of them race in one wait, and the first decides.

**Escalation** moves work to another person. Use it only if that person can do something. Give the case and the reason.

## When to use this

Use it for every wait for a person, another party or a slow system.

Some waits have no limit on purpose, such as a request that a customer may continue at any time. Then write down who looks at old cases, and how often.

## Common mistakes

| Mistake | What happens | Do this |
|---|---|---|
| Silence means yes | Nobody took the decision | End with "no answer", or escalate |
| Many reminders | People stop reading them | Send few, at a useful moment |
| Escalation to somebody without power | The case waits in another place | Choose a person who can act |
| The deadline stops the wait, but not the work | An employee continues with a closed case | Withdraw open tasks |

## Model it in Elsa 4

Put the wait in a reusable activity, for example "Get permission". It has two outcomes: "Answered" and "Too late". Inside, **[Parallel](../reference/activities/control-flow/parallel.md)** starts two branches at the same time:

```mermaid
flowchart LR
    S[Parallel] --> E[Event: permission received] --> C1[Complete: Answered]
    S --> A[Ask for permission] --> D1[Delay: 10 days] --> M[Send reminder] --> D2[Delay: 4 days] --> C2[Complete: Too late]
```

| Part of the pattern | Elsa 4 |
|---|---|
| Listen for the answer | **[Event](../reference/activities/primitives/event.md)**, **[HTTP Endpoint](../reference/activities/http/http-endpoint.md)** or **[Create User Task](../reference/activities/user-tasks/create-user-task.md)** |
| The time | **[Delay](../reference/activities/scheduling/delay.md)**. It counts calendar time. The timer continues after a restart |
| The first one decides | **[Complete](../reference/activities/runtime/complete.md)**. The first Complete ends the reusable activity. The other path stops, and its wait or open task disappears |
| More events in one race | One path for each event, each with its own **Complete** |

A flowchart starts at one step only. So do not place the two paths beside each other without a step that starts both. Without that step, only one path runs.

Give the reference of the case to the reusable activity as an input. The **Event** needs it, and the activity does not see the variables of the workflow.

Know these facts:

- Put the listening path first. The step that asks must run in the background, as **Send HTTP Request** does. Otherwise, a very fast answer can be lost.
- If an **Event** only waits, turn off **Start new workflows**. The setting is on by default. With it on, the event can also start new runs.
- Elsa 4 has no calendar of working days. Ask for a way to wait until a working day.
- The input **Match deadline** of **Event** does not end the wait. Use a **Delay**.

Inside Elsa, only one **Complete** wins. That does not stop another system from accepting a late payment. That system must also refuse it, or you must return the money.

### Building blocks to ask for

If the toolbox does not have these parts, [ask for them](ask-for-a-building-block.md).

| Ask for | Say in your request | Kind |
|---|---|---|
| A step that asks, and runs in the background | The reference of the case, and that a fast answer must not be lost | [Integration activity](building-blocks.md#integration-activity) |
| A step that refuses a late answer in the other system | An answer such as "Already closed" | [Integration activity](building-blocks.md#integration-activity) |
| A wait in working days | The calendar, and who maintains the holidays | [Business activity](building-blocks.md#business-activity) |

## Check yourself

- [ ] Every wait has an answer to "what if nothing comes?".
- [ ] Only one path continues after the wait.
- [ ] The process still listens after the reminder.
- [ ] The business decided what a late answer means.

## How sure are we?

| Advice | Support | Limits |
|---|---|---|
| Decide what happens if nothing comes | **Established practice** | |
| The first event decides, and the others stop | **Defined** | BPMN describes this race. Stopping the others is one choice. Another is to ignore them |
| Reminders help | **Measured** | For patients, not for employees. The quality of the evidence is low to moderate |
| Do not send many reminders | **Measured** | Clinicians accepted fewer computer reminders when they got more of them. These were not reminders about a deadline |
| Escalate to a person who can act | **Our choice** | We found no trial that shows that escalation works |

## Sources

- OMG, [BPMN 2.0.2](https://www.omg.org/spec/BPMN/2.0.2/PDF), event-based gateway (standard)
- I. Gurol-Urganci and others, [Mobile phone messaging reminders](https://pubmed.ncbi.nlm.nih.gov/24310741/), 2013 (review of 8 trials, abstract)
- J. Ancker and others, [Effects of repeated alerts on alert fatigue](https://pmc.ncbi.nlm.nih.gov/articles/PMC5387195), 2017 (research, abstract)
- W. van der Aalst and others, [Deadline-based escalation](https://www.vdaalst.com/publications/p362.pdf), 2007 (research, simulation)
- Camunda, [Modeling with situation patterns](https://docs.camunda.io/docs/components/best-practices/modeling/modeling-with-situation-patterns/) (supplier)
