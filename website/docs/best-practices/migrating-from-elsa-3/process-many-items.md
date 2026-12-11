# Migrating from Elsa 3: jobs over many items

The Elsa 4 practice is on [Run a job over many items](../process-many-items.md). This page helps you find the Elsa 3 shapes that it replaces and plan the change.

## Typical Elsa 3 shape

In Elsa 3 a trigger is an activity inside a workflow and cannot be given parameters. A set with many jobs therefore has one small trigger workflow per job. Each is a copy of the others with another job key. Often it holds two triggers joined in one diagram: a Cron for the schedule and an HTTP endpoint for a start by hand.

The schedule cannot be paused, so it is moved into configuration. A script on the Cron reads the expression by job key and falls back to a date far in the future, which then means "off". A shared "start job" workflow checks whether the job is defined, enabled and still valid. To keep two runs apart, the trigger workflow gets the singleton activation strategy.

Behind the trigger sits a generic pipeline: read the job configuration, loop while there is a next page, fetch the page, bulk-dispatch one workflow per row. Which rows and which per-item workflow is configuration, so the diagram does not say what the job does.

In one analysed setup of 220 definitions:

- 17 trigger definitions, 15 of them with a Cron, and 18 callers of the one shared "start job" workflow;
- every Cron expression came from a script that reads configuration, with a fallback far in the future, the year 2099 in the trigger that was read in full;
- one trigger read its schedule under the key of another job, and one used a key with different letter case than the job it started;
- the shared "start job" workflow asked "started by the schedule?" 12 times, only to decide whether an HTTP response may be written;
- the singleton activation strategy was set on 10 definitions, all of them job triggers;
- 6 bulk dispatches, none of which waited for its children; the port for a completed child was used 3 times and the port for a faulted child once;
- 5 delays of 1 millisecond, each labelled as a workaround for a dispatch problem;
- the only progress a job reported was "started". No definition had a "job finished" step;
- in the jobs built as one loop in one run, the first bad item faulted the whole run. A file that had been imported before was such a fault;
- one script assigned the result of `forEach` to the variable that the bulk dispatch then read its items from.

## How to recognise it

Search your export for:

- Definitions that contain a Cron or Timer, and how many differ only in a key.
- A Cron expression that is a script and not a literal, and a default year far in the future.
- Flowcharts with two start triggers.
- `activationStrategyType` set to a singleton strategy.
- BulkDispatchWorkflows, ExecuteWorkflow with a computed target, and While loops around them.
- Delay activities of a few milliseconds.
- Scripts that read a page number, a partition or a cursor.
- ForEach bodies that contain a Fault.
- Configuration keys that hold a schedule, an "enabled" flag, a stored procedure name or a workflow id per job.

Then list the jobs: what each selects, what it does per item, its schedule, and who must know the result. In such a setup part of that list is in configuration and not in the export.

## What it becomes in Elsa 4

| Elsa 3 | Elsa 4 |
|---|---|
| One trigger workflow per job | One standalone trigger per schedule; its input mappings carry the job parameters |
| Schedule read from configuration by a script | The Cron expression and time zone of the trigger |
| "Enabled" flag, far-future schedule | Pause and enable on the trigger |
| Cron and HTTP endpoint joined in one diagram | A trigger for the schedule; a start through the runtime API or an HTTP trigger for a start by hand |
| Singleton activation strategy | An "Open job run" step with the outcome Already running, and a start idempotency key |
| Paging loop with scripts | A selecting activity that returns a batch and says when there are no more |
| Bulk dispatch of everything at once | Bulk Dispatch Workflows per batch of at most 1,000, 16 in progress at a time |
| Loop in one run where one bad item stops all | One run per item; "seen before" is an outcome |
| Short delay as a workaround | Gone |
| "Started" as the only report | A summary step at the end of the job run |

## What the converter does

- Cron and Timer convert, as start triggers only. The Cron expression must be a literal: an expression is refused (`ELS3-ACTIVITY-VALUE-OUTSIDE-CONTRACT`), and a missing or blank one is refused (`ELS3-ACTIVITY-NULL-UNCONVERTIBLE`). A Timer interval must be a positive literal.
- Several start triggers stay in one flowchart; a run starts at the trigger that fired. A start trigger in a place where a run cannot begin is refused (`ELS3-ACTIVITY-GRAPH-START-TRIGGER-MISPLACED`).
- A singleton, correlated singleton, correlation or custom activation strategy is refused (`ELS3-ACTIVITY-WORKFLOW-OPTION-UNSUPPORTED`). Change the definition in Elsa 3 and export again.
- BulkDispatchWorkflows converts. Every conversion warns about the limits (`ELS3-BEHAVIOUR-BULK-DISPATCH-CAPPED`) and about what a child receives (`ELS3-BEHAVIOUR-BULK-DISPATCH-ITEM-INPUTS`). A branch that writes a variable declared outside the activity gets `ELS3-BEHAVIOUR-BULK-DISPATCH-OUTER-WRITE`. A branch that reads the child's result is refused (`ELS3-ACTIVITY-BULK-DISPATCH-CHILD-RESULT-READ`), and so is a target that is not in the import and not published (`ELS3-ACTIVITY-BULK-DISPATCH-TARGET-UNKNOWN`).
- ExecuteWorkflow converts to a Dispatch Workflow that waits (`ELS3-BEHAVIOUR-EXECUTE-WORKFLOW-DURABLE`). A computed target converts with `ELS3-BEHAVIOUR-DISPATCH-TARGET-COMPUTED`.
- Delay converts to Delay with the same duration. The converter does not remove a workaround delay.
- A variable on the Memory storage driver converts to default storage with `ELS3-BEHAVIOUR-MEMORY-STORAGE-PERSISTED`: the value is now stored with the run.
- A script that reads configuration is refused unless the host registers the function (`ELS3-JS-HOST-FUNCTION-MISSING`).
- Converting does not apply the practice.

## Plan items

| Item | Owner |
|---|---|
| List the jobs: selection, work per item, schedule, who gets the result | Workflow engineer, with operations |
| Make each per-item workflow startable on its own, with business outcomes | Workflow engineer |
| Build the selecting activities and the job run record activities | Platform team |
| Replace the trigger workflows by one job workflow per kind of job, with inputs | Workflow engineer |
| Give each item run the item's business key as correlation id and the job reference as an input; a converted dispatch gives it the job run's correlation id | Workflow engineer |
| Create a standalone trigger per schedule and hand pause and enable to operations | Workflow engineer and operations |
| Remove the singleton strategy, the "enabled" checks, the schedule configuration and the workaround delays | Workflow engineer |
| Add the summary step and agree who receives it | Workflow engineer, with operations |

A sound order is: first make the per-item workflows stand on their own, then move one job end to end, and only then replace the remaining triggers.
