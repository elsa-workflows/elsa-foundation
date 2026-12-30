# Decide what goes first and what happens together

> **In one sentence:** do the quick check that stops many cases first, and do slow checks together only if the shorter wait is worth it.

## The problem

An animal shelter finds new homes for dogs. Each application is one **case**: one piece of work that the process carries out. The shelter does three checks, and one "no" ends the application.

First, a volunteer visits the home. This takes two hours. Then the shelter reads the rental contract, which takes ten minutes. Half of the contracts do not allow a dog. All those visits were for nothing.

So the shelter starts all checks on the first day. The answer comes sooner, but the volunteers still make the same useless visits.

## What to do

The numbers on this page are invented, to show how you calculate.

### Step 1: put the checks in order

Write down two numbers for each check: how much work it is, and how many cases it stops. Use your last cases, or estimate.

Then divide the work for 10 cases by the number of cases that stop. This is the work for one "no". **The lowest number goes first.**

| Check | Work for one case | Stops | Work for one "no" | Place |
|---|---|---|---|---|
| Rental contract: is a dog allowed? | 10 minutes | 5 of 10 | 100 ÷ 5 = 20 minutes | 1 |
| Vet: did the applicant care well for earlier pets? | 10 minutes | 2 of 10 | 100 ÷ 2 = 50 minutes | 2 |
| Home visit: is the home safe? | 120 minutes | 2 of 10 | 1,200 ÷ 2 = 600 minutes | 3 |

If a check costs money, count euros in place of minutes. Use the same unit for all checks.

### Step 2: decide what happens together

Until now we counted **work**. The applicant feels the **waiting time**. The shelter reads the contract on the same day. A visit happens after 7 days, and the vet answers after 10 days.

| Choice | Longest wait | Work for 10 applications |
|---|---|---|
| One after the other | 10 + 7 = 17 days | 10 contracts, 5 vets, 4 visits: 630 minutes |
| **Contract first, then vet and visit together** | 10 days | 10 contracts, 5 vets, 5 visits: 750 minutes |
| Everything together | 10 days | 10 contracts, 10 vets, 10 visits: 1,400 minutes |

The second choice saves 7 days and costs one extra visit. The third choice adds much work, and it is not faster. So the quick check stays in front, and the slow checks happen together.

```mermaid
flowchart LR
    A[Read rental contract] -->|Dog not allowed| R([Application refused])
    A -->|Dog allowed| W
    subgraph W[Check the applicant]
        direction TB
        V[Visit home<br/>7 days]
        D[Ask vet<br/>10 days]
    end
    W -->|Both say yes| E([Application approved])
    W -->|One says no| R
```

Do steps together only if all of this is true:

- No step needs the result of another one.
- Different people or systems do the work, and they have time for the extra cases.
- The steps take about the same time. Otherwise, you win little.
- Most cases pass these steps.
- The shorter wait is worth the extra work.

### Step 3: decide when the process continues

| You need | Example | The process continues |
|---|---|---|
| **All** results | The vet and the visit must both say yes | after the slowest one |
| **The first** result | You ask three volunteers for a visit. One is enough | after the first yes |
| **Enough** results | Two of three board members must agree | after the second yes, or when two are no longer possible |

Then decide what happens to the work that is still open. The visit shows on day 7 that the home is not safe. The answer of the vet cannot change that. So the shelter refuses at once, and tells the vet that the answer is not needed. Work that already happened can still cost money. See [Stay consistent across systems](stay-consistent.md).

Let each check write **its own result**. If the vet and the visit both write in one field, the last one wins. Then a "yes" can replace a "no".

## When to use this

Use it for checks that can each end the case, and for steps that wait for others. Doing steps together gives nothing if one person does both.

The calculation is correct only if the checks do not depend on each other. Do not change the order in these situations:

- A law or a safety rule fixes the order.
- A check needs the result of another check.
- The applicant must hear all reasons at once. Then do all checks, also after a "no".

