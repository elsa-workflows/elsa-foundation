# Measure the process

## Problem

The owner of "Handle a claim" asks three questions. How long does a claim take from received to settled? How many claims pass without a person? Why does the business reject claims? The workflow has run for a year, and nobody can answer.

The quick way uses the figures that are available, and these figures are technical: runs started, runs failed. It counts a completed run as a success, also when the run ended in a rejection. The history of thousands of runs contains the time that a claim waited for an assessor. But nobody defined where "assessment" starts and ends.

## What Elsa 4 does for you

- Every run has a status, a start time, a completion time, a run kind and its [correlation id](../glossary.md#correlation-id). A run is Running, Suspended, Completed, Faulted or Cancelled.
- **Runs** lists runs with filters for status, correlation and date.
- The **Timeline** of a run shows its steps in order. Each step has its start time, completion time and outcome. This includes the steps inside blocks and reusable activities.
- The **Workflow run health** widget in Studio shows these counts over 24 hours, 7 days or 30 days:
  - runs started, succeeded and failed;
  - runs with incidents, and incidents;
  - runs that run now;
  - the definitions that fail most.

  The widget does not show test runs, unless you include them.
- **Questions** and **Dashboards** are saved queries over the runs that the host keeps. A question can:
  - count started and faulted runs;
  - give the failure rate, and the average, lowest and highest duration of ended runs;
  - group by workflow, status, run kind, folder, hour or day;
  - compare with the week before.
- The user task history shows who claimed, reassigned and completed a task, and when.

What Elsa 4 does *not* do for you: none of these figures is a business result. The failure rate counts faulted runs against started runs. A rejection is not in it. The duration is the time of the whole run. The figures cover only the runs that the host still keeps and that you may see. The dataset of runs holds no values from inside a run.

## Practice

**Choose the measures when you design the process. Mark the milestones in the diagram, so that the run records them. Count business results, not runs.**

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

"Register claim", "Assess claim" and "Pay claimant" are the milestones. Each milestone is one step or one named block. So the run records when the milestone started and when it completed. The two recording steps write the business result.

| Measure | Question it answers | Where it comes from |
|---|---|---|
| Cycle time | How long from start to result? | Start and completion time of the run, or of the milestones |
| Waiting time | How long does a case wait for a person or for another party? | Start and completion time of the user task or the wait |
| Straight-through share | How many cases pass without a person? | Business results, with the fact if the workflow created a task |
| Rejection reasons | Why is the answer no? | The reason on the recorded rejection |
| Rework | How often does a step run again for the same case? | Occurrences of the step in the timeline of the run |
| Deadline breaches | How often is a case too late? | The recorded "too late" path. See [Act when something takes too long](deadlines.md) |
| Open cases | How many cases have no result yet? | Cases with a recorded start and no recorded result |

## Why

- **A completed run is a technical fact.** A rejected claim, for example, completes its run. If you count runs, you count the work of the host, not the business.
- **You cannot time what is not a step.** A phase across twelve steps without names has no start and no end in the timeline. A wait inside an activity also has none.
- **Run history ends.** The host removes runs after the period that the operator sets. Business figures for last year must come from records that stay longer than the runs.
- **A measure is not the audit trail.** A measure is a count or a time over many cases. The audit trail explains one case. The same recording steps give data to both. See [Leave a business audit trail](audit-trail.md).

## Rules

1. **A measure belongs to a question of the owner.** Write the question next to the measure. Do not collect a figure that nobody asks for.
2. **A milestone is a named step in the diagram.** You cannot time what is not a step.
3. **Every wait is a step of its own.** Its start and completion give the waiting time.
4. **The unit of count is the business result**, for example a claim paid or a claim rejected. A completed run is a technical fact.
5. **The last recording on every path carries the result and its reason.** A recording step records evidence after each business event; see [Leave a business audit trail](audit-trail.md).
   The recording of the last business event on a path also carries the business result, and the reason for a rejection.
6. **A case without a result is open.** A run can never get to an end, because it waits, faults or someone cancels it. The measure counts that run as open. It does not count it as a success or as a rejection.
7. **Count business measures from business records.** Run figures are for the operator.

## In the workflow

1. Choose the measures with the owner, from the table above. Write each measure, its question and its owner in the description of the workflow.
2. Mark the milestones. Give each phase that the owner wants to time one step with a business name.
   If a phase has several steps, group them with **Extract block…**. Or make the phase a [reusable activity](../glossary.md#reusable-activity).
   The run records the start and the completion of every step, block and reusable activity, with its outcome.
3. Make each wait a step of its own: a **Create User Task**, an **Event** or a **Delay**. Do not put a wait inside a script or inside an activity that polls.
4. Set the correlation id to the business key, with **Set Correlation Id** or at the start. Then you can find a run by its case.
   You can also join figures with the business record. See [Keep process context through the steps](carry-context.md).
5. Make the recording of the last business event on each path carry the business result and its reason. Write it to the [system of record](../glossary.md#system-of-record).
   Give a rejection a reason from a fixed list. Then you can count the reasons.
6. Record the start of the case. Then you can count a case without a result as open.
7. Record a rework as a rework. Draw a path that goes back to an earlier step as a path with a name, such as "Information requested".
8. Use the run figures for the operator: speed, failures and load.
9. Take business measures from the business records, on a dashboard connected to them. Look at them with the owner on a fixed day.
   Change the process on the basis of what they show.

## Building blocks

| Building block | Kind | You need it when |
|---|---|---|
| Dashboards in the host, with the workflow questions and the permission for owners to read them | Host setting | Someone opens runs one by one to calculate an average |
| A recording activity that stores the business result, its reason, the milestone times and the correlation id | Activity | A workflow makes counters or timestamps in variables and sends them to another place at the end |
| A dataset for the dashboards over those business records, with result, reason and product as fields | Report | The report of the owner comes from log lines. Or someone counts rejections with a search for a word in a message |
| Figures per milestone over many runs: an export of the run history to the reporting store, or times that the recording activity writes | Report | Every team has its own spreadsheet with its own definition of cycle time |
| Retention of runs and of telemetry that matches the period that the owner reports on | Host setting | Figures change when the host removes old runs |
| The telemetry of the host sent to the built-in receiver or to the monitoring of the organisation, with the logging sent by category | Host setting | The operator cannot watch technical speed and load apart from business measures |
| Fixed lists for reasons, as outcomes or as values of a decision table | Pick list | Rejection reasons are free text |

When you ask for the business dataset, give the questions of the owner and the fields that each question needs. Also give the period that it must cover.

## Elsa 4 capabilities used

- **Run status and times**: every run has a status, a start time, a completion time, a run kind and a correlation id.
- **Runs**: the list of runs with filters for status, correlation and date.
- **Incident health filter**: lists the runs by the state of their incidents. *Not yet run by the default host.*
- **Timeline and activity inspection**: started, completed, faulted and cancelled events per step, with their times and outcomes. Each event also shows the place of the step inside blocks and reusable activities.
- **Workflow run health**: a Studio widget with counts and failure share per period.
- **Dashboards and Questions**: saved, shared queries over the kept runs, and over any dataset that a module adds.
- **User task history**: who claimed, reassigned and completed a task, and when.
- **[Set Correlation Id](../reference/activities/primitives/set-correlation-id.md)**: gives the run its business key.
- **[Log](../reference/activities/primitives/log.md)**: a message with a level, a category and named arguments. The host writes it to its logging with the id of the run.
- **Telemetry collection**: when the host composes it, the host receives traces, metrics and logs over OTLP and keeps them. Studio shows them under OpenTelemetry and Structured Logs.

## Checks

- [ ] The description of the workflow lists every measure with the question that it answers.
- [ ] The description of the workflow names the owner of every measure.
- [ ] Every milestone that the owner wants to time is one named step, block or reusable activity.
- [ ] Every wait is a step of its own.
- [ ] On every path, the recording of the last business event carries the business result.
- [ ] Every recorded rejection carries a reason from a fixed list.
- [ ] The run carries the business key as its correlation id.
- [ ] No variable holds a counter or a timestamp that exists only for reports.
- [ ] Every business measure on the dashboard of the owner reads business records, not run status.
- [ ] The retention of the host for the data behind each measure covers the period that the owner reports on.
