# Communicate with others outside the process

> **In one sentence:** decide if your process must wait for an answer, and send a reference so that the answer reaches the right case.

## The problem

A garage repairs cars. Each repair is one **case**: one piece of work that the process carries out. The garage has 50 open repairs.

One repair needs a part. The diagram has the step "Contact supplier". Does the repair wait for the part, or does it continue? Nobody can see it.

Two days later, the supplier sends "Part delivered", with the number of the customer. This customer has two cars in the garage. The mechanic starts on the wrong car.

## What to do

### Step 1: decide if the process must wait

| Situation | Example | Does the process wait? |
|---|---|---|
| **Ask**: you need an answer | "Can you deliver this part?" | Yes. The repair cannot continue without the part |
| **Tell**: you only inform somebody | "Your repair has started." | No. The repair continues at once |
| **Listen**: news can come that you did not ask for | The customer calls: "Stop the repair." | No, but the process must be ready for it while it works |

Use a name that shows the situation. "Order part and wait" is clear. "Contact supplier" is not.

### Step 2: make sure that the answer reaches the right case

Send a reference with every question, and ask the other side to send it back. The reference must belong to one case only.

The garage sends the repair number with the order. The supplier sends "Part delivered for repair 4711". Now it is clear which car it is. The number of the customer is not enough, because one customer can have two repairs.

### Step 3: decide what happens if the answer does not come as planned

| The answer … | Do this |
|---|---|
| comes very fast | Start to listen before you ask. Otherwise you can miss it |
| comes twice | Ignore the second one |
| comes too late, or never | Set a deadline. See [Wait with a deadline](wait-with-a-deadline.md) |
| fits no open case | Show it to a person |

The three steps together give this diagram:

```mermaid
flowchart LR
    A[Find defect] --> W
    subgraph W[Order part and wait]
        direction TB
        L[Listen for an answer<br/>with this repair number]
        B[Order part<br/>with repair number] --> P[Day 3: phone supplier] --> X[Day 5: stop waiting]
    end
    W -->|Delivered| D[Repair car]
    W -->|Not available| E[Discuss options with customer]
    W -->|No answer in time| E
```

The two lines in the block start together. So the garage still listens while somebody phones the supplier.

**If the supplier cannot send a message**, ask for the status at fixed times, such as every morning. Stop at the deadline.

### When others ask you

Sometimes your process is the other side. An insurer asks the garage for the cost of a repair.

- If the answer takes long, first confirm: "We received your question."
- Do not let "received" look like "completed".
- Send their reference back with the answer.
- Always answer, also if the answer is "no" or "it failed".

## When to use this

Use it each time the process deals with somebody or something outside it: a customer, a supplier, another process or another system.

You do not need it for a technical call inside a step, if nobody in the business discusses that call.

## Common mistakes

| Mistake | What happens | Do this |
|---|---|---|
| The reference is the customer number | The wrong repair continues | Use the number of the case |
| The step has a vague name, such as "Contact supplier" | Nobody knows if the process waits | Say in the name what you ask, and if you wait |
| The process stops listening while it sends a reminder | The answer is lost | Listen until the wait ends |
| Only good news goes back to the person who asked | That person waits for ever | Send an answer for every end |

## Model it in Elsa 4

| Part of the pattern | Elsa 4 |
|---|---|
| The reference | The correlation id. **[Set Correlation Id](../reference/activities/primitives/set-correlation-id.md)** gives it to the run |
| Ask a system that answers at once | An [integration activity](building-blocks.md#integration-activity) |
| Ask another process | **[Dispatch Workflow](../reference/activities/runtime/dispatch-workflow.md)** with a wait |
| Tell | **[Publish Event](../reference/activities/primitives/publish-event.md)**, or an integration activity |
| Listen, or wait for an answer | **[Event](../reference/activities/primitives/event.md)** with the reference as its correlation id. Turn off **Start new workflows**, because this event must not start a new case |
| Wait for a call from another system | An **[HTTP Endpoint](../reference/activities/http/http-endpoint.md)** in the middle of the workflow |
| Listen before you ask, with a deadline | The form with two branches in [Wait with a deadline](wait-with-a-deadline.md#model-it-in-elsa-4) |
| Always answer the person who asked | An outer workflow. See [Separate refusals, exceptions and failures](refusals-exceptions-failures.md#model-it-in-elsa-4) |

Three facts are important for your design:

- Elsa 4 does not keep an event if no case waits for it.
- An event can arrive twice.
- An event without a reference reaches every case that waits for that event.

### Building blocks to ask for

If the toolbox does not have these parts, [ask for them](ask-for-a-building-block.md).

| Ask for | Say in your request | Kind |
|---|---|---|
| A step that sends the request | The reference that comes back in the answer. That it runs in the background | [Integration activity](building-blocks.md#integration-activity) |
| A step that asks for the status | Each status that you act on, and "Not known" | [Integration activity](building-blocks.md#integration-activity) |
| A source that turns an outside message into an event | The name of the event, the reference, and how to recognise a repeat | [Event source](building-blocks.md#event-source) |
| A step that reports the result to the caller | The kinds of caller, the answer "Not delivered", and the number of attempts | [Integration activity](building-blocks.md#integration-activity) |

## Check yourself

- [ ] For each message, I know if the process waits.
- [ ] Each reference belongs to one case only.
- [ ] I know what happens if the answer is early, late, double or missing.
- [ ] Everybody who asks us something gets an answer, also if it is "no".

## How sure are we?

| Advice | Support | Limits |
|---|---|---|
| Match an answer by a reference | **Defined** | A known integration pattern |
| Accept a repeated message | **Defined** | The argument is strong. It is not a measurement |
| Prefer a message if the other side can send one reliably. Otherwise, ask at a fixed interval | **Established practice** | A fixed interval adds delay, and that is measured. For a wait of days, a minute is not important |
| Confirm at once, report later | **Defined** | The HTTP standard describes such an answer as no promise |
| Listen before you ask | **Our choice** | Necessary where early messages are not kept |

## Sources

- G. Hohpe and B. Woolf, [Correlation Identifier](https://www.enterpriseintegrationpatterns.com/patterns/messaging/CorrelationIdentifier.html) (book pattern)
- P. Helland, [Life beyond distributed transactions](https://www.ics.uci.edu/~cs223/papers/cidr07p15.pdf), 2007 (position paper)
- IETF, [RFC 9110, section 15.3.3](https://www.rfc-editor.org/rfc/rfc9110.html#section-15.3.3) (standard)
- Microsoft, [Asynchronous Request-Reply](https://learn.microsoft.com/en-us/azure/architecture/patterns/asynchronous-request-reply) (supplier)
- X. Mi and others, [An empirical characterization of IFTTT](https://www-users.cse.umn.edu/~fengqian/paper/ifttt_imc17.pdf), 2017 (research)
