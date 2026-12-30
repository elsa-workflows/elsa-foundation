# Ask for a building block

> **In one sentence:** if the toolbox misses a part, do not draw around it; ask for it in the words of the business.

## The problem

A garden centre sends orders to a carrier. The toolbox has no step for that. The designer draws one: a script that makes an address, a call, a script that reads the answer, and a decision on a number.

It works. Then a second process needs the carrier, and somebody copies the four steps. The carrier changes its answer. Now two processes are wrong, and nobody in the business can read them.

## What to do

**1. Check that you need new code.** Take the first line that fits:

| Try first | It fits if |
|---|---|
| A step that exists | It gives the answers that you need |
| A sub-process | The part has several business steps |
| A decision table | The part is a set of rules |
| A new building block, made in code | None of these fits, or the diagram shows technical work |

**2. Know the signs.** You need a building block if one of these is true:

- The diagram shows how a system works, not what the business does.
- The same script or the same three steps are in more than one place.
- A path has the name of a code, such as "404".
- Somebody types an address, a password or a product code into a step.

**3. Ask in the words of the business.** Do not describe the solution. Fill in this request:

| Line | Example |
|---|---|
| **Name** | Book a delivery |
| **Purpose** | The customer gets the order at home |
| **Inputs** | Order number, address, number of parcels |
| **Answers** | Booked, Address not served |
| **Result** | Tracking number, delivery date |
| **Failures** | The carrier does not answer |
| **Changes something?** | Yes. A repeat must not book twice |
| **Undo** | Cancel the delivery, until the evening before |
| **Waiting** | The carrier answers in seconds. More than one minute is too long |
| **Used in** | Web orders, returns |

**4. Build a prototype if you can.** Draw it once with the standard steps. It shows the data and the answers. The building block replaces it later.

**5. Accept it with cases.** Try each answer, one failure and one repeat. Then use it.

```mermaid
flowchart LR
    A[Something is missing] --> B{Does a standard part fit?}
    B -->|Yes| C([Use it])
    B -->|No| D[Write the request]
    D --> E[Agree on answers and failures]
    E --> F[Engineer builds and tests]
    F --> G[Try your cases]
    G -->|Correct| H([Use it])
    G -->|Not correct| E
```

**One building block does one thing.** "Contact the carrier" with a field for the kind of request is three building blocks in one. Nobody can read its answers.

## When to use this

Use it when you design, and also when you review an existing process.

Do not ask for code to hide a business decision. If the business wants to discuss a rule, keep it in the diagram or in a decision table.

## Common mistakes

| Mistake | What happens | Do this |
|---|---|---|
| "Build a call to system X" | You get a technical step with technical answers | Ask for what the business gets |
| Only the good answer is in the request | The first refusal is a failure | List every answer that you act on |
| Nobody says that the step changes something | A repeat does it twice | Fill in the lines about repeat and undo |
| One building block for a full process | The business cannot see the process | Keep each decision and each wait in the diagram |

## Model it in Elsa 4

In Elsa 4, engineers can add steps, functions, lists of values, triggers and rules for the host. They build them in code, and you use them in the designer.

- Each page of this guide has the heading "Building blocks to ask for". It names the building blocks for that problem.
- The [catalogue of building blocks](building-blocks.md) explains each kind: what to add to your request, how you use it, and its limits.

A published workflow uses the newest compatible release of a building block. A change that is not compatible gets a new major version. You choose it when you publish again. See [Change a process with open cases](change-with-open-cases.md).

## Check yourself

- [ ] No standard step, sub-process or decision table fits.
- [ ] The name and the answers do not contain the name of a system.
- [ ] Every answer in the request has a path in my process.
- [ ] The request says if a repeat is safe, and how to undo.

## How sure are we?

| Advice | Support | Limits |
|---|---|---|
| Hide technical work behind a business name | **Established practice** | We found no measurement of the effect |
| Make a step that changes something safe to repeat | **Defined** | The other system must help. See [Stay consistent across systems](stay-consistent.md) |
| The order of what to try first | **Our choice** | Code can be the better choice for a rule that a table cannot hold |
| The lines of the request | **Our choice** | Use another form if it answers the same questions |

## Sources

- Camunda, [Writing good workers](https://docs.camunda.io/docs/components/best-practices/development/writing-good-workers/) (supplier)
- Camunda, [Creating readable process models](https://docs.camunda.io/docs/components/best-practices/modeling/creating-readable-process-models/) (supplier)
- P. Helland, [Life beyond distributed transactions](https://www.ics.uci.edu/~cs223/papers/cidr07p15.pdf), 2007 (position paper)
