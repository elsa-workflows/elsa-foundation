# Draw a diagram people can read

## Problem

A manager asks a claims handler to check the diagram of "Handle a claim". It has 160 steps. Many have the name "Set variable" or "Run script 4". The arrows cross. The handler cannot say if the diagram is correct. So nobody who knows the business reviews it.

The quick way draws a step for every technical action. One step moves a value, one joins two paths, one prepares a call, one reports a failure. Each step is small and correct. Together they hide the few business steps. Only the person who drew the diagram reads it.

## What Elsa 4 does for you

- Every step and every block has a name that you set. The name in the toolbox is only the first value.
- Outcomes have names, so paths can carry the business answers.
- **Extract block…** and **Promote to reusable activity…** group steps under a business name. The run still shows the block and the steps inside it.
- Folders and tags give the diagrams of one process a common home.

What Elsa does *not* do for you: the host does not check names, size or depth. You can publish and run a diagram with 160 steps named "Run script".

## Practice

**Make every step a business step with a name that the business uses. Draw the main path straight in one direction. Keep one diagram small enough to read at one time.**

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
| Steps in one diagram, decisions included | 7 to 15 | 50 |
| Outgoing paths of one decision | 2 to 4 | 7; use a decision table |
| Blocks inside blocks in one diagram | 1 | 2 |
| Reusable activities that use reusable activities, counted from the top diagram | 2 | 3 |
| Steps that only move data | 0 | 0 |

## Why

- **The people who know the business review a diagram.** If they cannot read it, nobody checks that it is the procedure.
- **Names carry the meaning.** "Run script 4" says how. "Determine payment" says what. You can check only the second against the procedure.
- **A straight main path shows the normal case at a glance.** Exceptions to the side show the possible failures, and the main line stays visible.
- **Size limits attention.** Above about 50 steps, nobody can read a diagram at one time. Deep nesting hides the true position of a step.
- **Steps that only move data add nothing for the business.** They belong inside the activity that needs the value.

## Rules

1. **Name a step as a verb and an object**, for example "Register claim" or "Determine payment". Not "Claim", not "Script", not the name of a system.
2. **Name a decision as a question and its paths as the answers.** See [Make a business decision](decide.md).
3. **One clear start, and every end named after its business result**, for example "Claim paid" or "Claim rejected". Not "End" and not "Done".
4. **The main path is a straight line in the reading direction.** Exceptions and rejections leave it to the side.
5. **A diagram has at most about 50 steps, and far fewer is better.** Above that number, split it into sub-processes. Each sub-process must have a meaning for the business. See [Build a process from sub-processes](compose.md).
6. **One thing has one name.** For example, if the business says "claim", no step says "case", "file" or "request" for the same thing. The same step has the same name in every diagram.
7. **Outcomes you create carry business names.** An outcome of an activity or a [reusable activity](../glossary.md#reusable-activity) that you build or draw is a business answer, such as "Found" or "Approved". Built-in activities keep their own outcome names.

## In the workflow

1. Write the procedure as the business tells it, as a numbered list of steps. This list is the main path. Count the steps.
2. Draw the main path first, as one line from left to right or from top to bottom. Choose one direction. Use it in every diagram of the process.
3. Give every step a name of your own. Do not keep the name the toolbox gave it.
4. Add the decisions. Name each as a question. Name each path as an answer: "Yes" and "No", or "Accepted", "Rejected" and "To be assessed".
5. Add the paths for rejections and exceptions below or beside the main path. An arrow goes back only where the procedure repeats, such as from "Request information" back to the assessment.
6. End each path at its own named result. In a reusable activity, end each path with **Complete** and the outcome for that path. Two paths that mean different things to the business do not share an end.
7. Remove every step that only moves data. Bind the value at the step that uses it. Or ask for an activity that returns what the next step needs. See [Map data between shapes](transform-data.md) and [Keep process context through the steps](carry-context.md).
8. Count the steps. Compare the number with the limits in the table. If a part is over a limit, select the steps of one business step. Then use **Extract block…** to group them under a name. If another process needs the same part, use **Promote to reusable activity…**.
9. Use one word for one thing, across all diagrams of the process.
10. Let the check in the pipeline test what needs no knowledge of the business. It reads a definition and finds:
    - a step whose name is the name of its activity type;
    - two steps in one diagram with the same name, unless they are the same step on two paths;
    - an **If** or **Switch** whose name does not end with a question mark;
    - a path named "True", "False", "Default" or a bare number or code;
    - an end, or an outcome of your own activity or reusable activity, named "Done", "End", "OK", "Fail" or "Error";
    - a diagram with more than one start. A workflow with several ways in uses standalone triggers; see [Offer a process over HTTP](expose-http-api.md);
    - a diagram with more than 50 steps;
    - more steps that only set a variable or run a script than your organisation agreed, such as one in ten;
    - a chain of reusable activities under a workflow deeper than three;
    - a name that contains the name of a system, a table or a technical type.

## Building blocks

| Building block | Kind | You need it when |
|---|---|---|
| Activities with a business display name and a short description | Activity | Steps carry the name of their activity type, with or without a number |
| Activities that return a result in the shape the next step needs, and connector activities that do their own lookup, token and mapping | Connector activity | The same three steps come before every call to a system. Or more than one step in ten sets a variable or runs a script |
| Activities with declared outcomes that carry business names | Activity | Paths are named after status codes because the activity returns a code |
| A check that runs the diagram checks of step 10 over the exported definitions, in the delivery pipeline | Check in the pipeline | Diagrams grow past the limit, and nobody sees it before a review |
| A short list of agreed terms and step names for the domain, in the folder of the process | Agreement | The same step has three different names in three diagrams |

## Elsa 4 capabilities used

- **[Flowchart](../reference/activities/flowchart/flowchart.md)**: steps and connections, with decisions as **[If](../reference/activities/control-flow/if.md)** and **[Switch](../reference/activities/control-flow/switch.md)**.
- **Step names**: every step and every block has a name the workflow engineer sets.
- **Outcomes** and **[Complete](../reference/activities/runtime/complete.md)**: named ends of a reusable activity, which the host checks when you publish it.
- **Named blocks**: **Create Flowchart block**, **Extract block…**, **Open**, **Ungroup…** and **Promote to reusable activity…** group steps under a business name. A block keeps access to the variables around it. The run shows the block and the steps inside it.
- **Reusable activities**: a sub-process with its own diagram, name, inputs, outputs and outcomes.
- **Folders and tags**: a home per process, so you find the diagrams of one process together.

## Checks

- [ ] Every step is named as a verb and an object, in the words of the business.
- [ ] No step carries the name of its activity type.
- [ ] Every decision is named as a question.
- [ ] Every path of a decision is named as an answer.
- [ ] The diagram has one start.
- [ ] Every end is named after a business result.
- [ ] No outcome of your own activity or reusable activity has the name "Done", "End", "OK", "Fail" or "Error".
- [ ] You can follow the main path in one direction, and it does not go back.
- [ ] The diagram has at most 50 steps.
- [ ] If the diagram has more than 15 steps, the description of the workflow gives a reason.
- [ ] No step only moves data.
- [ ] Blocks are at most two deep.
- [ ] Reusable activities are at most three deep.
- [ ] No reusable activity contains only one step.
- [ ] One thing has one name across the diagrams of the process.
- [ ] The description of the workflow names the domain expert who read the diagram and confirmed that it is the procedure.
