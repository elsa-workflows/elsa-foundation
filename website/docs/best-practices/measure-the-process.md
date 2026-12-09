---
id: measure-the-process
title: Measure the process
principles: [diagram-is-the-procedure, failure-and-rejection-differ, pass-data-narrowly]
capabilities: [run-status, runs-list, run-timeline, activity-inspection, workflow-run-health, dashboards-and-questions, user-task-history, correlation, log, telemetry-collection]
evidence: none
---

# Measure the process

## Problem

The owner of "Handle a claim" asks three questions. How long does a claim take from received to settled? How many claims pass without a person? Why are claims rejected? The process has run for a year and nobody can answer.

The figures at hand are technical: runs started, runs failed. A run that completed is counted as a success, also when it ended in a rejection. The time a claim spent waiting for an assessor is somewhere in the history of thousands of runs, and nobody defined where "assessment" starts and ends.

## Practice

**Choose the measures when you design the process, mark the milestones in the diagram so that the run records them, and count business results, not runs.**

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

Four rules follow:

1. **A measure belongs to a question of the owner.** Write the question next to the measure. A figure nobody asks for is not collected.
2. **A milestone is a named step in the diagram.** What is not a step cannot be timed.
3. **The unit of counting is the business result**: a claim paid, a claim rejected. A completed run is a technical fact.
4. **A measure is not the audit trail.** A measure is a count or a time over many cases. The audit trail explains one case. See [Leave a business audit trail](audit-trail.md).

## In the workflow

1. Choose the measures with the owner. These six cover most processes:

   | Measure | Question it answers | Where it comes from |
   |---|---|---|
   | Cycle time | How long from start to result? | Start and completion time of the run, or of the milestones |
   | Waiting time | How long does a case wait for a person or for another party? | Start and completion time of the user task or the wait |
   | Straight-through share | How many cases pass without a person? | Business results, with whether a task was created |
   | Rejection reasons | Why is the answer no? | The reason on the recorded rejection |
   | Rework | How often does a step run again for the same case? | Occurrences of the step in the timeline of the run |
   | Deadline breaches | How often is a case too late? | The recorded "too late" path. See [Act when something takes too long](deadlines.md) |

2. Mark the milestones. Give each phase the owner wants timed one step with a business name. When a phase has several steps, group them with **Extract block…** or make it a reusable activity. The run records the start and the completion of every step, block and reusable activity, with its outcome.
3. Make each wait a step of its own: a **Create User Task**, an **Event** or a **Delay**. Its start and completion give the waiting time. Do not hide a wait inside a script or an activity that polls.
4. Set the correlation id to the business key, with **Correlate** or at the start. A run can then be found by its case, and figures can be joined with the business record. See [Keep process context through the steps](carry-context.md).
5. End every path with a recording step that writes the business result and its reason to the system of record. This is the same step that the audit trail needs. Give a rejection a reason from a fixed list, so that reasons can be counted.
6. Record a rework as what it is. A path that goes back to an earlier step is drawn as a path with a name, such as "Information requested".
7. Read the figures the engine gives you without any step:
   - **Runs**, filtered by status, incident health, correlation and date. A run is Pending, Running, Suspended, Completed, Faulted or Cancelled.
   - The **Timeline** of a run: its steps in order, each with its times and its outcome.
   - The **Workflow run health** widget in Studio: runs started, succeeded and failed, runs with incidents, incidents and runs running now, over 24 hours, 7 days or 30 days, with the definitions that fail most. Test runs are left out unless you include them.
   - **Questions** and **Dashboards**: saved queries over the runs that are kept. A question can count started and faulted runs, give the failure rate and the average, lowest and highest duration of ended runs, group by workflow, status, run kind, folder, hour or day, and compare with the week before.
8. Read these figures for what they are. The failure rate counts faulted runs against started runs; a rejection is not in it. Duration is the time of the whole run. Figures cover the runs that are still kept and that you may see.
9. Take business measures from the business records, on a dashboard that the .NET engineer connects to them. Review them with the owner on a fixed day, and change the process on what they show.

## Provided by the .NET engineer

| What | Why |
|---|---|
| The dashboard features in the host, with the workflow questions and the permission to read them for the owners | So run counts, failure rate and duration can be read without an engineer |
| A recording activity that stores the business result, its reason, the milestone times and the correlation id | So business results can be counted long after the run is gone |
| A dataset for the dashboards over those business records, with result, reason and product as fields | So the owner can ask for straight-through share and rejection reasons per product |
| Figures per milestone over many runs: an export of the run history to the reporting store, or times written by the recording activity | So cycle time and waiting time per phase can be reported and analysed |
| Retention of runs and of telemetry that matches the period the owner reports on | So last year's figures are still there |
| The telemetry of the host sent to the built-in receiver or to the organisation's own monitoring, with the logging routed by category | So technical speed and load are watched apart from business measures |
| Fixed lists for reasons, as outcomes or as values of a decision table | So reasons can be counted and are not free text |

Signs that something is missing:

- A workflow builds counters or timestamps in variables and sends them somewhere at the end.
- Someone opens runs one by one to work out an average.
- The owner's report is made from log lines.
- Rejections are counted by searching for a word in a message.

## Elsa 4 capabilities used

- **Run status and times**: every run has a status, a start time and a completion time, a run kind, and its correlation id.
- **Runs**: the list of runs with filters for status, incident health, correlation and date.
- **Timeline and activity inspection**: started, completed, faulted and cancelled events per step, with times, outcomes and the place of the step inside blocks and reusable activities.
- **Workflow run health**: a Studio widget with counts and failure share per period.
- **Dashboards and Questions**: saved, shared queries over the retained workflow runs, and over any dataset a module adds.
- **User task history**: who claimed, reassigned and completed a task, and when.
- **Log**: a message with a level, a category and named arguments, written to the logging of the host with the id of the run.
- **Telemetry collection**: the host receives traces, metrics and logs over OTLP, keeps them, and shows them in Studio under OpenTelemetry and Structured Logs.

The dataset of workflow runs holds no values from inside a run. A business field such as product or reason comes from a dataset over the business records.

## Signs it is going wrong

- The only figure anyone quotes is the number of failed runs.
- A rejected application counts as a success because its run completed.
- A phase the owner asks about is spread over twelve unnamed steps.
- A wait happens inside an activity, so the time shows as work.
- Every team has its own spreadsheet with its own definition of cycle time.
- Figures change when old runs are removed.

## Checks

- [ ] Every measure is written down with the question it answers and its owner.
- [ ] Every milestone the owner wants timed is one named step, block or reusable activity.
- [ ] Every wait is a step of its own.
- [ ] Every path ends with a recording step that writes the business result and, for a rejection, a reason from a fixed list.
- [ ] The run carries the business key as its correlation id.
- [ ] No variable holds a counter or a timestamp that exists only for reporting.
- [ ] Business measures are counted from business records, not from run status.
- [ ] The period the owner reports on is covered by the retention of the data behind it.
