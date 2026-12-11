# Make a business decision

## Problem

A process has points where the business decides: is this change allowed, is the application accepted, which documents go with the offer, does a second person have to approve.

A decision has two parts. The **routing** is what happens after each answer. The **criteria** are how the answer is reached. A domain expert must be able to read both and to find the criteria without help.

The quick way puts the routing in the diagram and the criteria in a script, a service or a database procedure. The diagram then shows that something is decided and hides what. A rule can be switched off by a line in a script without any change to the diagram, and two workflows can answer the same question differently.

## What you get without doing anything

- **If** and **Switch** for branches on a value that is already known.
- [Decision tables](../glossary.md#decision-table): named, with typed inputs and outputs, ordered rules, hit policies, saved test cases and published versions that do not change.
- **Evaluate Decision** returns the result, the rules that produced it and a content hash, with the outcomes **Done**, **NoMatch** and **Refused**.
- The version of the decision table selected on the step is pinned when the workflow is published.

Not done for you: the result carries no version number. To explain a decision later, record the version you selected on the step.

## Practice

**The diagram shows the question and the answers. The criteria live in one place that a domain expert can open from the diagram.**

For example, in an insurance company:

```mermaid
flowchart LR
    A[Determine approval requirement] -->|None| B[Issue policy]
    A -->|One approver| C[Request approval]
    A -->|Two approvers| D[Request first approval]
```

| The decision | Use | The criteria are |
|---|---|---|
| Reads one value that is already known and has a few fixed answers | **If** or **Switch**, labelled as a question | The conditions on the branches, visible in the diagram |
| Combines several inputs by rules a domain expert owns and changes | A **decision table**, evaluated with **Evaluate Decision** | The table, with one row per rule |
| Needs a calculation or data that a table cannot hold | A **decision activity** that returns the answer as an outcome | In the system the activity calls; the activity names that system and the rule set it used |

## Why

- **The owner of the rules must be able to read them.** Criteria in a script, a service or a database procedure cannot be reviewed by the domain expert who owns them.
- **A named answer survives a change of codes.** "Accepted" means the same thing when the system behind it changes its status numbers.
- **One question answered in one place gives one answer.** A question asked in three workflows with three sets of criteria drifts apart.
- **A table has versions and test cases.** A change is published as a new version, tested against saved cases, and the workflow keeps the version it was published with. See [Keep the contracts a workflow depends on stable](keep-contracts-stable.md).

## Rules

1. **Label a decision as a question** and its branches as the answers: "Change allowed?", "Yes", "No".
2. **Branch on a named answer, not on a technical value.** "Accepted", not "status equals 8".
3. **Do not put criteria in a script.** A script that returns true or false is a decision nobody can review.
4. **One decision, one place.** If the same question is asked in three workflows, it is one table or one activity used three times.
5. **NoMatch is a business answer.** No rule applied. Decide with the domain expert what that means and draw it.
6. **Refused is a failure.** Connect it where the business must act on it, at the boundary of the process, or to a **Fault** so that the [incident strategy](../glossary.md#incident-strategy) handles it. Do not draw a repair after it. See [Tell failure from rejection](fail-and-reject.md).
7. **Record the decision with the version you selected.** When a decision must be explained later, its record holds the result, the rules that produced it and the table version. See [Leave a business audit trail](audit-trail.md).

## In the workflow

**For a simple branch:**

1. Use **If** for two answers and **Switch** for more. A Switch takes the first matching case by default; choose "match any" only when several paths must run together.
2. Name the activity as the question and each case as its answer.
3. Keep each condition to one comparison on a named value. If it needs more, it is a rule set: use a table.

**For a rule set:**

1. Create the decision as a table: name it after the question, define its inputs and outputs with their types, and add one row per rule.
2. Save test cases with it: representative inputs and the expected result, including the boundary values. Run them before every change.
3. Publish it. A published version does not change.
4. In the workflow, add **Evaluate Decision**, select the decision and its version, and map the inputs. The version is pinned when you publish the workflow.
5. Connect its outcomes:
   - **Done**: a result was reached. Branch on the result with a **Switch**.
   - **NoMatch**: no rule applied. Draw what that means for the business. Do not treat it as a failure by default.
   - **Refused**: the table could not give an answer for these inputs, for example because its rules contradict each other or the evaluation exceeded its budget. Connect it to the path where the business acts on a failure, such as "Could not be handled", or to a **Fault** with a code and a category.
6. A permission problem, or inputs that cannot be read as the decision's typed values, make the step [fault](../glossary.md#fault). That is not Refused. The workflow's incident strategy handles it.
7. When the decision must be explained later, record the result, the rules that produced it, and the decision table with the version you selected on the step. The result itself has no version number.

**For a decision made elsewhere:**

1. Use the decision activity that asks the other system. Its outcomes are the answers.
2. Connect each outcome to its business path.

## Building blocks

| Building block | Kind | You need it when |
|---|---|---|
| Decisions enabled in the host | Host setting | Rules live in scripts or settings, or a rule is changed by editing a workflow |
| Access to the decision tables for the domain experts who own them | Permission | A domain expert asks the workflow engineer what the rule is |
| A decision activity per decision that a table cannot hold, with the answers as declared outcomes | Decision activity | An activity returns a numeric status, and every workflow that uses it has the same Switch on the same numbers |
| The reasons and the rule set version in the result of a decision activity | Decision activity | A service decides and the workflow receives only yes or no |
| Activities whose typed results hold the facts that decisions need | Activity | A script or a mapping produces a flag, and a decision in the diagram reads only that flag |
| Import of existing tables in DMN | Host setting | The business already keeps its rules as DMN tables |

When you ask for a decision activity, give the question, the answers as outcome names, the facts it needs, and the system and rule set it uses. Ask for the reasons and the rule set version in its result. See [Extending the toolbox](extending-the-toolbox.md).

## Elsa 4 capabilities used

- **[If](../reference/activities/control-flow/if.md)** and **Switch**: branches, with the modes "match first" and "match any".
- **Decisions**: named decision tables with typed inputs and outputs, ordered rules, hit policies, published versions that do not change, saved test cases, and DMN import and export for the supported table profile.
- **[Evaluate Decision](../reference/activities/runtime/evaluate-decision.md)**: returns the result, the rules that produced it and a content hash, with the outcomes Done, NoMatch and Refused. The decision table version is pinned when the workflow is published.
- **Outcomes**: declared on activities and reusable activities, and **Complete** with a computed outcome.

## Checks

- [ ] Every decision is labelled as a question.
- [ ] Every branch of a decision is labelled as an answer.
- [ ] No branch condition tests a raw code where a named answer exists.
- [ ] No branch condition has more than one comparison.
- [ ] No script returns only true or false to feed a decision.
- [ ] Every rule set with more than one input is a decision table or a decision activity.
- [ ] Every decision table has saved test cases.
- [ ] The saved test cases of every decision table include its boundary values.
- [ ] Every Evaluate Decision has its NoMatch outcome connected.
- [ ] Every Evaluate Decision has its Refused outcome connected.
- [ ] No list of case values occurs in more than one Switch.
- [ ] The same business question is answered in one place.
