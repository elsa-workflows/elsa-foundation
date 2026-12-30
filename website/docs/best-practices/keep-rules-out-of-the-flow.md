# Keep decision rules out of the flow

> **In one sentence:** show the question and its answers in the diagram, and keep the rules behind the answer in one readable place.

## The problem

A library decides how long a member can keep an item. The diagram has five decisions in a row: member type, item type, reservations, open fines, holiday period. Each new rule changes the process. The librarian who owns the rules cannot read them.

The quick solution is a piece of code. Then the diagram is small, but nobody can see the rules at all.

## What to do

Split the decision in two parts. The **route** is what happens after each answer. The **rules** are how you get the answer.

```mermaid
flowchart LR
    A([Item requested]) --> B[Decide loan]
    B -->|Loan allowed| C[Lend item]
    B -->|Reserved by other member| D[Offer reservation]
    B -->|No rule matches| E[Librarian decides]
    E -->|Loan allowed| C
    E -->|Refused| F[Explain refusal]
```

The diagram asks one question. The rules are in a table that the librarian owns:

| Member | Item | Reserved | Answer | Days |
|---|---|---|---|---|
| Any | Any | Yes | Reserved by other member | – |
| Adult | Book | No | Loan allowed | 21 |
| Child | Book | No | Loan allowed | 28 |
| Any | Film | No | Loan allowed | 7 |

- Keep in the diagram only what changes the work: another step, another person or another end.
- Name the decision in the diagram and the table in the same way. The reader must be able to go from one to the other.
- Prefer a table in which exactly one row matches. Then gaps and overlaps are visible.
- Decide what happens when no row matches. A person is a good answer.
- Keep the answer, the reasons and the version of the rules. Somebody will ask.
- Make sure that the process has all facts before it asks the question.

**An invalid request is also an answer.** Check a request at the start. Tell the sender everything that is wrong at once. This is a refusal, not a failure.

## When to use this

Use it when a decision has several facts, when several processes share it, or when it changes more often than the process.

Do not use it for one simple condition. "Is the amount above 1,000?" is clearer in the diagram than in a table with two rows.

## Common mistakes

| Mistake | What happens | Do this |
|---|---|---|
| Rules in a piece of code | One line can switch off a rule, and nobody sees it | Put them where the owner can read them |
| A table that depends on the order of its rows, without saying so | A new row changes other answers | Let one row match, or state the order |
| The same rule in the diagram and in the table | The two become different | Keep each rule in one place |
| A decision that also does work, such as sending a letter | You cannot test the rule alone | Let the decision only answer |

## Model it in Elsa 4

| Part of the pattern | Elsa 4 |
|---|---|
| A simple condition | **[If](../reference/activities/control-flow/if.md)** or **[Switch](../reference/activities/control-flow/switch.md)** |
| The rules | A decision table, with versions and saved test cases |
| The question in the diagram | **[Evaluate Decision](../reference/activities/decisions/evaluate-decision.md)**. It gives the answer and the rules that produced it. The outcome **NoMatch** is the path for "no rule matches". The outcome **Refused** is not a business answer: the table could not be evaluated. Connect it to **[Fault](../reference/activities/primitives/fault.md)** |

The default host limits **Evaluate Decision** today. The three cases below are designed, but do not work. *Not yet run by the default host.*

- The run starts on an event, a schedule, an HTTP endpoint or a dispatch.
- An input of the decision comes from a variable or from the result of a step.
- The step is in a reusable activity, and an input is not a fixed value.

The host refuses the last two when you publish. In the first case you can publish, but the step faults when it runs.

**Until then:** the step works when a signed-in user with the right permission starts the run through the runtime API. One input of the workflow holds all facts for the decision. For other processes, ask for a [decision activity](building-blocks.md#decision-activity).

### Building blocks to ask for

If the toolbox does not have these parts, [ask for them](ask-for-a-building-block.md).

| Ask for | Say in your request | Kind |
|---|---|---|
| A decision that the decision table cannot make today | Each answer, the reasons and the version of the rules | [Decision activity](building-blocks.md#decision-activity) |
| A step that checks a request | All findings at once, as a list that you can send back | [Business activity](building-blocks.md#business-activity) |
| A step that collects the facts for the decision | Which facts, and what to do if one is missing | [Integration activity](building-blocks.md#integration-activity) |

## Check yourself

- [ ] The owner of the rules can read them without help.
- [ ] From the decision in the diagram, a reader can find the rules.
- [ ] There is a path for "no rule matches".
- [ ] The answer is stored with its reasons and the version of the rules.

## How sure are we?

| Advice | Support | Limits |
|---|---|---|
| Keep the rules apart from the route | **Established practice** | We found no experiment that compares a table with decisions in the diagram |
| Link the decision to its rules | **Measured** | In an experiment with eye tracking, readers did better with linked rules than with separate ones. We read only the abstract |
| One matching row per situation | **Defined** | The DMN standard advises against tables that depend on order. A supplier accepts them if you test them well |
| A person decides when no rule matches | **Our choice** | |

## Sources

- OMG, [DMN 1.5](https://www.omg.org/spec/DMN/1.5/PDF) (standard)
- W. Wang and others, [Business process and rule integration approaches](https://eld.bl.uk/catalog/100147413683_0x000001), 2022 (research, abstract)
- Camunda, [Choosing the DMN hit policy](https://docs.camunda.io/docs/components/best-practices/modeling/choosing-the-dmn-hit-policy/) (supplier)
