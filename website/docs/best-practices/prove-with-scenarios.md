# Prove the model with scenarios

> **In one sentence:** tell real cases aloud with the people who do the work, and then test every end, every deadline and every failure.

## The problem

Everybody nods at the diagram of a bicycle insurance. The first unusual case gets stuck: the bicycle returns after the insurer paid. Nobody asked for that case, because nobody told one.

## What to do

**Before you build, tell cases.** Take five real cases from last month. Choose difficult ones. Let the people who do the work follow the diagram with a finger.

| Case | Expected end |
|---|---|
| Stolen, receipt present | Paid |
| Stolen, no lock | Refused |
| No receipt after 30 days | Expired |
| The bicycle returns after the payment | Money claimed back |
| The bank refuses the account number | Paid, after a correction |

**Then check three properties:**

1. Every case can always reach an end.
2. When a case ends, no work stays open.
3. Every step can be reached by some case.

**After you build, test every path.**

```mermaid
flowchart LR
    A[Every named end] --> B[Every deadline]
    B --> C[Every exception and undo]
    C --> D[The difficult moments]
```

The difficult moments cause most surprises:

- The same message comes twice.
- The answer comes before you listen, or after the deadline.
- A system does not answer.
- A step fails after the previous one changed something.

**Look at the result, not only at the steps.** Did the customer get one payment? A test that checks only which steps ran breaks at each small change.

Put most effort where a mistake is expensive or hard to undo.

## When to use this

Use it before the first real case, and after every change.

A small internal process needs fewer cases. It still needs one for each end.

## Common mistakes

| Mistake | What happens | Do this |
|---|---|---|
| Only the good path is tested | The first refusal fails in front of a customer | One case per named end |
| The author invents the cases | The cases fit the diagram | Use real cases, chosen by others |
| Approval by e-mail | Nobody read the diagram | Ask each approver to tell one case |
| A deadline that nobody tested | It works for the first time after 30 days | Test it with a short time |

## Model it in Elsa 4

| Part of the pattern | Elsa 4 |
|---|---|
| Try a draft | **Test Run** in the designer. The timeline shows which steps ran |
| Try one part | **Test Run** of a reusable activity |
| Try the rules | The saved test cases of a decision table |
| Test a deadline | A copy of the reusable activity in the test environment, with a short fixed duration in **[Delay](../reference/activities/scheduling/delay.md)** |

A Test Run is a real run. It calls the systems that your environment points to. So use an environment with test systems.

Two things differ from a normal run. A **Dispatch Workflow** must wait, and a workflow with a user task does not work. Publish that workflow in the test environment, and complete the task there.

Elsa 4 does not repeat your cases after a change, and does not show which paths nobody tested. The platform team can automate that. See [Test a workflow](../solution/test-and-mock.md).

### Building blocks to ask for

If the toolbox does not have these parts, [ask for them](ask-for-a-building-block.md).

| Ask for | Say in your request | Kind |
|---|---|---|
| A test system, or a step that gives test answers | Each answer, a failure, a late answer and a repeat | [Integration activity](building-blocks.md#integration-activity) |
| Tests that repeat after each change | Your cases with their expected end. See [Test a workflow](../solution/test-and-mock.md) | Work of the platform team, not a building block |

## Check yourself

- [ ] People who do the work told at least five real cases.
- [ ] Each named end has a case.
- [ ] Each deadline ran at least once.
- [ ] I tested a repeated message and a missing answer.
- [ ] The tests look at letters, payments and records.

## How sure are we?

| Advice | Support | Limits |
|---|---|---|
| The three properties | **Defined** | They show that no case gets stuck. They do not show that the rules or the content are right |
| Test the reactions to failures | **Measured** | A small test could reproduce 77% of 198 failures in five data systems. These were not business processes |
| Test each path and its effects | **Established practice** | |
| Tell cases aloud | **Our choice** | |

## Sources

- D. Yuan and others, [Simple testing can prevent most critical failures](https://www.eecg.utoronto.ca/~stumm/Papers/Yuan-OSDI-14.pdf), 2014 (research)
- T. Kräuter and others, [Instantaneous, comprehensible, and fixable soundness checking](https://arxiv.org/pdf/2407.03965), 2024 (research)
- Camunda, [Testing process definitions](https://docs.camunda.io/docs/components/best-practices/development/testing-process-definitions/) (supplier)
