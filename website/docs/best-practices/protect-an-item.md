# Protect an item from concurrent change

> **In one sentence:** let the owning system refuse a change based on old information, and reserve only if conflicts are likely or expensive.

## The problem

A theatre sells seats. Two customers look at seat 12 at the same time. Both pay. Two people now stand in front of one seat.

The theatre adds a reservation. One process stops halfway and never releases its seat. The hall is "sold out" with an empty chair in the middle.

## What to do

Choose between two forms:

| Form | How it works | Use it if |
|---|---|---|
| **Check at the change** | Remember the version that you read. The owner refuses the change if the item is different now | Conflicts are rare, or work takes long |
| **Reserve** | The owner holds the item for you until an end time | Conflicts are likely, or lost work is expensive |

Start with the first form. Nothing can stay blocked. "Changed by somebody else" is then a normal answer: read again, or ask the person.

```mermaid
flowchart LR
    A[Reserve seat for 15 minutes] -->|Reserved| B[Customer pays]
    A -->|Taken| C[Offer other seat]
    B -->|Paid| D[Sell seat, with reservation number]
    B -->|Not paid in time| E[Release seat]
    D -->|Sold| F([Ticket sent])
    D -->|Reservation expired| G[Pay back, and offer other seat]
```

A payment can still arrive after the release. Then sell the seat if it is free, or pay the money back.

If you reserve, follow four rules:

1. **The owner holds the reservation.** Only that system can refuse every other buyer.
2. **It always has an end time.** Otherwise one stopped process blocks the item for ever.
3. **The end time alone is not enough.** A slow process can wake up after the end time and still sell the seat. So the change carries the reservation number, and the owner refuses an old number.
4. **Release on every way out.** The end time is the safety net, not the plan.

**A long wait.** A seat "on option" for a customer until Friday is a business agreement. That is fine, and it has a price: others hear "no". A technical lock that happens to stay during a wait is not fine.

## When to use this

Use it if two cases, two people or two systems can change the same item.

You do not need it if the changes do not depend on each other, such as adding a note.

## Common mistakes

| Mistake | What happens | Do this |
|---|---|---|
| Check first, change later, without a second check | Somebody changes it in between | Check at the moment of the change |
| A reservation in the process, not at the owner | Other systems do not know it | Keep it in the system that owns the item |
| The release only on the good path | Failed cases block items | Release on every path |
| "Taken" as an error | The customer sees "system error" | Make it an answer with a path |

## Model it in Elsa 4

| Part of the pattern | Elsa 4 |
|---|---|
| Check at the change | An activity that sends the version and has an outcome such as "Changed by somebody else". The platform team builds it for the system that owns the item |
| Reserve and release | Activities for the owning system, with the outcomes "Reserved" and "Taken" |
| Release on every way out | An outer workflow reserves, and starts the work with **[Dispatch Workflow](../reference/activities/runtime/dispatch-workflow.md)** and a wait. All its outcomes lead to the release. The release ends only this reservation, and does no harm after a sale. Give both workflows the incident strategy **Fault** |
| One open case for one item | The activation strategy **CorrelatedSingleton**, with the item as correlation id. See [Activation strategies](../essentials/activation-strategies.md) |

A second start for the same item is then refused. It does not wait in a queue. If an event starts the run, the sender hears nothing about it. If the sender must know, use **Dispatch Workflow** with a wait. A refused start then ends as **Faulted**. This protects only against runs of the same workflow. It does not protect against another system.

The correlation id must be known when the run starts. So this strategy does not work with a start by **HTTP Endpoint**, **Timer** or **Cron**. Use an event with a correlation id, or **Dispatch Workflow**.

The release does not run if an operator cancels the outer run, or if **Dispatch Workflow** itself faults. Then the end time frees the item.

## Check yourself

- [ ] The owner refuses a change that is based on old information.
- [ ] Every reservation has an end time.
- [ ] The change after a reservation carries the reservation number.
- [ ] "Taken" and "changed by somebody else" each have a path.

## How sure are we?

| Advice | Support | Limits |
|---|---|---|
| Check at the change if conflicts are rare or people think long | **Measured** | In simulations of databases. For busy items, reserving was better |
| The end time alone is not safe | **Defined** | An expert shows how it fails, and the correction |
| Let the owner protect the item, and do not build your own protection | **Measured** | In eight web applications, 53 of 91 home-made protections had a defect. We read only the abstract |
| A business option during a long wait is acceptable | **Our choice** | It costs you other customers |

## Sources

- M. Kleppmann, [How to do distributed locking](https://martin.kleppmann.com/2016/02/08/how-to-do-distributed-locking.html), 2016 (expert)
- R. Agrawal and others, [Concurrency control performance modeling](https://web.eecs.umich.edu/~jag/eecs584/papers/acl.pdf), 1987 (research)
- C. Tang and others, [Ad hoc transactions in web applications](https://doi.org/10.1145/3514221.3526120), 2022 (research, abstract)
- M. Fowler, [Optimistic Offline Lock](https://www.martinfowler.com/eaaCatalog/optimisticOfflineLock.html) (book pattern)
