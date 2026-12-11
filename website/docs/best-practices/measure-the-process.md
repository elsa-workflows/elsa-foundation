# Measure the process

## Problem

The owner of "Handle a claim" asks three questions. How long does a claim take from received to settled? How many claims pass without a person? Why are claims rejected? The process has run for a year and nobody can answer.

The quick way uses the figures at hand, and they are technical: runs started, runs failed. A run that completed is counted as a success, also when it ended in a rejection. The time a claim spent waiting for an assessor is somewhere in the history of thousands of runs, and nobody defined where "assessment" starts and ends.

## What you get without doing anything

- Every run has a status, a start time, a completion time, a run kind and its [correlation id](../glossary.md#correlation-id). A run is Pending, Running, Suspended, Completed, Faulted or Cancelled.
- **Runs** lists runs with filters for status, incident health, correlation and date.
- The **Timeline** of a run shows its steps in order, each with its start and completion time and its outcome, also inside blocks and reusable activities.
- The **Workflow run health** widget in Studio shows runs started, succeeded and failed, runs with incidents, incidents and runs running now, over 24 hours, 7 days or 30 days, with the definitions that fail most. Test runs are left out unless you include them.
- **Questions** and **Dashboards** are saved queries over the runs that are kept. A question can count started and faulted runs, give the failure rate and the average, lowest and highest duration of ended runs, group by workflow, status, run kind, folder, hour or day, and compare with the week before.
- The user task history shows who claimed, reassigned and completed a task, and when.

What is *not* done for you: none of these figures is a business result. The failure rate counts faulted runs against started runs; a rejection is not in it. Duration is the time of the whole run. The figures cover only the runs that are still kept and that you may see, and the dataset of runs holds no values from inside a run.

## Practice

**Choose the measures when you design the process, mark the milestones in the diagram so that the run records them, and count business results, not runs.**

For example, in an insurance company:

```mermaid
flowchart LR
    S([Claim received]) --> A[Register claim]
    A --> B[Assess claim]
    B -->|Covered| C[Pay claimant]
    B -->|Not covered| D[Inform claimant]
    C --> R1[Record: claim paid]
    D --> R2[Record: claim rejected, reason]
```

"Register claim", "Assess claim" and "Pay claimant" are the milestones. Each is one step or one named block, so the run records when it started and when it completed. The two recording steps write the business result.

| Measure | Question it answers | Where it comes from |
|---|---|---|
| Cycle time | How long from start to result? | Start and completion time of the run, or of the milestones |
| Waiting time | How long does a case wait for a person or for another party? | Start and completion time of the user task or the wait |
| Straight-through share | How many cases pass without a person? | Business results, with whether a task was created |
| Rejection reasons | Why is the answer no? | The reason on the recorded rejection |
| Rework | How often does a step run again for the same case? | Occurrences of the step in the timeline of the run |
| Deadline breaches | How often is a case too late? | The recorded "too late" path. See [Act when something takes too long](deadlines.md) |
| Open cases | How many cases have no result yet? | Cases with a recorded start and no recorded result |

## Why

- **A completed run is a technical fact.** A rejected claim, for example, completes its run. Counting runs counts the engine, not the business.
- **What is not a step cannot be timed.** A phase spread over twelve unnamed steps, or a wait hidden inside an activity, has no start and no end in the timeline.
- **Run history ends.** Runs are removed after the period operations sets. Business figures for last year must come from records that outlive the runs.
- **A measure is not the audit trail.** A measure is a count or a time over many cases. The audit trail explains one case. Both are fed by the same recording steps. See [Leave a business audit trail](audit-trail.md).

## Rules

1. **A measure belongs to a question of the owner.** Write the question next to the measure. A figure nobody asks for is not collected.
2. **A milestone is a named step in the diagram.** What is not a step cannot be timed.
3. **Every wait is a step of its own.** Its start and completion give the waiting time.
4. **The unit of counting is the business result**, for example a claim paid or a claim rejected. A completed run is a technical fact.
5. **The last recording on every path carries the result and its reason.** Evidence is recorded after each business event; see [Leave a business audit trail](audit-trail.md). The recording of the last business event on a path also carries the business result, and the reason for a rejection.
6. **A case without a result is open.** A run that never reaches an end, because it waits, faults or is cancelled, is measured as open. It is not counted as a success or as a rejection.
7. **Count business measures from business records.** Run figures are for operations.

## In the workflow

1. Choose the measures with the owner, from the table above. Write each measure, its question and its owner in the workflow's description.
2. Mark the milestones. Give each phase the owner wants timed one step with a business name. When a phase has several steps, group them with **Extract block…** or make it a [reusable activity](../glossary.md#reusable-activity). The run records the start and the completion of every step, block and reusable activity, with its outcome.
3. Make each wait a step of its own: a **Create User Task**, an **Event** or a **Delay**. Do not hide a wait inside a script or an activity that polls.
4. Set the correlation id to the business key, with **Set Correlation Id** or at the start. A run can then be found by its case, and figures can be joined with the business record. See [Keep process context through the steps](carry-context.md).
5. Make the recording of the last business event on each path carry the business result and its reason. Write it to the [system of record](../glossary.md#system-of-record). Give a rejection a reason from a fixed list, so that reasons can be counted.
6. Record the start of the case, so that a case without a result can be counted as open.
7. Record a rework as what it is. A path that goes back to an earlier step is drawn as a path with a name, such as "Information requested".
8. Use the run figures for operations: speed, failures and load.
9. Take business measures from the business records, on a dashboard connected to them. Review them with the owner on a fixed day, and change the process on what they show.

## Building blocks

| Building block | Kind | You need it when |
|---|---|---|
| Dashboards in the host, with the workflow questions and the permission for owners to read them | Host setting | Someone opens runs one by one to work out an average |
| A recording activity that stores the business result, its reason, the milestone times and the correlation id | Activity | A workflow builds counters or timestamps in variables and sends them somewhere at the end |
| A dataset for the dashboards over those business records, with result, reason and product as fields | Report | The owner's report is made from log lines, or rejections are counted by searching for a word in a message |
| Figures per milestone over many runs: an export of the run history to the reporting store, or times written by the recording activity | Report | Every team has its own spreadsheet with its own definition of cycle time |
| Retention of runs and of telemetry that matches the period the owner reports on | Host setting | Figures change when old runs are removed |
| The telemetry of the host sent to the built-in receiver or to the organisation's own monitoring, with the logging routed by category | Host setting | Technical speed and load cannot be watched apart from business measures |
| Fixed lists for reasons, as outcomes or as values of a decision table | Pick list | Rejection reasons are free text |

When you ask for the business dataset, give the questions of the owner, the fields each question needs, and the period it must cover.

## Elsa 4 capabilities used

- **Run status and times**: every run has a status, a start time and a completion time, a run kind, and its correlation id.
- **Runs**: the list of runs with filters for status, incident health, correlation and date.
- **Timeline and activity inspection**: started, completed, faulted and cancelled events per step, with times, outcomes and the place of the step inside blocks and reusable activities.
- **Workflow run health**: a Studio widget with counts and failure share per period.
- **Dashboards and Questions**: saved, shared queries over the retained workflow runs, and over any dataset a module adds.
- **User task history**: who claimed, reassigned and completed a task, and when.
- **[Set Correlation Id](../reference/activities/primitives/set-correlation-id.md)**: gives the run its business key.
- **[Log](../reference/activities/primitives/log.md)**: a message with a level, a category and named arguments, written to the logging of the host with the id of the run.
- **Telemetry collection**: the host receives traces, metrics and logs over OTLP, keeps them, and shows them in Studio under OpenTelemetry and Structured Logs.

## Checks

- [ ] The workflow's description lists every measure with the question it answers.
- [ ] The workflow's description names the owner of every measure.
- [ ] Every milestone the owner wants timed is one named step, block or reusable activity.
- [ ] Every wait is a step of its own.
- [ ] On every path, the recording of the last business event carries the business result.
- [ ] Every recorded rejection carries a reason from a fixed list.
- [ ] The run carries the business key as its correlation id.
- [ ] No variable holds a counter or a timestamp that exists only for reporting.
- [ ] Every business measure on the owner's dashboard reads business records, not run status.
- [ ] The host's retention of the data behind each measure covers the period the owner reports on.
