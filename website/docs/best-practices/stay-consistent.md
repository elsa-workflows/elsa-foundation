# Stay consistent across systems

> **In one sentence:** before you change the first system, know how you finish or undo the work in all of them.

## The problem

A venue rents a hall for weddings. One booking changes the calendar of the hall, the account of the customer and the order at the caterer.

The hall is reserved. The deposit is paid. Then the caterer says no. No button undoes everything, because each system already saved its part. The hall stays reserved, the customer misses the money, and no wedding takes place.

## What to do

This pattern has the name **saga**.

**1. Sort the steps.** Ask for each step: "If something fails later, what can we do about this one?"

| Step | If something fails later | Kind |
|---|---|---|
| Reserve the hall | Release it | Can be undone |
| Take the deposit | Pay it back. The customer sees both payments | Can be undone, with traces |
| Confirm the caterer | The caterer buys food. A cancellation costs the full price | Point of no return |
| Send the contract | Send it again until it arrives | Must succeed |

**2. Put them in this order.** First the steps that you can undo. Then the one step that you cannot undo. Then the steps that succeed if you repeat them.

```mermaid
flowchart LR
    subgraph S[Can go back]
        direction LR
        A[Reserve hall<br/>undo: release] --> B[Take deposit<br/>undo: pay back]
        B --> C[Confirm caterer<br/>point of no return]
        C -->|Caterer says no| N[Try one other caterer]
    end
    S -->|A caterer confirmed| D[Send contract]
    D --> E([Wedding booked])
    S -->|No caterer: all undone| F[Tell customer]
    F --> G([Booking not possible])
```

Are there two steps that you cannot undo? Look for a softer form of one of them. Ask the caterer for an option of 48 hours first.

**3. First try to go forward.** Another caterer is better than no wedding. Undo only if no other way exists.

**4. Undo is a business action.** It does not erase the past. Money that goes back is a new payment, and a cancellation can cost money. Undo your own change only, not the later change of somebody else. If one step depends on another, undo the later step first.

**5. Make each step safe to repeat.** Give each request a fixed number, such as "booking 4711, deposit". Send the same number on each attempt. A system that keeps the number sees that it already did this work. Ask if the other system does that, and for how long. This is also necessary for the undo: nobody gets the money back twice.

**6. No answer means "we do not know".** The payment system does not answer. The money may be taken, or not, or the request may still arrive.

```mermaid
flowchart TD
    A[Request deposit with fixed number] -->|Paid| OK[Continue]
    A -->|Refused| BACK[Go back]
    A -->|No answer| K[Ask for the status of this number]
    K -->|Paid| OK
    K -->|Not paid, and cannot arrive later| BACK
    K -->|Not known| P[Employee checks with payment company]
    P -->|Paid| OK
    P -->|Not paid| BACK
```

**7. An undo can fail.** Repeat it a few times. Then a named person completes it.

**8. Say what others see in between.** The hall is "on hold", not "booked".

## When to use this

Use it when one process changes two or more systems, and a half result hurts somebody.

You need less, or something else, in these cases:

| Situation | Do this |
|---|---|
| One system can do all the changes | Let it. That is simpler and safer |
| Every step succeeds if you repeat it | Only go forward. You need no undo |
| Nobody may see a half result | Do not use this pattern. Keep the data in one system |
| The damage is small | Correct it by hand. Let the business decide |

## Common mistakes

| Mistake | What happens | Do this |
|---|---|---|
| The step without undo comes early | The caterer is confirmed, and then the card is refused | Do everything that can fail before it |
| No answer counts as "failed" | The customer pays twice | Ask for the status first |
| A failed e-mail cancels the booking | A happy customer loses the hall | After the point of no return, only go forward |
| An undo without a plan for its failure | Nobody sees that the money did not go back | Name the person who completes it |

## Model it in Elsa 4

Elsa 4 has a capability for this pattern: compensation. *Not yet run by the default host.*

| Part of the pattern | Elsa 4, as designed |
|---|---|
| The steps that go back together | **[Compensation Scope](../reference/activities/compensation/compensation-scope.md)**. Each step can have a compensation, which is its undo |
| A step faults | The scope undoes the completed steps, newest first. It ends with **Compensated** |
| A step gives the answer "no" | **[Compensate](../reference/activities/compensation/compensate.md)** on that path. An answer is not a fault, so the scope does not undo by itself. Give this step an undo too, even if it only checks that nothing happened. Without it, the scope faults after the other undos |
| The point of no return | The last step of the scope. Put the steps that must succeed after the scope |
| Work that must stay, whatever happens later | **[Confirm](../reference/activities/compensation/confirm.md)** |
| An unknown result, or an undo that keeps failing | The scope undoes a step that reports an unknown result. If it has no undo, or if the undo keeps failing, the scope waits for a person |

