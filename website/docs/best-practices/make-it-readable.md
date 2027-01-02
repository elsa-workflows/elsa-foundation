# Make the diagram readable

> **In one sentence:** use business names, a clear structure and one main line, and test the diagram on somebody who did not draw it.

## The problem

A dental practice wants to check its process. The diagram has a step "Processing", a decision without a name, and a step "Letter". The dentist nods and signs. Six months later, it is clear that patients never got a cost estimate.

People cannot check a diagram that they cannot read.

## What to do

Compare the same process with better names:

```mermaid
flowchart LR
    A([Treatment planned]) --> B[Check insurance cover]
    B --> C{Is the treatment covered?}
    C -->|Yes| D[Plan appointment]
    C -->|No| E[Ask patient to approve cost]
    E -->|Approved| D
    E -->|Refused| H([Treatment not wanted])
    E -->|No answer in time| I([Cost estimate expired])
    D --> G([Appointment planned])
```

**Names**

- Name a step with a verb and an object: "Check insurance cover".
- Name an event as something that happened: "Payment received".
- Name a decision as a question, and its paths as the answers.
- Use one word for one thing in all diagrams of the process.

**Structure**

- Remove every step that tells the reader nothing.
- When paths split, bring them together in the same way. A split that runs all paths needs a join that waits for all of them.
- Keep the number of paths at one point low.
- Avoid a split where "one or more" paths can run. Readers and authors make more mistakes with it.

**Drawing**

- Keep the main path on one straight line. Let exceptions leave to the side.
- Use one reading direction in all diagrams.
- Give a colour one meaning, or use no colour.

**The test.** Ask a person who did not draw the diagram to tell three cases aloud: a normal one, a refusal and a late one. Change the diagram where that person stops.

## When to use this

Use it for every diagram that a person must check, change or explain.

The reader is more important than each single rule. If a rule makes one diagram harder to read, break the rule there.

## Common mistakes

| Mistake | What happens | Do this |
|---|---|---|
| Names of systems, such as "Call CRM" | The business cannot check the step | Name what the business gets: "Get customer" |
| Vague verbs, such as "Handle request" | Everybody reads something else | Say what is true after the step |
| Steps that only copy data | The procedure disappears between them | Put the copy inside the step that needs it |
| A size limit as the only rule | A small diagram with bad names passes | Test with a reader |

## Model it in Elsa 4

| Part of the pattern | Elsa 4 |
|---|---|
| Business names on steps | The name of each step. The name of the activity is only the first value |
| Business names on paths | The outcomes of an activity or a reusable activity that your organisation builds, such as "Covered" |
| Steps that belong together | A named block in the designer, or a reusable activity |
| Technical work out of sight | [Building blocks](building-blocks.md) that engineers build for you |

When you publish, Elsa 4 checks that the diagram can run. It does not check that people can read it. A reader must do that.

### Building blocks to ask for

If the toolbox does not have these parts, [ask for them](ask-for-a-building-block.md).

| Ask for | Say in your request | Kind |
|---|---|---|
| One step instead of three technical steps | The business name, and the data that the next step needs | [Integration activity](building-blocks.md#integration-activity) |
| Paths with business names | Each answer in words, such as "Covered". No codes | [Business activity](building-blocks.md#business-activity) |
| A check on size | Your rule, and the text of the message | [Check on workflows](building-blocks.md#check-on-workflows) |
| A check on the names of steps | The words that a name must not contain | Work of the platform team, not a building block |

## Check yourself

- [ ] Every step has a verb and an object.
- [ ] Every path that leaves a decision has an answer as its name.
- [ ] A person outside the team told three cases correctly.
- [ ] No step has the name of a system or a type of activity.

## How sure are we?

| Advice | Support | Limits |
|---|---|---|
| A verb and an object in step names | **Measured** | Readers found this style clearer. The surveys were small, one with 29 students |
| Fewer elements, matching splits and joins, few paths at one point | **Measured** | Models with these properties had fewer errors. This shows a relation, not a cause. Most models used an older notation |
| Avoid "one or more" splits | **Measured** | Same limits |
| The main path on one line, questions as decision names | **Established practice** | |
| One reading direction | **Our choice** | A small experiment with 44 people found no clear difference between directions |
| The test with three cases | **Our choice** | |

## Sources

- J. Mendling, H. Reijers and W. van der Aalst, [Seven Process Modeling Guidelines](https://www.vdaalst.com/publications/p574.pdf) (research)
- J. Mendling and others, [Understanding the occurrence of errors in process models](https://www.vdaalst.com/publications/p422.pdf), 2007 (research, 2,003 models)
- A. Dikici and others, [Factors influencing the understandability of process models](https://pure.tue.nl/ws/portalfiles/portal/78851660/2017_IST_Dikici_Turetken_AuthorVersion.pdf), 2018 (review of 45 publications)
- K. Figl and M. Strembeck, [Flow direction of business process models](https://nm.wu-wien.ac.at/nm/strembeck/publications/emisa15.pdf), 2015 (research, small)
- Camunda, [Naming BPMN elements](https://docs.camunda.io/docs/components/best-practices/modeling/naming-bpmn-elements/) (supplier)
- Camunda, [Creating readable process models](https://docs.camunda.io/docs/components/best-practices/modeling/creating-readable-process-models/) (supplier)
