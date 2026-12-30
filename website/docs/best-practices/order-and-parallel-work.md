# Choose the order and parallel work

> **In one sentence:** start with the check that rejects most for the least work, and work side by side only if time is worth it.

## The problem

A sports club screens new volunteers. It first orders a police certificate, which costs money and takes three weeks. Then it finds that the volunteer is fifteen years old.

The next version runs all checks at the same time. That is faster, but the club now pays for certificates that nobody needs.

## What to do

**Order.** Some checks can end the case. Put the check first that rejects the most cases for each minute or euro.

| Check | Work | Rejects |
|---|---|---|
| Is the volunteer 18? | 2 minutes | 20 of 100 |
| Interview | 30 minutes | 40 of 100 |

- The quick check first: 100 × 2 + 80 × 30 = 2,600 minutes for 100 cases.
- The interview first: 100 × 30 + 60 × 2 = 3,120 minutes.
- Both at the same time: 3,200 minutes.

Some checks need the result of another check. Then keep that order.

**Side by side.** Run steps in parallel if all of this is true:

- No step needs the result of another one.
- The shorter time is worth the extra work.
- Different people or systems do the work.

```mermaid
flowchart LR
    A[Check age] -->|18 or older| I[Interview]
    A -->|Younger| R([Not accepted])
    I -->|Not suitable| R
    I -->|Suitable| B[Ask for references]
    I -->|Suitable| C[Request certificate]
    B --> D[Compare results]
    C --> D
    D -->|Good| E([Accepted])
    D -->|Not good| R
```

The club accepts that it sometimes pays for a certificate that nobody needs. Three weeks are worth more here.

Then decide how the paths come together:

| You need | The process continues | The other work |
|---|---|---|
| **All** results | when the slowest path is complete | – |
| **The first** result | after the first answer | stop it, or undo it |
| **Enough** results, such as two of three | after the second "yes", or when two are no longer possible | stop it, or ignore it |

- Each path writes its own result. One step after the join combines them.
- If one path can say "no", decide if the others stop at once.
- Work that already happened does not disappear. A cancelled request can still cost money. See [Stay consistent across systems](stay-consistent.md).

## When to use this

Use the order rule for checks that can each end the case. It does not apply when a law or a safety rule fixes the order.

Use parallel work when the case waits for others. It gives nothing if one person does both steps.

## Common mistakes

| Mistake | What happens | Do this |
|---|---|---|
| An expensive check before a free one | Paid work for cases that stop | Compute the order once |
| Two paths write the same value | The last one wins by accident | One result per path |
| A join that waits for a path that never started | The case hangs | Make sure that each expected path runs or is skipped |
| A path per item of a list | The diagram changes with the list | See [Process many items](process-many-items.md) |

## Model it in Elsa 4

| Part of the pattern | Elsa 4 |
|---|---|
| Paths side by side | Several connections from one step in a **[Flowchart](../reference/activities/flowchart/flowchart.md)**, or the named branches of **[Parallel](../reference/activities/control-flow/parallel.md)** |
| Wait for all | The step where the paths come together. It waits for each path that can still arrive |
| Only the paths that this case needs | **[Switch](../reference/activities/control-flow/switch.md)** in the mode that runs every match |
| The first result decides | A reusable activity with a **[Complete](../reference/activities/runtime/complete.md)** on each path. See [Wait with a deadline](wait-with-a-deadline.md) |
| Enough results | The designer has no setting for this. Let the first **Complete** decide, or wait for all |

Studio warns when two paths write the same variable. You can still publish. Treat the warning as an error in the model.

With the incident strategy **Fault**, a failure on one path ends the full run, also the other paths. See [Separate refusals, exceptions and failures](refusals-exceptions-failures.md).

### Building blocks to ask for

If the toolbox does not have these parts, [ask for them](ask-for-a-building-block.md).

| Ask for | Say in your request | Kind |
|---|---|---|
| Calls that run side by side | That they run in the background. A slow call must not hold the other paths | [Integration activity](building-blocks.md#integration-activity) |
| A step that stops requested work | Which paths can make the work unnecessary | [Undo activity](building-blocks.md#undo-activity) |
| A step that changes a total | That the owning system adds the amount. The process does not | [Integration activity](building-blocks.md#integration-activity) |

## Check yourself

- [ ] The cheapest check with the most refusals comes first.
- [ ] No path reads what another path writes.
- [ ] I know what happens to the other paths after a "no".
- [ ] The time that we win is worth the extra work.

## How sure are we?

| Advice | Support | Limits |
|---|---|---|
| The order of checks | **Measured** | Proved for independent checks by the same people, one after the other. It lowers the work, not always the waiting time. The author calls it a rule of thumb |
| The slowest path decides the total time | **Measured** | Arithmetic |
| One result per path | **Established practice** | |
| When to run side by side | **Our choice** | We found no controlled study of office processes |

## Sources

- W. van der Aalst, [Re-engineering knock-out processes](https://www.vdaalst.com/publications/p119.pdf), 2001 (research)
- H. Garcia-Molina and K. Salem, [Sagas](https://www.cs.princeton.edu/techreports/1987/070.pdf), 1987, on parallel work (original paper)
- Camunda, [Writing good workers](https://docs.camunda.io/docs/components/best-practices/development/writing-good-workers/) (supplier)
