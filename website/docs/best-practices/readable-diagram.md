---
id: readable-diagram
title: Draw a diagram people can read
principles: [diagram-is-the-procedure, routing-and-criteria-together, activity-is-a-technical-capability]
capabilities: [flowchart, step-names, if, switch, outcomes, complete, named-blocks, activity-definitions, folders]
evidence: field
---

# Draw a diagram people can read

## Problem

A claims handler is asked to check the diagram of "Handle a claim". It has 160 boxes. Many are called "Set variable" or "Run script 4". The arrows cross. The handler cannot say whether the diagram is right, so nobody who knows the business reviews it.

A diagram that the business cannot read is only read by the person who drew it. In one analysed set of 220 definitions:

- About 65% of the 4,108 steps were not business steps. They moved data, joined paths, reported errors or prepared a call.
- The largest diagram had 169 steps for six business steps.
- The longest chain of definitions that call each other was 12 deep.

## Practice

**Every box is a business step with a name the business uses, the main path runs straight in one direction, and one diagram is small enough to take in at once.**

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

Five rules follow:

1. **Name a step as a verb and an object**: "Register claim", "Determine payment". Not "Claim", not "Script", not the name of a system.
2. **Name a decision as a question and its branches as the answers.** See [Make a business decision](decide.md).
3. **One clear start, and every end named after its business result**: "Claim paid", "Claim rejected". Not "End" and not "Done".
4. **The main path is a straight line in the reading direction.** Exceptions and rejections leave it to the side.
5. **A diagram has at most about 50 boxes, and far fewer is better.** Beyond that, split it into sub-processes that each mean something to the business.

## In the workflow

1. Write the procedure as the business tells it, as a numbered list of steps. This list is the main path. Count the steps.
2. Draw the main path first, as one line from left to right or from top to bottom. Choose one direction and keep it in every diagram of the process.
3. Give every step a name of your own. Do not keep the name the toolbox gave it.
4. Add the decisions. Name each as a question. Name each branch as an answer: "Yes" and "No", or "Accepted", "Rejected" and "To be assessed".
5. Add the paths for rejections and exceptions below or beside the main path. An arrow goes back only where the procedure repeats, such as "Request information" returning to the assessment.
6. End each path at its own named result. In a reusable activity, end each path with **Complete** and the outcome for that path. Two paths that mean different things to the business do not share an end.
7. Remove every box that only moves data. Bind the value where it is used, or ask for an activity that returns what the next step needs. See [Map data between shapes](transform-data.md) and [Keep process context through the steps](carry-context.md).
8. Count the boxes and compare with the limits below. When a part is over a limit, select the steps that belong to one business step and use **Extract block…** to group them under a name. When the same part is needed in another process, use **Promote to reusable activity…**. See [Build a process from sub-processes](compose.md).
9. Use one word for one thing. If the business says "claim", no step says "case", "file" or "request" for the same thing. Use the same name for the same step in every diagram.

Limits to work with:

| Aspect | Aim for | Stop and split at |
|---|---|---|
| Boxes in one diagram, decisions included | 7 to 15 | 50 |
| Outgoing branches of one decision | 2 to 4 | 7; use a decision table |
| Blocks inside blocks in one diagram | 1 | 2 |
| Reusable activities that use reusable activities, counted from the top diagram | 2 | 3 |
| Boxes that only move data | 0 | 0 |

### Checks a tool can apply

A tool can read a definition and test these without knowing the business:

- Every step has a name that differs from the name of its activity type.
- No two steps in one diagram have the same name, unless they are the same step on two paths.
- The name of every **If** and **Switch** ends with a question mark.
- No branch is named "True", "False", "Default" or a bare number or code.
- No outcome and no end is named "Done", "End", "OK", "Fail" or "Error".
- The diagram has one start. A workflow with several ways in uses standalone triggers. See [Offer a process over HTTP](expose-http-api.md).
- The number of boxes in a diagram is at most 50.
- The share of steps that only set a variable or run a script is below an agreed number, for example one in ten.
- The chain of reusable activities under a workflow is at most three deep.
- A name does not contain the name of a system, a table or a technical type.

## Provided by the .NET engineer

| What | Why |
|---|---|
| Activities with a business display name and a short description | So a step reads well before the process engineer renames it |
| Activities that return a result in the shape the next step needs, and connector activities that do their own lookup, token and mapping | So no box is needed to prepare a call or to move a value |
| Activities with declared outcomes that carry business names | So branches are answers and not codes |
| A check that runs the rules of "Checks a tool can apply" over the exported definitions, in the delivery pipeline | So size, names and depth are tested on every change and not only in a review |
| A short list of agreed terms and step names for the domain | So the same thing has the same name in every diagram |

Signs that something is missing:

- More than one box in ten sets a variable or runs a script.
- The same three boxes stand in front of every call to a system.
- Branches are named after status codes because the activity returns a code.
- Diagrams grow past the limit and nobody notices until a review.

## Elsa 4 capabilities used

- **Flowchart**: steps and connections, with decisions as **If** and **Switch**.
- **Step names**: every step and every block has a name the process engineer sets.
- **Outcomes** and **Complete**: named ends of a reusable activity, checked when it is published.
- **Named blocks**: **Create Flowchart block**, **Extract block…**, **Open**, **Ungroup…** and **Promote to reusable activity…** group steps under a business name. A block keeps access to the variables around it, and the run shows the block and the steps inside it.
- **Reusable activities**: a sub-process with its own diagram, name, inputs, outputs and outcomes.
- **Folders and tags**: a home per process, so the diagrams of one process are found together.

## Signs it is going wrong

- A domain expert asks what a box does.
- Boxes carry the name of their activity type, with or without a number.
- A decision is named "Check" or "Switch" and its branches are "True" and "False".
- The diagram does not fit on a screen at a size where the names can be read.
- Arrows cross, or the main path turns back on itself.
- All paths end in one box called "End", so the diagram does not say what the results are.
- A reusable activity contains one step.
- The same step has three different names in three diagrams.

## Checks

- [ ] Every step is named as a verb and an object, in the words of the business.
- [ ] Every decision is named as a question and every branch as an answer.
- [ ] The diagram has one start, and every end is named after a business result.
- [ ] The main path can be followed in one direction without turning back.
- [ ] The diagram has at most 50 boxes, and a reason is recorded when it has more than 15.
- [ ] No box only moves data.
- [ ] Blocks are at most two deep, and reusable activities at most three deep.
- [ ] One thing has one name across the diagrams of the process.
- [ ] A domain expert has read the diagram and confirmed that it is the procedure.
