# Ask, tell and listen

> **In one sentence:** decide for each contact whether you need an answer, and agree how the answer finds the right case.

## The problem

A garage orders a part. The step is "Contact supplier". Does the process wait for the part? Nobody can see it in the diagram.

The supplier sends "Part delivered" with the number of the customer. This customer has two cars in the garage. The message reaches the wrong repair.

## What to do

Choose the meaning first:

| Meaning | Does the process wait? | Example |
|---|---|---|
| **Ask**: I need an answer to continue | Yes | Order a part |
| **Tell**: I inform somebody and continue | No | Tell the customer that the repair started |
| **Listen**: something can arrive that I did not ask for | At the same time as other work | The customer withdraws the repair |

```mermaid
flowchart LR
    A[Find defect] --> W
    subgraph W[Get the part]
        direction TB
        L[Listen for an answer<br/>with this repair number]
        B[Order part<br/>with repair number] --> P[Day 3: phone supplier] --> X[Day 5: stop]
    end
    W -->|Delivered| D[Repair car]
    W -->|Not available| E[Discuss options with customer]
    W -->|No answer in time| E
```

The two paths in the block start together. The process listens during the order and during the phone call.

Then answer five questions for each message:

1. **Which case is it for?** Agree on a reference that both sides know. It must point to one case, such as the repair number.
2. **Can the answer come early?** A fast supplier can answer before you listen. Start to listen before you ask.
3. **Can it come twice?** The second message must have no effect.
4. **Can it come too late?** Say what happens then. See [Wait with a deadline](wait-with-a-deadline.md).
5. **What if no case matches?** Somebody must see that message.

**A message or a question?** A message is best when the other side can send one reliably. If it cannot, ask for the state at a slow and fixed interval, up to a limit. For an important wait, use both: wait for the message, and ask once before you give up.

**When others ask you.** The same questions apply in the other direction. If your work takes long, confirm the request at once. Tell the caller how to get the result. "Received" must never look like "completed". Report every end, also a failure and a refusal.

## When to use this

Use it for every contact with another party, another process or another system.

Do not use it for a technical call inside a step that the business never discusses.

## Common mistakes

| Mistake | What happens | Do this |
|---|---|---|
| Matching on the customer | The wrong case continues | Match on the case or on the request |
| A message to everybody, for one case | Several cases continue | Give the message the reference of the case |
| The process stops listening while it sends a reminder | The answer is lost | Listen until the wait ends |
| The caller hears only good news | The caller waits for ever | Report each end |

## Model it in Elsa 4

| Part of the pattern | Elsa 4 |
|---|---|
| Ask a system that answers at once | An activity that calls the system. See [Call another system](../solution/call-a-system.md) |
| Ask another process | **[Dispatch Workflow](../reference/activities/runtime/dispatch-workflow.md)** with a wait. The run that it starts gets the same correlation id |
| Wait for a message | **[Event](../reference/activities/primitives/event.md)** with the reference as its correlation id. For a call from outside, an **[HTTP Endpoint](../reference/activities/http/http-endpoint.md)** in the middle of the workflow |
| Tell, or answer | **[Publish Event](../reference/activities/primitives/publish-event.md)** with the reference as its correlation id |
| Report every end to a caller | An outer workflow that starts the work with **Dispatch Workflow**, waits, and reports. It also reports when the inner run ends with **Faulted** or **Cancelled** |

Know these facts:

- Elsa 4 does not keep an event for a wait that does not exist yet. Start the wait on one path, and send the request on another path.
- Put the listening path first. The step that asks must run in the background, as **Send HTTP Request** does. Otherwise, a very fast answer can be lost.
- Elsa 4 delivers an event at least once. A receiver must accept a repeat.
- An event without a correlation id reaches every run that waits for its name.
- If an **Event** only waits, turn off **Start new workflows**. The setting is on by default. With it on, the event can also start new runs.
- To report every failure, give the inner workflow the incident strategy **Fault**. With **Continue with incidents**, a run with a failed step still ends as **Completed**.
- If the inner workflow cannot start, **Dispatch Workflow** itself faults. Then no path runs, and an operator must inform the caller.

### Building blocks to ask for

If the toolbox does not have these parts, [ask for them](ask-for-a-building-block.md).

| Ask for | Say in your request | Kind |
|---|---|---|
| A step that sends the request | The reference that comes back in the answer. That it runs in the background | [Integration activity](building-blocks.md#integration-activity) |
| A step that asks for the status | Each status that you act on, and "Not known" | [Integration activity](building-blocks.md#integration-activity) |
| A source that turns an outside message into an event | The name of the event, the reference, and how to recognise a repeat | [Event source](building-blocks.md#event-source) |
| A step that reports the result to the caller | The kinds of caller, the answer "Not delivered", and the number of attempts | [Integration activity](building-blocks.md#integration-activity) |

## Check yourself

- [ ] I can say "ask", "tell" or "listen" for each contact.
- [ ] Each reference points to exactly one case.
- [ ] The process listens before the answer can come.
- [ ] Each request to us gets an answer for every possible end.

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
