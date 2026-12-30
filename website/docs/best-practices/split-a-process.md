# Split a large process

> **In one sentence:** split a process where a part has its own meaning, owner or life, and not only because the diagram is large.

## The problem

The diagram of an energy company does not fit on a screen. The team puts the left half in a box called "Part 1" and the right half in "Part 2". The page is now small. To understand one case, a reader must open both boxes and remember what is in the other.

The opposite also happens. The team copies the process for each product. A correction in one copy does not reach the others.

## What to do

First simplify. Remove steps that say nothing. Move rules to a [decision table](keep-rules-out-of-the-flow.md). Then look at the parts that are left.

| The part … | Use | Example: a customer moves house |
|---|---|---|
| has its own named result, and only this process needs it | A phase inside the same process | Agree on the moving date |
| has the same steps and meaning in several processes | A shared sub-process | Read the meter |
| has its own owner, or changes at its own rhythm | A separate process, with an agreed request and answer | Make the final invoice |
| lives longer than the case, or has a different count | A separate process that only gets a message | Collect the debt of the old address |

```mermaid
flowchart LR
    A([Move reported]) --> B[Agree on moving date]
    B --> C[[Read the meter]]
    C -->|Reading accepted| D[[Make final invoice]]
    C -->|No access after two visits| E[Estimate the reading]
    E --> D
    D -->|Invoice sent| F([Move completed])
    D -->|Data not complete| G[Employee corrects data<br/>and makes invoice]
    G --> F
```

Give each part a name, its inputs and a short list of answers. The main process must react to each answer. A reader then needs only the contract, not the inside.

**Between owners, the contract is all that counts.** The owner of the invoice process can change everything behind it. A change of the contract itself needs an agreement, a new version, and a time in which both versions work. A version number alone protects nobody.

**Variants.** Two products, countries or customer groups often follow the same procedure with different rules.

- If only values differ, keep one process and put the values in data.
- If one part differs, keep one process and choose the variant of that part.
- If the order of steps, the owner or the rhythm of change differs, use separate processes. Share the parts that are really the same.

## When to use this

Use it when a diagram grows, when two teams change it, or when a copy appears.

Do not split if the only reason is that the diagram looks large. About 50 elements is a good moment to stop and look. It is not a limit.

## Common mistakes

| Mistake | What happens | Do this |
|---|---|---|
| A box called "Part 2" | The reader loses the case | Split only a part that has a business name |
| Sharing a part because it looks the same today | Two teams block each other | Share only what has the same meaning and owner |
| A split by department | One phase is cut in half | Follow the result, not the organisation |
| One process with every variant drawn in it | Nobody can follow one product | Put values in data, and choose variants at one point |

## Model it in Elsa 4

| Part of the pattern | Elsa 4 |
|---|---|
| A phase or a shared sub-process | A reusable activity, with inputs, outputs and outcomes. **[Complete](../reference/activities/runtime/complete.md)** ends it with one of its outcomes. It runs inside the run of its caller |
| A separate process that you wait for | **[Dispatch Workflow](../reference/activities/runtime/dispatch-workflow.md)** with a wait. It starts a separate run |
| A separate process that you do not wait for | **Dispatch Workflow** without a wait, or **[Publish Event](../reference/activities/primitives/publish-event.md)** |
| Choose the variant of one part | A **[Switch](../reference/activities/control-flow/switch.md)** with one variant per case |
| A contract that does not change by surprise | A published workflow keeps the version of each reusable activity that it uses. The host refuses a breaking change without a new major version |

A reusable activity does not see the variables of its caller. So its inputs and outputs are its full contract.

### Building blocks to ask for

If the toolbox does not have these parts, [ask for them](ask-for-a-building-block.md).

| Ask for | Say in your request | Kind |
|---|---|---|
| A request to a process outside Elsa | The contract: request, answers, and who agrees on a change | [Integration activity](building-blocks.md#integration-activity) |
| The products or variants as a list | Where the list comes from | [Pick list](building-blocks.md#pick-list) |
| A step that behaves differently per product | Which part differs, and the values that decide it | [Business activity](building-blocks.md#business-activity) |

## Check yourself

- [ ] Every part has a name that the business uses.
- [ ] I can say which reason of the table each split has.
- [ ] The caller reacts to every answer of a part.
- [ ] No two processes are copies that must stay equal.

## How sure are we?

| Advice | Support | Limits |
|---|---|---|
| Do not split only for size | **Measured** | 200 people understood the flat form of two large models best, on paper. We read only the abstract. A research guideline says the opposite: split above 50 elements, because large models have more errors |
| Look at a diagram above about 50 elements | **Our choice** | It is based on a measurement: more than half of the models with 48 or more elements had an error |
| When to use which form | **Our choice** | It is close to the advice of several experts |
| A contract between owners | **Established practice** | |
| A version number alone is not enough | **Measured** | Of 2,487 web interfaces with breaking changes, at most 517 always signalled them correctly |
| One process for variants | **Our choice** | No study compares it with copies. Combined models also become complex |

## Sources

- O. Turetken and others, [The influence of collapsed sub-processes and groups](https://doi.org/10.1007/s12599-019-00577-4), 2020 (research, abstract)
- J. Mendling, H. Reijers and W. van der Aalst, [Seven Process Modeling Guidelines](https://www.vdaalst.com/publications/p574.pdf) (research)
- J. Mendling and others, [Understanding the occurrence of errors in process models](https://www.vdaalst.com/publications/p422.pdf), 2007 (research)
- M. La Rosa and others, [Business process variability modeling: a survey](https://kodu.ut.ee/~dumas/pubs/VariabilitySurvey.pdf), 2017 (research)
- S. Serbout and C. Pautasso, [How many web APIs evolve following semantic versioning?](https://design.inf.usi.ch/sites/default/files/biblio/apiace-icwe2024.pdf), 2024 (research)
- Camunda, [Building flexibility into BPMN models](https://docs.camunda.io/docs/components/best-practices/modeling/building-flexibility-into-bpmn-models/) (supplier)
