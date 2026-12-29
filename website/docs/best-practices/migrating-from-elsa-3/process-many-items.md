# Migrating from Elsa 3: jobs over many items

The Elsa 4 practice is on [Run a job over many items](../process-many-items.md). This page helps you find the Elsa 3 shapes that it replaces and plan the change.

## Typical Elsa 3 shape

In Elsa 3, a trigger is an activity in a workflow, and it cannot have parameters. So a set with many jobs has one small trigger workflow for each job. Each trigger workflow is a copy of the others with another job key. Often it has two triggers joined in one diagram: a Cron for the schedule and an HTTP endpoint for a start by hand.

Nobody can pause the schedule, so the teams move it into configuration. A script on the Cron reads the expression by job key. If it finds none, it uses a date far in the future, and that date means "off". A shared "start job" workflow checks if the job exists, is enabled and is still valid. To keep two runs apart, the trigger workflow gets the singleton activation strategy.

Behind the trigger is a generic pipeline:

1. Read the job configuration.
2. Loop while there is a next page.
3. Get the page.
4. Bulk-dispatch one workflow for each row.

Configuration selects the rows and the workflow for each item. So the diagram does not show what the job does.

In one analysed setup of 220 definitions:

- 17 trigger definitions, 15 of them with a Cron, and 18 callers of the one shared "start job" workflow;
- each Cron expression came from a script that reads configuration, with a fallback far in the future. In the trigger that we read in full, the fallback was the year 2099;
- one trigger read its schedule under the key of another job. One trigger used a key with a different letter case than the job it started;
- the shared "start job" workflow asked "started by the schedule?" 12 times, only to decide if it may write an HTTP response;
- 10 definitions had the singleton activation strategy, all of them job triggers;
- 6 bulk dispatches, and none of them waited for its children. Workflows put a step in the `ChildCompleted` port 3 times, and in the `ChildFaulted` port once;
- 5 delays of 1 millisecond, each with a label that calls it a workaround for a dispatch problem;
- the only progress that a job reported was "started". No definition had a "job finished" step;
- some jobs were one loop in one run. In those jobs, the first bad item faulted the whole run. A file that the job had imported before was such a fault;
- one script assigned the result of `forEach` to a variable. The bulk dispatch then read its items from that variable.

## How to recognise it

Search your export for:

- Definitions that contain a Cron or Timer, and how many of them differ only in a key.
- A Cron expression that is a script and not a literal, and a default year far in the future.
- Flowcharts with two start triggers.
- `activationStrategyType` set to a singleton strategy.
- BulkDispatchWorkflows, ExecuteWorkflow with a computed target, and While loops around them.
- Delay activities of a few milliseconds.
- Scripts that read a page number, a partition or a cursor.
- ForEach bodies that contain a Fault.
- Configuration keys that keep a schedule, an "enabled" flag, a stored procedure name or a workflow id for each job.

Then list the jobs: what each job selects, what it does for each item, its schedule, and who must know the result. In such a setup, part of that list is in configuration and not in the export.

## What it becomes in Elsa 4

| Elsa 3 | Elsa 4 |
|---|---|
| One trigger workflow for each job | One standalone trigger for each schedule; its input mappings give the job parameters |
| Schedule that a script reads from configuration | The Cron expression and time zone of the trigger |
| "Enabled" flag, far-future schedule | Pause and enable on the trigger |
| Cron and HTTP endpoint joined in one diagram | A trigger for the schedule; for a start by hand, a start through the runtime API or an HTTP trigger |
| Singleton activation strategy | The Singleton [activation strategy](../../essentials/activation-strategies.md). If the process must act on a second start: an "Open job run" step with the outcome Already running, and a start idempotency key |
| Paging loop with scripts | A selecting activity that returns a batch and says when there are no more items |
| Bulk dispatch of all items at one time | Bulk Dispatch Workflows for each batch of at most 1,000, with 16 in progress at a time |
| Loop in one run where one bad item stops all items | One run for each item; "seen before" is an outcome |
| Short delay as a workaround | Gone |
| "Started" as the only report | A summary step at the end of the job run |

## What the converter does

- Cron and Timer convert, as start triggers only. The Cron expression must be a literal. The converter refuses an expression (`ELS3-ACTIVITY-VALUE-OUTSIDE-CONTRACT`), and it refuses a missing or blank value (`ELS3-ACTIVITY-NULL-UNCONVERTIBLE`). A Timer interval must be a positive literal.
- Several start triggers stay in one flowchart. A run starts at the trigger that fired. The converter refuses a start trigger in a place where a run cannot begin (`ELS3-ACTIVITY-GRAPH-START-TRIGGER-MISPLACED`).
- The converter keeps the built-in activation strategies: singleton, correlated singleton and correlation. It gives a warning (`ELS3-BEHAVIOUR-ACTIVATION-STRATEGY-LIMITS-DIFFER`), because Elsa 4 also applies the strategy to dispatched runs. It refuses a custom activation strategy (`ELS3-ACTIVITY-WORKFLOW-OPTION-UNSUPPORTED`).
- BulkDispatchWorkflows converts. Each conversion gives a warning about the limits (`ELS3-BEHAVIOUR-BULK-DISPATCH-CAPPED`) and about what a child receives (`ELS3-BEHAVIOUR-BULK-DISPATCH-ITEM-INPUTS`).
- A branch that writes a variable declared outside the activity gets `ELS3-BEHAVIOUR-BULK-DISPATCH-OUTER-WRITE`.
- The converter refuses a branch that reads the result of the child (`ELS3-ACTIVITY-BULK-DISPATCH-CHILD-RESULT-READ`). It also refuses a target that is not in the import and not published (`ELS3-ACTIVITY-BULK-DISPATCH-TARGET-UNKNOWN`).
- ExecuteWorkflow converts to a Dispatch Workflow that waits (`ELS3-BEHAVIOUR-EXECUTE-WORKFLOW-DURABLE`). A computed target converts with `ELS3-BEHAVIOUR-DISPATCH-TARGET-COMPUTED`.
- Delay converts to Delay with the same duration. The converter does not remove a workaround delay.
- A variable on the Memory storage driver stays in memory only (`elsa.memory`). The value lasts until the workflow waits.
- The converter refuses a script that reads configuration, if the host does not register the function (`ELS3-JS-HOST-FUNCTION-MISSING`).
- The conversion does not apply the practice.

## Plan items

| Item | Owner |
|---|---|
| List the jobs: selection, work for each item, schedule, who gets the result | Workflow engineer, with the operator |
| Make each item workflow able to start on its own, with business outcomes | Workflow engineer |
| Make the selecting activities and the activities for the record of the job run | Platform team |
| Replace the trigger workflows with one job workflow for each kind of job, with inputs | Workflow engineer |
| Give each item run the business key of the item as correlation id, and the job reference as an input. A converted dispatch gives it the correlation id of the job run | Workflow engineer |
| Make a standalone trigger for each schedule, and give pause and enable to the operator | Workflow engineer and the operator |
| Decide if the singleton strategy is enough or the job needs an "Open job run" step. Remove the "enabled" checks, the schedule configuration and the workaround delays | Workflow engineer |
| Add the summary step, and agree who receives it | Workflow engineer, with the operator |

A sound order is:

1. Make the item workflows able to start on their own.
2. Move one job from end to end.
3. Replace the remaining triggers.
