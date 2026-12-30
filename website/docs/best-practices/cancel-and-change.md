# Plan for cancellation and changes of mind

> **In one sentence:** agree for each phase of the case what somebody can still cancel or change, and what it costs.

## The problem

A webshop process shows how a customer orders a sofa. It does not show how a customer stops. On day two, the customer cancels by phone. An employee closes the order, but the process does not know it. On day five, the van arrives.

## What to do

Make a table with the business before you draw:

| Phase | Cancel | Change |
|---|---|---|
| Before payment | Free | Free. Check price and stock again |
| Paid, not packed | Money back | New check of price and stock |
| Packed or sent | Not possible. Use the return process | Not possible |

A **phase** is a part of the case in which one rule applies. Draw the rule once for the phase, not at each step.

```mermaid
flowchart LR
    A([Order paid]) --> P1
    subgraph P1[Phase: paid, not packed]
        direction LR
        B[Check stock] --> C[Plan delivery]
    end
    P1 -->|Phase completed| D[Pack and send]
    P1 -->|Customer cancels| E[Cancel planned delivery]
    E --> M[Pay money back]
    M --> F([Cancelled by customer])
    P1 -->|Customer changes order| G[Check new order]
    G -->|Possible, at most twice| N[Change the order<br/>and the planned delivery]
    N --> P1
    G -->|Not possible| K[Tell customer, keep old order]
    K --> P1
    D --> H([Delivered])
```

The diagram shows one phase. The phase before the payment has its own rule. After this phase, a request to cancel still gets an answer: "Not possible. Use the return process."

If the phase starts again, "Plan delivery" must change the existing plan, not make a second one. Keep listening for a cancellation while you check a change.

If somebody cancels:

1. **Stop open work.** Withdraw tasks and reminders. Tell the people who worked on it.
2. **Undo completed work**, with the rules of [Stay consistent across systems](stay-consistent.md).
3. **Answer the customer.** A request to cancel can also get a "no". Do not stop the case before you know the answer.
4. **Give the end its own name.** "Cancelled by customer" is not "Refused".

If somebody changes the request, go back to the first step whose result may be wrong now. A larger sofa needs a new check of the stock, but not a new address.

For rare changes, use one general path: a person looks at the case. Do not draw each possible change.

## When to use this

Use it if somebody outside the process can change their mind while the case is open.

For a process of a few seconds, let it complete. Then start a correction.

## Common mistakes

| Mistake | What happens | Do this |
|---|---|---|
| "Cancel at any time" | Somebody cancels when the van is already on the road | One rule for each phase |
| Only the process stops | An employee still packs the sofa | Withdraw the open work |
| A change that skips a check | The new order has a wrong price | Return to the first step that can be wrong |
| Every possible change in the diagram | The main path disappears | Draw the frequent ones. Give the others to a person |

## Model it in Elsa 4

Make each phase a reusable activity. Inside, the work and the wait for a cancellation are two paths that race. This is the pattern of [Wait with a deadline](wait-with-a-deadline.md).

| Part of the pattern | Elsa 4 |
|---|---|
| The phase | A reusable activity with outcomes such as "Phase completed", "Customer cancels" and "Customer changes order" |
| Listen for the request | An **[Event](../reference/activities/primitives/event.md)** on its own path, with the number of the order as correlation id |
| Stop the phase | **[Complete](../reference/activities/runtime/complete.md)** after the Event. The other path stops. Its waits and open tasks disappear |
| Undo completed work | Steps after the phase, on the path "Customer cancels" |

While the steps between two phases run, nothing listens. A cancellation that arrives then is lost. So keep these steps short, and check for a cancellation in the order system before the phase starts again.

**Complete** stops waits and tasks at once. A call to another system that already started can still have its effect. So check the status of that work before you undo it. If the phase waits for another workflow, **Complete** also cancels that run. No undo runs in it.

Cancelling a *run* is different. An operator does that for a technical reason. No path and no undo runs after it. Do not use it as the business way to cancel a case.

### Building blocks to ask for

If the toolbox does not have these parts, [ask for them](ask-for-a-building-block.md).

| Ask for | Say in your request | Kind |
|---|---|---|
| A source for the request to cancel | The reference of the case, and the answer to the sender | [Event source](building-blocks.md#event-source) |
| An undo for each step in the phase | The phases of your table, and which steps each one contains | [Undo activity](building-blocks.md#undo-activity) |
| A step that changes an existing plan | That it does not make a second one | [Integration activity](building-blocks.md#integration-activity) |

## Check yourself

- [ ] For each phase, the business said what can be cancelled and changed.
- [ ] After a cancellation, nobody works on the case.
- [ ] The customer gets an answer, also if it is "no".
- [ ] Reports show cancelled cases apart from refused cases.

## How sure are we?

| Advice | Support | Limits |
|---|---|---|
| Model events that can come at any moment as one separate path | **Established practice** | BPMN also defines this form |
| Decide about a partial undo when you accept a cancellation | **Established practice** | |
| One rule for each phase | **Our choice** | |
| A person for rare changes | **Our choice** | We found no study. It keeps the diagram small |

## Sources

- Camunda, [Building flexibility into BPMN models](https://docs.camunda.io/docs/components/best-practices/modeling/building-flexibility-into-bpmn-models/) (supplier)
- N. Russell and others, [Workflow exception patterns](https://www.vdaalst.com/publications/p325.pdf), 2006 (research)
- Microsoft, [Asynchronous Request-Reply](https://learn.microsoft.com/en-us/azure/architecture/patterns/asynchronous-request-reply) (supplier)
- OMG, [BPMN 2.0.2](https://www.omg.org/spec/BPMN/2.0.2/PDF) (standard)
