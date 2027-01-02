# Give work to people

> **In one sentence:** give a person the question, the facts and the possible answers, and let the same case continue with the answer.

## The problem

A town receives a building request. The process has a step "Approve request". It does not say who approves, with which information, or before which date. The approver sees a number and two buttons, and always presses "Approve".

In another process, an unusual case simply fails. Somebody corrects it by hand in three systems. The process never hears about it.

## What to do

Describe each human task in five lines:

| Line | Example: assess the drainage plan |
|---|---|
| **Who may do it** | The water team. Not the employee who prepared the case |
| **What they decide** | Accept, reject with reason, or ask for information |
| **What they see** | The plan, the location, and the reason for the question |
| **When it is due** | Ten working days |
| **What happens after that** | The team leader assigns it again |

```mermaid
flowchart LR
    A[Check plan against rules] -->|Clear| D[Issue permit]
    A -->|Doubt| B[Water team assesses plan]
    B -->|Accept| D
    B -->|Reject| E[Send refusal with reason]
    B -->|Ask for information, at most twice| F[Wait for applicant]
    F -->|Received| B
    F -->|No answer in time| E
    B -->|First time not done in ten days| H[Team leader assigns again]
    H --> B
    B -->|Second time not done| M[Department head decides]
    M -->|Accept| D
    M -->|Reject| E
```

- Give a task to a team or a role. Give it to one person only if it must be that person.
- Let a rule decide which cases need a person. A person who sees every case stops looking.
- The answer returns to the same case. Nobody starts the process again.
- Limit each loop. After the second question, the team must accept or reject.

**A second approval.** Two signatures do not automatically find more errors.

- Let the second person judge **before** seeing the first answer.
- Decide what happens when the two disagree.
- Make sure that both people have the facts and may say no.
- If the law demands two people, follow the law. Then the reason is control, not quality.

**Advice from a system.** People tend to follow it, also when it is wrong. Show the facts, not only the advice. For an important decision, ask the person for a judgement first.

## When to use this

Use it where a rule cannot decide, or where somebody must carry the responsibility.

Do not use it when the person takes the initiative. Somebody who sees a payment on the bank account does not complete a task. The process listens for that message. See [Communicate with others outside the process](communicate-with-others.md).

## Common mistakes

| Mistake | What happens | Do this |
|---|---|---|
| Silence counts as approval | Nobody decided, but the process continues | Remind, escalate or close the case |
| A check that never failed | Work without value | Remove it, or give the person better facts |
| A task for a named person who left | The case waits for ever | Use a team, and a deadline |
| Yes or no, without a reason | Nobody can explain the decision later | Ask for a reason with each refusal and exception |

## Model it in Elsa 4

| Part of the pattern | Elsa 4 |
|---|---|
| The task | **[Create User Task](../reference/activities/user-tasks/create-user-task.md)** for a person or a group. The run waits for the answer |
| The possible answers | The actions of the task. Each action is an outcome with its own path |
| Extra input, such as a reason | A form on the task |
| The case ends while a task is open | The host withdraws the task |
| The due date | The task has none. Put a deadline next to it. See [Wait with a deadline](wait-with-a-deadline.md) |

A title, a group or a set of facts that comes from the data of the case is designed, but refused. *Not yet run by the default host.*

**Until then:** the title and the group are fixed text, one task step per team. Ask the platform team how a person finds the facts of the case. The task alone cannot show them.

Elsa 4 does not check that two approvals come from different people. If that is necessary, ask for a check.

### Building blocks to ask for

If the toolbox does not have these parts, [ask for them](ask-for-a-building-block.md).

| Ask for | Say in your request | Kind |
|---|---|---|
| A check that a second person decides | Which two tasks belong together, and the answer "Same person" | [Business activity](building-blocks.md#business-activity) |
| A step that puts the facts of the case, or a link to them, in the application of the team | Which facts the person needs, and how the person finds the case | [Integration activity](building-blocks.md#integration-activity) |
| A message to the team leader | When it is sent, and what it says | [Integration activity](building-blocks.md#integration-activity) |

## Check yourself

- [ ] Every task has a team, a question, the facts and the possible answers.
- [ ] Every answer has a path.
- [ ] Every task has something that happens when nobody acts.
- [ ] A second approver judges without seeing the first answer.

## How sure are we?

| Advice | Support | Limits |
|---|---|---|
| Give tasks to teams | **Established practice** | |
| Let the second person judge independently | **Measured** | In laboratory tasks, the second checker made less effort after seeing the first result. Pairs still found more than one person, and raised more false alarms. The final results of both forms were not compared |
| A second check alone is not enough | **Measured** | A review of double checks in hospitals found insufficient evidence that they reduce errors. In one experiment, shared decisions increased corruption |
| People follow wrong advice from a system | **Measured** | Mostly in health care |
| Judgement before advice | **Our choice** | One experiment tested three ways to make 199 people think first. Together they helped. It does not show that judging first is best |
| No approval by silence | **Our choice** | The owner can accept the risk, and must then write it down |

## Sources

- A. Koyama and others, [Effectiveness of double checking](https://pmc.ncbi.nlm.nih.gov/articles/PMC7362775/), 2020 (review)
- D. Cymek, [Effects of blinded and nonblinded sequential human redundancy](https://pmc.ncbi.nlm.nih.gov/articles/PMC11450219/), 2024 (research)
- J. Schikora, [Bringing the four-eyes principle to the lab](https://epub.ub.uni-muenchen.de/12160/1/The4EP_Schikora.pdf), 2011 (research)
- K. Goddard and others, [Automation bias: a systematic review](https://pmc.ncbi.nlm.nih.gov/articles/PMC3240751/), 2012 (review, abstract)
- Z. Buçinca and others, [To trust or to think](https://arxiv.org/abs/2102.09692), 2021 (research)
- Camunda, [Understanding human task management](https://docs.camunda.io/docs/components/best-practices/architecture/understanding-human-tasks-management/) (supplier)
