# Change a process with open cases

> **In one sentence:** decide for every change what happens to open cases, and let them finish on the old version unless you have a reason.

## The problem

A pension fund transfers money between funds. One transfer takes four months. On Monday, a new legal check starts. Three hundred transfers are halfway. Some already passed the point where the new check belongs.

The team publishes the new process. Nobody knows which rules apply to the old cases.

## What to do

Choose for each change, together with the owner:

| Choice | Use it if | Risk |
|---|---|---|
| **Let them finish on the old version** | They end soon, or the customer got the old rules as a promise | The old rules live longer |
| **Close them and start again** | There are few, and a repeat does no harm | Work happens twice |
| **Move them to the new version** | The old rules are not allowed any more, and there are too many to start again | A step is skipped, or runs without its data |

```mermaid
flowchart TD
    A[A change is ready] --> B{May open cases<br/>finish on the old rules?}
    B -->|Yes| C[Let them finish]
    B -->|No| D{Can we start them again<br/>without harm?}
    D -->|Yes| E[Close, and start again]
    D -->|No| F[A person decides per case:<br/>move it, or finish it by hand]
```

"Finish on the old version" is the safe default.

- **Moving is safe only under a condition.** The history of the case must also be possible in the new version. A case that did not reach the changed part always meets it.
- **Decide the same for each shared part.** Which version does an open case use for its rules, its calculations and its letters? Prices often follow the promise. A fraud check often follows today's rules.
- **Is the change compatible?** A new optional field breaks nobody. A field that you remove, a new required field or a new meaning breaks its users. For such a change, let the old and the new form work side by side for a time.
- **Keep the old world alive.** The systems and letters of the old version must work until its last case ends.

**Make long processes shorter.** A contract that renews in two years does not need a case that waits for two years. End the case. Start a new one when it is time. A quiet period is a good place to cut.

## When to use this

Use it for each change to a process that runs longer than the time between two releases.

For a process of seconds, wait until no case is open.

## Common mistakes

| Mistake | What happens | Do this |
|---|---|---|
| Nobody knows how many cases are open | The old version never ends | Count them before the change |
| "Only a small required field" | Old cases do not have it | Make it optional, or give it a value |
| A shared part changes without its users | Open cases break | Ask who uses it, and keep the old form |
| The choice is made after the release | Cases follow a mix of rules | Write the choice in the plan of the change |

## Model it in Elsa 4

| Part of the pattern | Elsa 4 |
|---|---|
| Finish on the old version | The default. A run keeps the published version that it started with |
| Shared sub-processes and rules | A workflow keeps the versions of its reusable activities and decision tables until you publish it again |
| Close and start again | An operator cancels the run, and you start a new one. No undo runs at a cancel. So close the case in the business systems first |
| Move a case | Elsa 4 has no action that moves an open run to another version |
| A separate process | **[Dispatch Workflow](../reference/activities/runtime/dispatch-workflow.md)** keeps the version of a workflow that you pick from the list. A workflow that you choose with an expression runs in its newest version |
| Cut a long process | A schedule or an **[Event](../reference/activities/primitives/event.md)** that starts a new run at the right time |

Some parts are not fixed for an open run: activities built in code, settings, connections and script libraries. The platform team must keep them compatible. See [Keep contracts stable](../solution/keep-contracts-stable.md).

If a rule must always be today's rule, put it in a separate workflow that you choose with an expression. Then an open case uses the newest version.

### Building blocks to ask for

If the toolbox does not have these parts, [ask for them](ask-for-a-building-block.md).

| Ask for | Say in your request | Kind |
|---|---|---|
| A new version next to the old one | What changes, and until when open cases need the old one | [Integration activity](building-blocks.md#integration-activity), and each other step that engineers built |
| A list of open cases per version | What you want to count, and by which age | Work of the platform team, not a building block |

## Check yourself

- [ ] The plan of the change says what happens to open cases.
- [ ] We know how many cases are open, and when the last one ends.
- [ ] For each shared part we know: version of the start, or newest version.
- [ ] The old systems stay available until the last old case ends.

## How sure are we?

| Advice | Support | Limits |
|---|---|---|
| Moving a case can break it, and the condition for a safe move | **Defined** | A formal rule. "Safe" means a correct state, not a legal or fair result |
| Finish on the old version by default | **Established practice** | A new law can forbid it |
| Old and new side by side for a breaking change | **Established practice** | |
| Cut a process at a quiet period | **Our choice** | Camunda suggests it above six months. We found no evidence for a number |

## Sources

- M. Reichert, S. Rinderle and P. Dadam, [A formal framework for workflow type and instance changes](https://www.uni-ulm.de/fileadmin/website_uni_ulm/iui/Ulmer_Informatik_Berichte/2003/UIB_2003-01.pdf), 2003 (research)
- W. van der Aalst, [Exterminating the dynamic change bug](https://www.vdaalst.com/publications/p116.pdf), 2001 (research)
- Camunda, [Versioning process definitions](https://docs.camunda.io/docs/components/best-practices/operations/versioning-process-definitions/) (supplier)
- Microsoft, [Versioning in Durable Functions](https://learn.microsoft.com/en-us/azure/azure-functions/durable-functions/durable-functions-versioning) (supplier)
