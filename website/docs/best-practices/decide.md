---
id: decide
title: Make a business decision
principles: [routing-and-criteria-together, diagram-is-the-procedure, vary-by-data]
capabilities: [if, switch, decisions, evaluate-decision, outcomes, complete]
evidence: field
---

# Make a business decision

## Problem

A process has points where the business decides: is this change allowed, is the application accepted, which documents go with the offer, does a second person have to approve.

A decision has two parts. The **routing** is what happens after each answer. The **criteria** are how the answer is reached. A domain expert must be able to read both and to find the criteria without help. When the routing is in the diagram and the criteria are in a script, a service or a database procedure, the diagram shows that something is decided and hides what.

## Practice

**The diagram shows the question and the answers. The criteria live in one place that a domain expert can open from the diagram.**

```mermaid
flowchart LR
    A[Determine approval requirement] -->|None| B[Issue policy]
    A -->|One approver| C[Request approval]
    A -->|Two approvers| D[Request first approval]
```

"Determine approval requirement" evaluates a decision table. The table has its own name, its own versions and its own test cases. A domain expert opens it in Decisions, under the name the activity shows.

Choose the form by what the decision needs:

| The decision | Use | The criteria are |
|---|---|---|
| Reads one value that is already known and has a few fixed answers | **If** or **Switch**, labelled as a question | The conditions on the branches, visible in the diagram |
| Combines several inputs by rules a domain expert owns and changes | A **decision table**, evaluated with **Evaluate Decision** | The table, with one row per rule |
| Needs a calculation or data that a table cannot hold | An **activity** that returns the answer as an outcome | In the system the activity calls; the activity names that system and the rule set it used |

Four rules follow:

1. **Label a decision as a question** and its branches as the answers: "Change allowed?", "Yes", "No".
2. **Branch on a named answer, not on a technical value.** "Accepted", not "status equals 8".
3. **Do not put criteria in a script.** A script that returns true or false is a decision nobody can review.
4. **One decision, one place.** If the same question is asked in three workflows, it is one table or one activity used three times.

## In the workflow

**For a simple branch:**

1. Use **If** for two answers and **Switch** for more. A Switch takes the first matching case by default; choose "match any" only when several paths must run together.
2. Name the activity as the question and each case as its answer.
3. Keep each condition to one comparison on a named value. If it needs more, it is a rule set: use a table.

**For a rule set:**

1. Create the decision as a table: name it after the question, define its inputs and outputs with their types, and add one row per rule.
2. Save test cases with it: representative inputs and the expected result, including the boundary values. Run them before every change.
3. Publish it. A published version does not change.
4. In the workflow, add **Evaluate Decision**, select the decision and its version, and map the inputs.
5. Connect its outcomes:
   - **Done**: a result was reached. Branch on the result with a Switch.
   - **NoMatch**: no rule applied. Decide what that means for the business and draw it. Do not treat it as a failure by default.
   - **Refused**: the decision could not be evaluated. An input was missing or of the wrong type, the rules of the table contradict each other for these inputs, or the evaluation exceeded its budget.
6. Keep the list of rules that produced the result with the business record when the decision must be explained later. Evaluate Decision returns them with the result.

**For a decision made elsewhere:**

1. Use the activity that asks the other system. Its outcomes are the answers.
2. Connect each outcome to its business path.

## Provided by the .NET engineer

| What | Why |
|---|---|
| The Decisions module enabled in the host, with access for the domain experts who own the tables | So rules are edited by the people who own them |
| Activities for decisions that a table cannot hold, with the answers as declared outcomes | So a calculation engine or rules service shows up in the diagram as a question with answers |
| For such an activity: the reason and the rule set version in its result | So the decision can be explained and reproduced |
| Typed inputs for the facts decisions need | So a table column can be bound without a script |
| Import of existing tables, where the business already has them in DMN | So rules are not retyped |

When you build a decision activity, do not return a code that the workflow has to translate. Translate it inside the activity and declare the business names as outcomes.

Signs that something is missing:

- A script or a mapping returns a flag, and a decision in the diagram reads only that flag.
- An activity returns a numeric status and every workflow that uses it has the same switch on the same numbers.
- A domain expert asks an engineer what the rule is.
- A rule is changed by editing a workflow.

## Elsa 4 capabilities used

- **If** and **Switch**, with the modes "match first" and "match any".
- **Decisions**: named decision tables with typed inputs and outputs, ordered rules, hit policies, immutable published versions, saved test cases, and DMN import and export for the supported table profile.
- **Evaluate Decision**: returns the result and the rules responsible for it, with the outcomes Done, NoMatch and Refused.
- **Outcomes** on activities and reusable activities, and **Complete** with a computed outcome.

A decision table holds literal outputs and comparisons on its inputs. It does not call functions, scripts or other systems. A decision that needs those is the third form above.

## Signs it is going wrong

- The diagram shows a branch, and the reason for it is in a script.
- The same list of product names or status numbers is repeated in several switches.
- A condition on a branch is longer than one line.
- Two workflows answer the same business question differently.
- A rule is switched off by a flag that sits in front of it in a script.

## Checks

- [ ] Every decision is labelled as a question and every branch as an answer.
- [ ] No branch condition tests a raw code where a named answer exists.
- [ ] No script returns only true or false to feed a decision.
- [ ] Every rule set with more than one input is a decision table or a decision activity.
- [ ] Every decision table has saved test cases that include its boundary values.
- [ ] Every Evaluate Decision has its NoMatch and Refused outcomes connected.
- [ ] The same business question is answered in one place.