## Common mistakes

| Mistake | What happens | Do this |
|---|---|---|
| The most work comes first | You work for cases that stop | Calculate the work for one "no" |
| Everything happens together, "because it is faster" | More work, and often no shorter wait | Keep the quick check in front |
| Two paths write the same value | The last one wins by accident | Give each path its own result |
| The process waits for a check that never started | The case stays open for ever | Make sure that each expected check runs or is skipped |

For one path per item of a list, see [Process many items](process-many-items.md).

## Model it in Elsa 4

| Part of the pattern | Elsa 4 |
|---|---|
| Paths side by side | Several connections from one step in a **[Flowchart](../reference/activities/flowchart/flowchart.md)**, or the named branches of **[Parallel](../reference/activities/control-flow/parallel.md)** |
| Wait for all | The step where the paths come together. It waits for each path that can still arrive |
| Only the paths that this case needs | **[Switch](../reference/activities/control-flow/switch.md)** in the mode that runs every match |
| The first result decides, or a "no" stops the rest | A reusable activity with a **[Complete](../reference/activities/runtime/complete.md)** on each path. See [Wait with a deadline](wait-with-a-deadline.md#model-it-in-elsa-4) |
| Enough results | The designer has no setting for this. Wait for all results, or change the rule so that the first result decides |

For the shelter, the reusable activity "Check the applicant" has two outcomes, "Approved" and "Refused":

```mermaid
flowchart LR
    P[Parallel] --> V[Visit home] -->|No| C1[Complete: Refused]
    P --> D[Ask vet] -->|No| C2[Complete: Refused]
    P -->|Done: both said yes| C3[Complete: Approved]
```

Each "no" has its own **Complete**. Do not connect both to the same step, because that step waits for both paths.

Studio warns when two paths write the same variable. You can still publish. Treat the warning as an error in the model.

With the incident strategy **Fault**, a failure on one path ends the full run, also the other paths. So a check that failed does not end as "Approved". See [Separate refusals, exceptions and failures](refusals-exceptions-failures.md).

### Building blocks to ask for

If the toolbox does not have these parts, [ask for them](ask-for-a-building-block.md).

| Ask for | Say in your request | Kind |
|---|---|---|
| Calls that run side by side | That they run in the background. A slow call must not hold the other paths | [Integration activity](building-blocks.md#integration-activity) |
| A step that stops requested work | Which paths can make the work unnecessary | [Undo activity](building-blocks.md#undo-activity) |
| A step that changes a total | That the owning system adds the amount. The process does not | [Integration activity](building-blocks.md#integration-activity) |

## Check yourself

- [ ] I know the work and the number of stopped cases for each check, and the lowest work for one "no" goes first.
- [ ] For steps that happen together, I can say how many days we save and how much extra work we do.
- [ ] No path reads or changes what another path writes.
- [ ] I know what happens to the other paths after a "no".

## How sure are we?

| Advice | Support | Limits |
|---|---|---|
| The order of checks | **Measured** | Proved for independent checks by the same people, one after the other. It lowers the work, not always the waiting time. The author calls it a rule of thumb |
| Checks together cost more work than checks in order | **Measured** | Proved for two checks that can each stop the case, if the second check still runs after a "no" |
| The slowest path decides the total time | **Measured** | Arithmetic |
| When to do steps together | **Defined** | The same author argues most of these conditions, without a proof. We found no controlled study of office processes |
| One result per path | **Established practice** | |
| Refuse at the first "no" | **Our choice** | The applicant hears only one reason |

## Sources

- W. van der Aalst, [Re-engineering knock-out processes](https://www.vdaalst.com/publications/p119.pdf), 2001 (research)
- H. Garcia-Molina and K. Salem, [Sagas](https://www.cs.princeton.edu/techreports/1987/070.pdf), 1987, on parallel work (original paper)
- Camunda, [Writing good workers](https://docs.camunda.io/docs/components/best-practices/development/writing-good-workers/) (supplier)
