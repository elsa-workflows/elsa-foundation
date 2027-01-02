# Record evidence and measure results

> **In one sentence:** let the process write its business evidence at the moment that something happens, and measure business results from those records.

## The problem

One year after an insurer issued a policy, somebody asks: "Why did you accept this application? Which rules applied?" The process ended long ago, and its technical history is gone.

In the same week, a manager asks how many applications were refused. The report shows 98% "completed". A refused application also completes its process.

## What to do

Keep three records apart. Each one has a different reader:

| Record | What it contains | Who needs it | How long to keep it |
|---|---|---|---|
| **Technical history** | Which step ran, when, and what failed | The operator, to know why a case stopped | Short. The operator decides |
| **Configuration used** | The rules, tables and services that a step used, each with its version | Compliance, auditors, the business | Set by compliance |
| **Business outcome** | The result, the reasons, and what the step changed | Compliance, auditors, the business | Set by compliance |

The last two records together are the **evidence**: what the business decided, and why.

```mermaid
flowchart LR
    A[Decide on application] --> B[Record: outcome, reasons,<br/>rules and version]
    B -->|Accepted| C[Issue policy]
    B -->|Refused| D[Inform applicant]
    C --> E[Record: policy issued]
    D --> F[Record: applicant informed]
```

**Record evidence**

- Make a short list with the business: what must we be able to show later?
- Record each of these events directly after it happens, for **every** outcome. A case can stop halfway, so a record at the end is too late.
- Record what this step really used. During a long case, rules and systems change. Only the step itself knows its version.
- Record facts and references, not full messages. Record personal data only if the evidence needs it.
- Keep the evidence in the system that owns the business facts.
- If the recording fails, repeat the recording. Do not undo a correct decision because of it.

**Measure**

- Start with a question of the owner. A number without a question is noise.
- Choose a few milestones when you design the process. Give each one a step with a name.
- Count business results: issued, refused, withdrawn, expired. Not "completed".
- For durations, show the median and a high percentile, with the number of cases. A few very slow cases pull the mean up. The median shows the typical case, and the percentile shows the slow ones.
- Show open cases too. Otherwise the slowest ones are invisible.

## When to use this

Record evidence where somebody can ask for a reason: a customer, an auditor or a court.

Do not record each step. If nobody can name the reader, leave it out.

## Common mistakes

| Mistake | What happens | Do this |
|---|---|---|
| The technical history is the evidence | It is gone when somebody asks | A separate record in the business system |
| One status object that each step changes, saved at the end | A stopped case leaves nothing | Record at each event |
| Only approvals are recorded | Nobody can explain a refusal | Record every outcome |
| "98% completed" as the success rate | Refusals look like successes | Count named results |

## Model it in Elsa 4

| Part of the pattern | Elsa 4 |
|---|---|
| Technical history | The host keeps it: the timeline of each run, the incidents, and who completed a user task. The operator decides how long |
| A recording | An [integration activity](building-blocks.md#integration-activity) that writes to your business system, on every path |
| The basis of a decision | **[Evaluate Decision](../reference/activities/decisions/evaluate-decision.md)** returns the rules that produced the answer. It does not return the version of the table. Record the version that the step uses |
| A milestone | A named step or block. The timeline shows its start and its end |
| Questions about runs | Dashboards and saved questions in Studio, for status and duration |

The figures in Studio count runs. They do not know your business result, because the host does not store it as a field of the run. Take business figures from your recordings.

**[Log](../reference/activities/primitives/log.md)** is for the operator. It is not a business record.

### Building blocks to ask for

If the toolbox does not have these parts, [ask for them](ask-for-a-building-block.md).

| Ask for | Say in your request | Kind |
|---|---|---|
| A step that records evidence | The events on your list, the fields, and that a repeat records only once | [Integration activity](building-blocks.md#integration-activity) |
| The rules and version in the result of each decision | Which parts of the basis you must be able to show | [Decision activity](building-blocks.md#decision-activity) |
| Reasons as a fixed list | The reasons that you count. If a person chooses the reason, ask for a form with this list | [Pick list](building-blocks.md#pick-list) |

## Check yourself

- [ ] The business gave a list of what we must be able to show.
- [ ] Every outcome on that list has a recording, also refusals.
- [ ] Each recording names the rules and the version that the step used.
- [ ] Each measure answers a question of the owner.
- [ ] The figures separate refusals from successes.

## How sure are we?

| Advice | Support | Limits |
|---|---|---|
| Keep evidence apart from the technical history | **Our choice** | Readers and retention differ. No study shows that separate storage is better, and two records can disagree |
| Record at the event, with the version used | **Our choice** | It follows from cases that stop, and from rules that change |
| Milestones and named results | **Established practice** | |
| The median for durations | **Established practice** | It hides the slow cases |
| A high percentile next to it | **Our choice** | A percentile of few cases is not stable |

Ask a legal expert what your organisation must keep. This page is not legal advice.

## Sources

- Fluxicon, [How to perform a bottleneck analysis](https://fluxicon.com/blog/2017/01/how-to-perform-a-bottleneck-analysis-with-process-mining/), 2017 (supplier)
- Camunda, [Reporting about processes](https://docs.camunda.io/docs/components/best-practices/operations/reporting-about-processes/) (supplier)
