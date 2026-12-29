# Make a business decision

## Problem

A process has points where the business decides. For example: is this change allowed, is the application accepted, which documents go with the offer, must a second person approve.

A decision has two parts. The **routing** is what happens after each answer. The **criteria** are how the business gets the answer. A domain expert must be able to read both and to find the criteria without help.

The quick way puts the routing in the diagram and the criteria in a script, a service or a database procedure. The diagram then shows that the business decides something, but hides what. One line in a script can disable a rule without a change to the diagram. Two workflows can give different answers to the same question.

## What Elsa 4 does for you

- **If** and **Switch** for paths that depend on a value that is already known.
- [Decision tables](../glossary.md#decision-table): named, with typed inputs and outputs, ordered rules, hit policies, saved test cases and published versions that do not change.
- In a run that a signed-in user starts through the runtime API, and in a Test Run, **Evaluate Decision** returns the result, the rules that produced it and a content hash, with the outcomes **Done**, **NoMatch** and **Refused**. In a run that starts another way, the step faults.
- When you publish the workflow, the host pins the version of the decision table that you selected on the step.

Elsa does not do this for you: the result carries no version number. To explain a decision later, record the version that you selected on the step.

## Practice

**The diagram shows the question and the answers. The criteria are in one place that a domain expert can open from the diagram.**

For example, in an insurance company:

```mermaid
flowchart LR
    A[Determine approval requirement] -->|None| B[Issue policy]
    A -->|One approver| C[Request approval]
    A -->|Two approvers| D[Request first approval]
```

| The decision | Use | The criteria are |
|---|---|---|
| Reads one value that is already known and has a few fixed answers | **If** or **Switch**, with a question as its label | The conditions on the paths, visible in the diagram |
| Combines several inputs by rules that a domain expert owns and changes | A **decision table**, evaluated with **Evaluate Decision** | The table, with one row per rule |
| Needs a calculation or data that a table cannot hold | A **decision activity** that returns the answer as an outcome | In the system that the activity calls; the activity names that system and the rule set that it used |

## Why

- **The owner of the rules must be able to read them.** The domain expert who owns the criteria cannot review them in a script, a service or a database procedure.
- **A named answer survives a change of codes.** "Accepted" has the same meaning when the system behind it changes its status numbers.
- **One question answered in one place gives one answer.** If three workflows ask a question with three sets of criteria, the answers become different.
- **A table has versions and test cases.** You publish a change as a new version and test it against the saved cases. With the selection "latest", the workflow keeps the table version that was current when you published the workflow. With an exact selection, it keeps that version. See [Keep the contracts a workflow depends on stable](keep-contracts-stable.md).

## Rules

1. **Label a decision as a question** and its paths as the answers: "Change allowed?", "Yes", "No".
2. **Select a path by a named answer, not by a technical value.** "Accepted", not "status equals 8".
3. **Do not put criteria in a script.** A script that returns true or false is a decision that nobody can review.
4. **One decision, one place.** If three workflows ask the same question, the answer is one table or one activity that they use three times.
5. **NoMatch is a business answer.** No rule applied. With the domain expert, decide what that means, and draw it.
6. **Refused is a failure.** Connect it where the business must act on it, at the boundary of the process. Or connect it to a **Fault**, so that the [incident strategy](../glossary.md#incident-strategy) acts on it. Do not draw a repair after it. See [Tell failure from rejection](fail-and-reject.md).
7. **Record the decision with the version you selected.** If someone must explain a decision later, its record holds the result, the rules that produced it and the table version. See [Leave a business audit trail](audit-trail.md).

## In the workflow

**For a simple decision:**

1. Use **If** for two answers. Use **Switch** for more answers. By default, a Switch takes the first matching case. Choose **Match any** only when several paths must run together.
2. Name the step as the question. Name each case as its answer.
3. Keep each condition to one comparison on a named value. If a condition needs more, it is a rule set. Use a table.

**For a rule set:**

1. Create the decision as a table. Name it after the question. Define its inputs and outputs with their types. Add one row per rule.
2. Save test cases with it: representative inputs and the expected result, with the boundary values. Run the test cases before every change.
3. Publish it. A published version does not change.
4. In the workflow, add **Evaluate Decision**. Select the decision and its version. Map the inputs. The host pins the version when you publish the workflow.
5. Connect its outcomes:
   - **Done**: the table reached a result. Select the path by the result with a **Switch**.
   - **NoMatch**: no rule applied. Draw what that means for the business. Do not treat it as a failure by default.
   - **Refused**: the table could not give an answer for these inputs. For example, its rules contradict each other, or the evaluation went over its budget. Connect it to the path where the business acts on a failure, such as "Could not be handled". Or connect it to a **Fault** with a code and a category.
6. A permission problem makes the step [fault](../glossary.md#fault). Inputs that the step cannot read as the typed values of the decision also make it fault. That is not Refused. The incident strategy of the workflow acts on it.
7. If someone must explain the decision later, record the result and the rules that produced it. Also record the decision table with the version that you selected on the step. The result itself has no version number.

**For a decision made elsewhere:**

1. Use the decision activity that asks the other system. Its outcomes are the answers.
2. Connect each outcome to its business path.

## Building blocks

| Building block | Kind | You need it when |
|---|---|---|
| Decisions enabled in the host | Host setting | Rules are in scripts or settings. Or a person changes a rule with an edit of a workflow |
| Access to the decision tables for the domain experts who own them | Permission | A domain expert asks the workflow engineer what the rule is |
| A decision activity per decision that a table cannot hold, with the answers as declared outcomes | Decision activity | An activity returns a numeric status, and every workflow that uses it has the same Switch on the same numbers |
| The reasons and the rule set version in the result of a decision activity | Decision activity | A service decides and the workflow receives only yes or no |
| Activities whose typed results hold the facts that decisions need | Activity | A script or a mapping produces a flag, and a decision in the diagram reads only that flag |
| Import of existing tables in DMN | Host setting | The business already keeps its rules as DMN tables |

When you ask for a decision activity, give the question and the answers as outcome names. Also give the facts that it needs, and the system and rule set that it uses. Ask for the reasons and the rule set version in its result. See [Extending the toolbox](extending-the-toolbox.md).

## Elsa 4 capabilities used

- **[If](../reference/activities/control-flow/if.md)** and **[Switch](../reference/activities/control-flow/switch.md)**: paths, with the modes **Match first** and **Match any**.
- **Decisions**: named decision tables with typed inputs and outputs, ordered rules, a hit policy and saved test cases. A published version does not change. DMN import and export cover the supported table profile.
- **[Evaluate Decision](../reference/activities/decisions/evaluate-decision.md)**: returns the result, the rules that produced it and a content hash. Its outcomes are Done, NoMatch and Refused. The host pins the version of the decision table when you publish the workflow.
- **Evaluate Decision on every start**: the step runs in a run that an HTTP Endpoint, an Event, a schedule, a standalone trigger or **Dispatch Workflow** starts. *Not yet run by the default host.*
- **Evaluate Decision inputs from run data**: a decision input that comes from a variable, a step result or an expression. The host takes a literal or an unprotected workflow input. *Not yet run by the default host.*
- **Outcomes**: activities and reusable activities declare them. **[Complete](../reference/activities/runtime/complete.md)** can give a computed outcome.

## Checks

- [ ] Every decision has a question as its label.
- [ ] Every path of a decision has an answer as its label.
- [ ] No condition on a path tests a raw code where a named answer exists.
- [ ] No condition on a path has more than one comparison.
- [ ] No script returns only true or false to feed a decision.
- [ ] Every rule set with more than one input is a decision table or a decision activity.
- [ ] Every decision table has saved test cases.
- [ ] The saved test cases of every decision table include its boundary values.
- [ ] Every Evaluate Decision has its NoMatch outcome connected.
- [ ] Every Evaluate Decision has its Refused outcome connected.
- [ ] No list of case values appears in more than one Switch.
- [ ] Only one place answers each business question.