An undo after an unknown result is safe only under two conditions. It does no harm if nothing happened, and it also stops a request that arrives later. Otherwise, let the step ask for the status first.

If an operator cancels a run, no undo runs. If a reusable activity changes systems, give the full activity an undo in the outer scope.

**Until then:** use two workflows, both with the incident strategy **Fault**. The inner workflow makes the changes. Its last step is the point of no return. The outer workflow starts it with **[Dispatch Workflow](../reference/activities/runtime/dispatch-workflow.md)** and waits.

```mermaid
flowchart LR
    A[Dispatch: make booking, and wait] -->|Completed| R{Caterer confirmed?}
    A -->|Faulted or Cancelled| K[Ask caterer for status]
    K --> R
    R -->|Yes| B[Send contract]
    R -->|Not known| P[Employee finds the answer]
    P -->|Confirmed| B
    P -->|Not confirmed| C
    R -->|No| C[Pay back deposit]
    C --> D[Release hall]
    D --> E[Tell customer]
```

- After a fault, the outer workflow does not know which steps completed. So it runs every undo. An undo must do no harm if there is nothing to undo.
- Before each undo, ask the other system for the status of that step. If a late request can still arrive, let a person check first.
- Each undo finds its work by the number of the booking. A run that faulted returns no result.
- If an undo faults, the steps after it do not run. A person must complete that undo and each later step, such as releasing the hall.
- If an operator cancels the outer run, the inner run stops too. No undo runs, and a person must complete it.
- If the inner workflow cannot start, the outer run faults at **Dispatch Workflow**. Nothing changed yet. An operator sees the incident, and a person tells the customer.

### Building blocks to ask for

If the toolbox does not have these parts, [ask for them](ask-for-a-building-block.md).

| Ask for | Say in your request | Kind |
|---|---|---|
| Each step that changes a system | The fixed number for a repeat, and the answer "We do not know" | [Integration activity](building-blocks.md#integration-activity) |
| An undo for each of these steps | The step that it reverses, and the number of the case | [Undo activity](building-blocks.md#undo-activity) |
| A step that registers a request | The number of the request, and the answers "Registered" and "Already registered" | [Integration activity](building-blocks.md#integration-activity) |
| A step that asks for the status of a request | The answers "Done", "Not done" and "Not known" | [Integration activity](building-blocks.md#integration-activity) |

## Check yourself

- [ ] For each step I know: can be undone, point of no return, or must succeed.
- [ ] Nothing that can still say "no" comes after the point of no return.
- [ ] Every request has a fixed number that the other system recognises.
- [ ] There is a path for "we do not know".
- [ ] A named person takes over if an undo fails.

## How sure are we?

| Advice | Support | Limits |
|---|---|---|
| Steps with an undo, and repair by a person | **Defined** | The original paper is from 1987, about one database. We found no study that measures results in practice |
| One point of no return, and only forward after it | **Defined** | More than one is possible, but only if each later route is sure to complete |
| Undo in the opposite order | **Defined** | Only necessary where steps depend on each other |
| A fixed number for each request | **Defined** | It works only if the receiver stores the number together with the change |
| No answer is unknown | **Defined** | |
| Ask for the status before you go back | **Our choice** | It follows from the point above |

## Sources

- H. Garcia-Molina and K. Salem, [Sagas](https://www.cs.princeton.edu/techreports/1987/070.pdf), 1987 (original paper)
- A. Zhang and others, [Global scheduling for flexible transactions](https://www.cerias.purdue.edu/assets/pdf/bibtex_archive/2001-104.pdf), 2001 (research)
- P. Helland, [Life beyond distributed transactions](https://www.ics.uci.edu/~cs223/papers/cidr07p15.pdf), 2007 (position paper)
- OMG, [BPMN 2.0.2](https://www.omg.org/spec/BPMN/2.0.2/PDF), on compensation (standard)
- Microsoft, [Saga](https://learn.microsoft.com/en-us/azure/architecture/patterns/saga) and [Compensating Transaction](https://learn.microsoft.com/en-us/azure/architecture/patterns/compensating-transaction) (supplier)
