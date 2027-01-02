# Build the model from the outcome

> **In one sentence:** agree on how the process can end, draw the shortest route to the good end, then add deviations one by one.

## The problem

A team draws a process from left to right. After an hour, the diagram has forty steps and many special cases. Nobody can point at the normal route. Nobody has asked how the process ends.

## What to do

The example is a town that gives parking permits to residents.

**1. Name the ends.** Ask: "When we close a request, what can we say about it?" The answers are: permit issued, request refused, request withdrawn, request expired.

**2. Draw the main path.** Take the good end. Add only the steps that every successful case needs. Show it to the business before you continue.

```mermaid
flowchart LR
    S([Permit requested]) --> A[Check address]
    A --> B[Decide eligibility]
    B --> C[Get payment]
    C --> E[Issue permit]
    E --> F([Permit issued])
```

"Get payment" is one phase. It starts to listen, sends the request, and waits. See [Wait with a deadline](wait-with-a-deadline.md).

**3. Collect the deviations.** Write each one on a card. Do not draw yet. First ask: "What do we do about it?" If nobody does anything different, it does not belong in the diagram. Then ask where it can happen:

| It can happen … | Draw it as | Example |
|---|---|---|
| after a step, as its result | a decision after that step | The resident is not eligible |
| during a step, because the step cannot do its work | an exception path from that step | The register does not know the address |
| during a wait, because time passes | a deadline on that wait | The resident does not pay |
| at any moment in a phase | one path for the full phase | The resident withdraws the request |
| after a completed step | an undo | The payment must go back |

**4. Add them one at a time.** Start with the deviation that happens most or costs most. Connect it to a named end, or back to the main path.

```mermaid
flowchart LR
    S([Permit requested]) --> A[Check address]
    A -->|Known| B[Decide eligibility]
    A -->|Not in register| M[Employee confirms address]
    M -->|Confirmed| B
    M -->|Not confirmed| R[Send refusal with reason]
    B -->|Eligible| C[Get payment]
    B -->|Not eligible| R
    R --> X([Request refused])
    C -->|Paid| E[Issue permit]
    E --> F([Permit issued])
    C -->|Too late| Y([Request expired])
```

**5. Say "at any moment" once.** A resident can withdraw until the payment. Do not draw a line from every step. Draw one path for the phase. See [Plan for cancellation and changes of mind](cancel-and-change.md).

**6. Read it back.** Can every case reach an end? Does a wait have no deadline? Is any work still open when a case ends?

Leave technical repeats out. If the register is down for ten minutes, the step tries again. No resident or employee does anything different.

## When to use this

Use it for a new process, and for a process that has grown without a plan.

Do not use it to find how people work today. That starts with watching and listening. If an expert chooses each next step, there is no main path. See [Decide whether to orchestrate](decide-whether-to-orchestrate.md).

## Common mistakes

| Mistake | What happens | Do this |
|---|---|---|
| Exceptions come first | The normal route is invisible | Finish the main path before you take a card |
| An end for each small variation | Three ends mean "refused" | Keep the reason as data, and the result as the end |
| A loop for each technical repeat | The diagram doubles in size | Leave the repeat inside the step |
| "Not paid?" directly after the request | The process asks before an answer can exist | Draw a wait with a deadline |

## Model it in Elsa 4

| Part of the pattern | Elsa 4 |
|---|---|
| The main path | A **[Flowchart](../reference/activities/flowchart/flowchart.md)** with one straight line of steps |
| A result that changes the route | The outcomes of the step. A path leaves the step from each outcome |
| A deadline on a wait | See [Wait with a deadline](wait-with-a-deadline.md) |
| One path for a full phase | The phase as a reusable activity, with its own outcomes. See [Plan for cancellation and changes of mind](cancel-and-change.md) |
| A named end | **[Finish](../reference/activities/primitives/finish.md)** with the result. It also ends all that still waits in the run |

### Building blocks to ask for

If the toolbox does not have these parts, [ask for them](ask-for-a-building-block.md).

| Ask for | Say in your request | Kind |
|---|---|---|
| One step for each step of the main path that is technical work | The name that the business uses, and the answers from your cards | [Integration activity](building-blocks.md#integration-activity) |
| Attempts inside that step | Which failures can disappear, and how long the business can wait | [Integration activity](building-blocks.md#integration-activity) |

## Check yourself

- [ ] I can name all ends without looking at the diagram.
- [ ] A person who did not draw it can point at the main path.
- [ ] Somebody acts on every deviation that I drew.
- [ ] No step exists only to repeat a technical call.

## How sure are we?

| Advice | Support | Limits |
|---|---|---|
| Ends first, then the main path, then one deviation at a time | **Established practice** | We found no experiment |
| Choose the form by where the deviation can happen | **Established practice** | It follows how BPMN defines decisions and events |
| Leave technical repeats out | **Established practice** | Not measured |
| The cards and the reading test | **Our choice** | |

## Sources

- Camunda, [Modeling beyond the happy path](https://docs.camunda.io/docs/components/best-practices/modeling/modeling-beyond-the-happy-path/) (supplier)
- B. Silver, [What is Method and Style?](https://www.trisotech.com/what-is-method-and-style/) (practitioner, on the site of a supplier)
- OMG, [BPMN 2.0.2](https://www.omg.org/spec/BPMN/2.0.2/PDF) (standard)
