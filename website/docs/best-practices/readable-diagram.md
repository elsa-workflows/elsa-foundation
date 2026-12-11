# Draw a diagram people can read

## Problem

A claims handler is asked to check the diagram of "Handle a claim". It has 160 boxes. Many are called "Set variable" or "Run script 4". The arrows cross. The handler cannot say whether the diagram is right, so nobody who knows the business reviews it.

The quick way draws every technical step as a box: moving a value, joining two paths, preparing a call, reporting an error. Each box is small and correct. Together they bury the few business steps, and the diagram is only read by the person who drew it.

## What you get without doing anything

- Every step and every block has a name that you set. The toolbox name is only the starting value.
- Outcomes are named, so branches can carry the business answers.
- **Extract block…** and **Promote to reusable activity…** group steps under a business name. The run still shows the block and the steps inside it.
- Folders and tags give the diagrams of one process a common home.

What is *not* done for you: the engine does not check names, size or depth. A diagram with 160 boxes called "Run script" publishes and runs.

## Practice

**Every box is a business step with a name the business uses, the main path runs straight in one direction, and one diagram is small enough to take in at once.**

For example, in an insurance company:

```mermaid
flowchart LR
    S([Claim received]) --> A[Register claim]
    A --> B{Claim covered?}
    B -->|Yes| C[Determine payment]
    C --> D[Pay claimant]
    D --> E([Claim paid])
    B -->|No| F[Inform claimant]
    F --> G([Claim rejected])
```

| Aspect | Aim for | Stop and split at |
|---|---|---|
| Boxes in one diagram, decisions included | 7 to 15 | 50 |
| Outgoing branches of one decision | 2 to 4 | 7; use a decision table |
| Blocks inside blocks in one diagram | 1 | 2 |
| Reusable activities that use reusable activities, counted from the top diagram | 2 | 3 |
| Boxes that only move data | 0 | 0 |

## Why

- **A diagram is reviewed by the people who know the business.** If they cannot read it, nobody checks that it is the procedure.
- **Names carry the meaning.** "Run script 4" says how. "Determine payment" says what. Only the second can be checked against the procedure.
- **A straight main path shows the normal case at a glance.** Exceptions to the side show what can go wrong without hiding the main line.
- **Size limits attention.** Beyond about 50 boxes nobody takes a diagram in at once. Deep nesting hides where a step really is.
- **Boxes that only move data add nothing for the business.** They belong inside the activity that needs the value.

## Rules

