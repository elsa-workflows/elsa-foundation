# Set the boundaries of one process

> **In one sentence:** before you draw, write down what one case is, what starts it, how it can end, and who owns it.

## The problem

A laundry works for hotels. "The laundry process" means something different to the driver, the washing hall and the finance team. The first diagram shows the daily collection of towels and the monthly invoice as one process. Nobody can say when that process ends.

## What to do

Write a short charter with the process owner. Five sentences are enough.

| Sentence | Example |
|---|---|
| **One case is …** | one load of laundry from one hotel |
| **It starts when …** | the driver collects the load |
| **It can end as …** | returned complete, returned with loss, or refused |
| **It is owned by …** | the operations manager |
| **It does not include …** | the invoice, and the contract with the hotel |

Then test the boundary with one question: **do the numbers match?** One hotel has thirty loads in a month, but one invoice. Thirty and one do not match, so these are probably two processes. This is a strong sign, not a proof. If the items succeed or fail together, keep them in one process.

```mermaid
flowchart LR
    subgraph P1["Process: return a load (daily)"]
        A([Load collected]) --> B[Wash and check] --> C([Load returned])
    end
    subgraph P2["Process: bill a hotel (monthly)"]
        D([Month ended]) --> E[Add up loads] --> F([Invoice sent])
    end
    C -. delivery records .-> E
```

Name each end after its result. "Processed" does not tell a success from a refusal.

Also name the few milestones that management asks about. See [Record evidence and measure results](evidence-and-measures.md).

## When to use this

Use it for every new process, and when people disagree about an existing one.

It is less useful for exploratory work, where nobody knows the possible ends at the start.

## Common mistakes

| Mistake | What happens | Do this |
|---|---|---|
| One process per department | The request of the customer disappears between two diagrams | Follow the case from trigger to result |
| One process for the full life of a customer or contract | The case is open for years, and every change meets it | Model each active phase: start, change, end |
| One end with the name "Done" | Nobody can count refusals | One named end per business result |
| Two owners | Nobody decides about a change | Choose one owner, and list the others as advisers |

## Model it in Elsa 4

| Part of the pattern | Elsa 4 |
|---|---|
| One process | One workflow. One case is one run |
| The identity of the case | The correlation id. **[Set Correlation Id](../reference/activities/primitives/set-correlation-id.md)** gives the run its business key, such as the load number |
| The start | A trigger, such as an **[Event](../reference/activities/primitives/event.md)**, an HTTP request or a schedule |
| A named end | **[Finish](../reference/activities/primitives/finish.md)** with the business result as its outcome |
| Owner and scope | The description of the workflow, and a tag for the owner. A workflow has no separate field for its owner. The person who manages the tags can make a tag with a fixed list of owners |

### Building blocks to ask for

If the toolbox does not have these parts, [ask for them](ask-for-a-building-block.md).

| Ask for | Say in your request | Kind |
|---|---|---|
| A start from something new, such as a message or a file | What counts as one start, and how to recognise a repeat | [Trigger](building-blocks.md#trigger) |
| A check that each workflow has named ends | The rule, and the text of the message. A check on the owner belongs in the pipeline | [Check on workflows](building-blocks.md#check-on-workflows) |

## Check yourself

- [ ] I can finish the sentence "One case is …" in one line.
- [ ] Every end has a name that the business uses.
- [ ] One role decides about changes.
- [ ] Nothing in the process happens at a different rhythm than the case.

## How sure are we?

| Advice | Support | Limits |
|---|---|---|
| Start from the case, its start and its ends | **Established practice** | No study compares it with starting to draw at once |
| Separate processes when the numbers do not match | **Established practice** | Known from modelling experts, not measured |
| One named end per result | **Established practice** | A research guideline prefers a single end, because models with more ends had more errors. We think that the named result is worth it |
| The charter with five sentences | **Our choice** | Use another form if it answers the same questions |

## Sources

- B. Silver, [What is Method and Style?](https://www.trisotech.com/what-is-method-and-style/) (practitioner, on the site of a supplier)
- Camunda, [Situation patterns](https://docs.camunda.io/docs/components/best-practices/modeling/modeling-with-situation-patterns/) and [Versioning process definitions](https://docs.camunda.io/docs/components/best-practices/operations/versioning-process-definitions/) (supplier)
- J. Mendling, H. Reijers and W. van der Aalst, [Seven Process Modeling Guidelines](https://www.vdaalst.com/publications/p574.pdf) (research)
