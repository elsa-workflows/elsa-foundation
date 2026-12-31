# Separate refusals, exceptions and failures

> **In one sentence:** look at what the business does next, not at what went wrong, to decide if something belongs in the diagram.

## The problem

A hotel process has one path called "Error". A full hotel ends there. So does a passport that nobody can read, and a booking system that does not answer. All three end in one mailbox.

The guest with the full hotel gets no other date. The booking that failed for ten seconds waits for a person until Monday.

## What to do

Ask one question: **what happens next?**

| Kind | Question | Example | Model it as |
|---|---|---|---|
| **Refusal** | Did the step do its work, with the answer "no"? | No room on this date | A named answer with its own path |
| **Exception** | Could the step not do its work, and does the business now do something else? | The passport is not readable | A named path to other work |
| **Failure** | Did something technical break, and does the business do nothing different? | The booking system does not answer | Not in the diagram. If it can disappear, repeat it a few times. If not, warn somebody at once |

```mermaid
flowchart LR
    A[Reserve room] -->|Reserved| B[Check passport]
    A -->|No room| C[Offer other date]
    B -->|Valid| D([Guest checked in])
    B -->|Not valid| F([Check-in refused])
    B -->|Not readable| E[Receptionist checks passport]
    E -->|Valid| D
    E -->|Not valid| F
```

The booking system that does not answer is not in this diagram. But if the hotel decides to write bookings on paper after ten minutes, that is a business choice. Then draw it.

**Repeat with care.**

- Repeat only a failure that can disappear.
- Wait longer after each attempt, and stop after a few.
- Let one place do the repeats. If two places repeat, the attempts multiply.
- Then tell a person who can repair it.

**Test these reactions.** Teams often test only the good route. See [Prove the model with scenarios](prove-with-scenarios.md).

**Draw a failure once, at the edge.** Somebody waits for the result of the process. If the process cannot complete, that person must hear it. One path at the edge, such as "Could not be completed", is enough. If one step needs a different reaction, give that step its own path.

**Protect a long case.** A short failure in week five must not end a case of six weeks. Give the risky step its own small process, or draw "not available" as an answer: try again tomorrow, or ask a person.

## When to use this

Use it for every step that can end without the result that you want.

Do not try to draw everything that can happen. Draw a path only if somebody acts on it.

## Common mistakes

| Mistake | What happens | Do this |
|---|---|---|
| A question "did it work?" after each step | The diagram doubles | Leave failures out, and act at the edge |
| A refusal as an error | The customer sees "system error" for a clear "no" | Give the refusal a name and a path |
| A repeat of something that cannot succeed | Three days of attempts with a wrong bank account | Repeat only what can disappear |
| One path that catches everything | A real defect looks like a normal case | Name what you catch |
| A second request for payment, hidden as a repeat | The customer is surprised | If a person notices it, draw it |

## Model it in Elsa 4

| Part of the pattern | Elsa 4 |
|---|---|
| A refusal or an exception | An outcome of the activity or the reusable activity, with a business name |
| A failure | A fault. The host opens an incident for the operator. **[Fault](../reference/activities/primitives/fault.md)** raises one on purpose |
| What a failure does to the run | The incident strategy of the workflow. **Fault** ends the run. **Continue with incidents** stops only the path of the failed step. **Wait for retry** holds the failed step until an operator retries it |
| Repeats | Inside the activity. The platform team decides which failures an activity repeats, and how often. **[Send HTTP Request](../reference/activities/http/send-http-request.md)** does not repeat a call. A call without an answer is an outcome there, unless you turn on **Fail when the request fails** |
| The edge of the process | An outer workflow that starts the work with **[Dispatch Workflow](../reference/activities/runtime/dispatch-workflow.md)** and waits. **Faulted** and **Cancelled** are paths there |
| Protect a long case, and a person can repair the cause | The incident strategy **Wait for retry** |
| Protect a long case, and the business needs another path | An outer workflow for one risky step. The inner run can fault, and the long run continues on the path **Faulted** |

Give the inner workflow the incident strategy **Fault**. With **Continue with incidents**, a run with a failed step still ends as **Completed**. If the inner workflow cannot start, **Dispatch Workflow** itself faults. Then no path runs, and an operator must inform the caller.

After the strategy **Fault** ends a run, an operator cannot continue it at the failed step. So a long case needs protection.

With **Wait for retry**, completed steps do not run again. The failed step runs again from its start, so it must be safe to repeat. Until the retry, nobody who waits for the result hears anything. Some failures still end the run, such as a **Fault** step. See [Operate and recover runs](../solution/operate-and-recover.md).

### Building blocks to ask for

If the toolbox does not have these parts, [ask for them](ask-for-a-building-block.md).

| Ask for | Say in your request | Kind |
|---|---|---|
| A step with your refusals and exceptions as answers | Each answer that the business acts on | [Integration activity](building-blocks.md#integration-activity) |
| More attempts for a failure that disappears | Which failures, how many attempts, and the time between them | [Integration activity](building-blocks.md#integration-activity) |
| An alert for the team that repairs | Which failures, and how fast somebody must know | Work of the platform team, not a building block |

## Check yourself

- [ ] Every path has a name that tells what the business does.
- [ ] No path exists only to repeat a technical call.
- [ ] A repeat stops, and then a person hears about it.
- [ ] Whoever waits for the result also hears that it failed.
- [ ] A short failure cannot end a case of weeks.

## How sure are we?

| Advice | Support | Limits |
|---|---|---|
| Look at the reaction, not at the cause | **Established practice** | |
| Keep failures out of the normal flow | **Established practice** | The research paper states this as a starting point, not as a result |
| Test how the process reacts to failures | **Measured** | In five data systems, 92% of 48 catastrophic failures came from wrong reactions to known errors. These were not business processes |
| Limit repeats | **Measured** | In more than half of 21 studied incidents, repeats kept the overload alive |
| One path at the edge | **Our choice** | A default, not a law |

## Sources

- Camunda, [Dealing with problems and exceptions](https://docs.camunda.io/docs/components/best-practices/development/dealing-with-problems-and-exceptions/) (supplier)
- N. Russell and others, [Workflow exception patterns](https://www.vdaalst.com/publications/p325.pdf), 2006 (research)
- D. Yuan and others, [Simple testing can prevent most critical failures](https://www.eecg.utoronto.ca/~stumm/Papers/Yuan-OSDI-14.pdf), 2014 (research)
- L. Huang and others, [Metastable failures in the wild](https://www.usenix.org/publications/loginonline/metastable-failures-wild), 2022 (research, summary of the authors)