1. **Name a step as a verb and an object**, for example "Register claim" or "Determine payment". Not "Claim", not "Script", not the name of a system.
2. **Name a decision as a question and its branches as the answers.** See [Make a business decision](decide.md).
3. **One clear start, and every end named after its business result**, for example "Claim paid" or "Claim rejected". Not "End" and not "Done".
4. **The main path is a straight line in the reading direction.** Exceptions and rejections leave it to the side.
5. **A diagram has at most about 50 boxes, and far fewer is better.** Beyond that, split it into sub-processes that each mean something to the business. See [Build a process from sub-processes](compose.md).
6. **One thing has one name.** If the business says "claim", no step says "case", "file" or "request" for the same thing. The same step has the same name in every diagram.
7. **Outcomes you create carry business names.** An outcome of an activity or a [reusable activity](../glossary.md#reusable-activity) that you build or draw is a business answer, such as "Found" or "Approved". Built-in activities keep their own outcome names.

## In the workflow

1. Write the procedure as the business tells it, as a numbered list of steps. This list is the main path. Count the steps.
2. Draw the main path first, as one line from left to right or from top to bottom. Choose one direction and keep it in every diagram of the process.
3. Give every step a name of your own. Do not keep the name the toolbox gave it.
4. Add the decisions. Name each as a question. Name each branch as an answer: "Yes" and "No", or "Accepted", "Rejected" and "To be assessed".
5. Add the paths for rejections and exceptions below or beside the main path. An arrow goes back only where the procedure repeats, such as "Request information" returning to the assessment.
6. End each path at its own named result. In a reusable activity, end each path with **Complete** and the outcome for that path. Two paths that mean different things to the business do not share an end.
7. Remove every box that only moves data. Bind the value where it is used, or ask for an activity that returns what the next step needs. See [Map data between shapes](transform-data.md) and [Keep process context through the steps](carry-context.md).
8. Count the boxes and compare with the limits in the table. When a part is over a limit, select the steps that belong to one business step and use **Extract block…** to group them under a name. When the same part is needed in another process, use **Promote to reusable activity…**.
9. Use one word for one thing, across all diagrams of the process.
10. Let the check in the pipeline test what needs no knowledge of the business. It reads a definition and finds:
    - a step whose name is the name of its activity type;
    - two steps in one diagram with the same name, unless they are the same step on two paths;
    - an **If** or **Switch** whose name does not end with a question mark;
    - a branch named "True", "False", "Default" or a bare number or code;
    - an end, or an outcome of an activity or reusable activity you build or draw, named "Done", "End", "OK", "Fail" or "Error";
    - a diagram with more than one start. A workflow with several ways in uses standalone triggers; see [Offer a process over HTTP](expose-http-api.md);
    - a diagram with more than 50 boxes;
    - a share of steps that only set a variable or run a script above the number your organisation agreed, for example one in ten;
    - a chain of reusable activities under a workflow deeper than three;
    - a name that contains the name of a system, a table or a technical type.

## Building blocks

| Building block | Kind | You need it when |
|---|---|---|
| Activities with a business display name and a short description | Activity | Boxes carry the name of their activity type, with or without a number |
| Activities that return a result in the shape the next step needs, and connector activities that do their own lookup, token and mapping | Connector activity | The same three boxes stand in front of every call to a system, or more than one box in ten sets a variable or runs a script |
| Activities with declared outcomes that carry business names | Activity | Branches are named after status codes because the activity returns a code |
| A check that runs the diagram checks of step 10 over the exported definitions, in the delivery pipeline | Check in the pipeline | Diagrams grow past the limit and nobody notices until a review |
| A short list of agreed terms and step names for the domain, kept with the process's folder | Agreement | The same step has three different names in three diagrams |

## Elsa 4 capabilities used

- **[Flowchart](../reference/activities/flowchart/flowchart.md)**: steps and connections, with decisions as **If** and **Switch**.
- **Step names**: every step and every block has a name the workflow engineer sets.
- **Outcomes** and **Complete**: named ends of a reusable activity, checked when it is published.
- **Named blocks**: **Create Flowchart block**, **Extract block…**, **Open**, **Ungroup…** and **Promote to reusable activity…** group steps under a business name. A block keeps access to the variables around it, and the run shows the block and the steps inside it.
- **Reusable activities**: a sub-process with its own diagram, name, inputs, outputs and outcomes.
- **Folders and tags**: a home per process, so the diagrams of one process are found together.

## Checks

- [ ] Every step is named as a verb and an object, in the words of the business.
- [ ] No step carries the name of its activity type.
- [ ] Every decision is named as a question.
- [ ] Every branch of a decision is named as an answer.
- [ ] The diagram has one start.
- [ ] Every end is named after a business result.
- [ ] No outcome of an activity or reusable activity you build or draw is named "Done", "End", "OK", "Fail" or "Error".
- [ ] The main path can be followed in one direction without turning back.
- [ ] The diagram has at most 50 boxes.
- [ ] The workflow's description gives a reason when the diagram has more than 15 boxes.
- [ ] No box only moves data.
- [ ] Blocks are at most two deep.
- [ ] Reusable activities are at most three deep.
- [ ] No reusable activity contains only one step.
- [ ] One thing has one name across the diagrams of the process.
- [ ] The workflow's description names the domain expert who read the diagram and confirmed that it is the procedure.
