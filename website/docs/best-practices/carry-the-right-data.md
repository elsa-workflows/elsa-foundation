# Carry the right data

> **In one sentence:** keep references to what must be current, dated copies of what was agreed, and the values that decide the route.

## The problem

An energy company copies the full customer record into the process on day 1. On day 40, it sends the contract to the old address.

Another team keeps only the number of the tariff. On day 40 the tariff costs more. The customer signed for the old price, but the process does not know it.

## What to do

Put each fact in one of four groups:

| The fact … | Example | The process keeps |
|---|---|---|
| lives in another system and must be current | Delivery address | A reference. Read it when you need it |
| was agreed, decided or sent at a moment | Signed price, consent | A copy with its date |
| decides the route | Risk level | The value |
| is large or sensitive | Scan of a passport | A reference to a safe place |

```mermaid
flowchart LR
    A[Agree on contract] -->|keep: customer number,<br/>signed price and date| W[Wait for start date]
    W --> B[Read current address]
    B --> C[Send welcome letter]
```

- Give a step only the values that it uses. Then a reader sees what the step depends on.
- Each value has one step that writes it.
- Use names of the business: "signed price", not "data2".
- From a message, keep only the facts that the process needs.
- After a long wait, check again before an important step. The address, the credit or the person can be different.

Reading again does not remove all risk. The value can change one second later. For an important change, let the owning system refuse old information. See [Protect an item from concurrent change](protect-an-item.md).

## When to use this

Use it for every process that waits. The longer the wait, the more important the difference between "current" and "agreed".

For a process of a few seconds, you can pass the values on.

## Common mistakes

| Mistake | What happens | Do this |
|---|---|---|
| The process becomes a second customer database | Two truths | Keep the reference |
| A reference to something that somebody can delete | The evidence is gone | Copy what you must show later |
| One large object that every step changes | Nobody knows who wrote what | Separate values, one writer each |
| Personal data stays in completed cases | A privacy risk for years | Keep less, and set how long completed cases stay |

## Model it in Elsa 4

| Part of the pattern | Elsa 4 |
|---|---|
| The identity of the case | The correlation id. A workflow that you start with **[Dispatch Workflow](../reference/activities/runtime/dispatch-workflow.md)** gets it too |
| Facts at the start | The inputs of the workflow, each with a type |
| Facts that later steps need | Variables. The result of a step is also available to later steps |
| Current facts | A step that reads the owning system, placed after the wait |
| Facts for a sub-process | The inputs of the reusable activity. It sees nothing else |
| Large and secret values | References and connections. See [Keep large and sensitive values safe](../solution/payloads.md) |

The host stores the data of a run with the run. Operators with the right permission can see it. So a value that must stay secret does not belong in a variable.

### Building blocks to ask for

If the toolbox does not have these parts, [ask for them](ask-for-a-building-block.md).

| Ask for | Say in your request | Kind |
|---|---|---|
| A step that reads current facts | Only the facts that you use, with business names | [Integration activity](building-blocks.md#integration-activity) |
| A step that stores a large document and gives a reference | Who can read it, and how long it stays | [Integration activity](building-blocks.md#integration-activity) |
| A calculation in several expressions | Examples with the expected result | [Function](building-blocks.md#function) |

## Check yourself

- [ ] For each value I can say "current" or "agreed".
- [ ] An agreed value has a date.
- [ ] After each long wait, the process reads the current values that it uses.
- [ ] No value is kept "because somebody may need it".

## How sure are we?

| Advice | Support | Limits |
|---|---|---|
| Data from another system is always from the past | **Defined** | A well-known argument, not a measurement |
| A dated copy for what was agreed | **Defined** | Same source. Ask a legal expert what you must keep |
| Keep little, and refer to large data | **Established practice** | Suppliers also say this because of technical limits |
| The four groups | **Our choice** | |

## Sources

- P. Helland, [Data on the outside versus data on the inside](https://www.cidrdb.org/cidr2005/papers/P12.pdf), 2005 (position paper)
- Camunda, [Handling data in processes](https://docs.camunda.io/docs/components/best-practices/development/handling-data-in-processes/) (supplier)
- Microsoft, [Saga pattern](https://learn.microsoft.com/en-us/azure/architecture/patterns/saga), on reading values again (supplier)
