# Findings: where the guide works around the product

This file belongs to the best-practices guide. It is for the maintainers of the guide. It is not a page of the guide, and it is not in the table of contents.

The guide changes with the product. The maintainers checked every page against the Elsa 4 source. Sometimes a practice needs a capability that Elsa 4 does not offer yet. Then the page gives that work to the platform team as a building block, and this file records the gap. It is normal that a page asks more of the platform team today than later.

This file is a record, not a plan. Nobody schedules work from it or files issues for it. When the product gets one of these capabilities, update the page in the row. Then the work moves from the platform team to the product. Remove the row.

When you write or change a page and find a new gap, add a row.

The maintainers read all of this from the source and the docs when they wrote it. They ran nothing. The last check of section 1 against `main` was on 2026-12-14.

## 1. Designed, and refused by the default host

These capabilities exist in Elsa 4. The default host refuses them when you publish a workflow, or does not act on them, even when their module is composed. The guide describes them as designed. It marks each one on the page with *Not yet run by the default host*.

| Capability | Pages that rest on it |
|---|---|
| Compensation Scope, Compensate, Confirm | `undo-partial-work.md`, `protect-an-entity.md`, `fail-and-reject.md`, `notify-the-caller.md`, `operate-and-recover.md`, `audit-trail.md` |
| Authorize and Policy on HTTP Endpoint | `control-access.md`, `expose-http-api.md`, `caller-identity.md` |
| Bulk Dispatch Workflows | `process-many-items.md`, `parallel-work.md` |
| A Delay with a computed duration, from a named setting or a value of the case | `deadlines.md`, `test-and-mock.md` |
| An input of Create User Task that comes from the data of the run | `people-in-the-process.md`, `scope-a-process.md` |
| A scope activity with child activities that has a connection or credential input | `protect-an-entity.md`, `fail-and-reject.md` |
| Dispatch target pinning: a caller keeps the target version that was published with it | `vary-per-product.md`, `change-a-running-process.md`, `keep-contracts-stable.md`, `compose.md`, `process-many-items.md`, `configuration.md` |
| Evaluate Decision inputs from a variable, a step result or an expression | `decide.md`, `caller-identity.md` |
| Variables declared on a container | `carry-context.md` |
| Needs attention and the Incident health filter on the list of runs | `operate-and-recover.md`, `measure-the-process.md` |
| Retry on an incident: a faulted run waits at the failed step for an operator | `operate-and-recover.md` |
| Send HTTP Request with an OAuth 2 connection | `call-a-system.md` |
| The Workflow run health widget | `measure-the-process.md` |
| The Issues tab: the incidents of a run in one list, with a suggested next step | `operate-and-recover.md`, `long-running-process.md` |
| A record of who did an operator action, when and why | `operate-and-recover.md` |
| Variable write history and overwrites in the Variables tab | `audit-trail.md`, `carry-context.md`, `parallel-work.md` |
| Recorded step values and outcomes in the inspection of a run | `audit-trail.md`, `measure-the-process.md`, `test-and-mock.md`, `carry-context.md` |
| The persistence mode of the workflow for a run that starts from an HTTP Endpoint, a Cron or Timer in the diagram, or Dispatch Workflow | `long-running-process.md` |
| Input checks and defaults when Dispatch Workflow, an HTTP Endpoint or an Event starts a workflow | `validate-input.md` |
| A correlation id in a start request through the runtime API | `carry-context.md` |
| Evaluate Decision in a run that an HTTP Endpoint, an Event, a schedule, a standalone trigger or Dispatch Workflow starts | `decide.md`, `vary-per-product.md`, `scope-a-process.md`, `audit-trail.md`, `people-in-the-process.md`, `caller-identity.md`, `configuration.md`, `change-a-running-process.md` |
| Reassign a user task | `people-in-the-process.md`, `deadlines.md` |
| Incident strategies other than Fault and ContinueWithIncidents | `fail-and-reject.md`, `operate-and-recover.md` |

## 2. Access

| Not offered yet | What the page does instead | Page |
|---|---|---|
| A pick list on the Policy input of HTTP Endpoint | The workflow engineer types the policy. A check in the pipeline compares it with the agreed list | `control-access.md` |
| A check at publication for an unknown policy, for Authorize on without a policy, and for a policy with Authorize off | A script does the same checks in review and in the pipeline | `control-access.md` |
| A host setting that makes authorization mandatory on endpoints, with an allow list | A list of public endpoints next to the access matrix | `control-access.md` |
| Named caller facts: a workflow input that gets its value from a claim of the authenticated caller | The platform team builds an intake that sets the facts as workflow inputs | `caller-identity.md` |
| The acting user among the results of a user task | A check activity from the platform team | `people-in-the-process.md` |
| Access to one workflow, one decision table or one connection | Separate tenants | `control-access.md` |

## 3. Waiting, deadlines and people

| Not offered yet | What the page does instead | Page |
|---|---|---|
| A way in Studio to let the first of two paths cancel the other, so that a wait ends on an event or a deadline, whichever comes first. The kernel has the First Wins gateway, but Studio cannot set it | Two parallel paths. The system that owns the item decides which path acts | `deadlines.md` |
| A business calendar (working days, holidays) for Delay and for deadlines | Periods in working days are named settings that the platform team converts | `deadlines.md` |
| A due date, timeout and escalation on Create User Task | A deadline path next to the task | `people-in-the-process.md`, `deadlines.md` |
| To keep an event that arrives before its wait exists | Start the wait before you ask. Make it possible to ask for the answer again. Recover through the deadline path | `wait-for-an-event.md` |

## 4. Operating and changing

| Not offered yet | What the page does instead | Page |
|---|---|---|
| A retry policy with back-off for technical failures | The platform team builds retries into each activity | `operate-and-recover.md` |
| A metric or notification for faults, incidents and parked runs | The platform team raises alerts from logs | `operate-and-recover.md` |
| To move a run in flight to a newer version | The operator lets runs complete, or ends them and starts them again | `change-a-running-process.md` |
| A report of open runs for each workflow version | A query by the platform team | `change-a-running-process.md` |
| Import of a DMN file as a new version of an existing decision table, and file reconciliation for decision tables | Promotion by hand, or tools from the platform team | `change-a-running-process.md` |

## 5. Measuring, reading and testing

| Not offered yet | What the page does instead | Page |
|---|---|---|
| The business result of a run (outcome, reason) in the run dataset | A step writes the result to the system of record. The measures come from there | `measure-the-process.md` |
| Measures for each step or milestone, and an export for process mining | Only figures for each run. The rest comes from the system of record | `measure-the-process.md` |
| A style check at publication: names, size, depth | A pipeline check from the platform team | `readable-diagram.md` |
| An owner field on a workflow | A tag and the description | `scope-a-process.md` |
| A runner for scenario tests of a workflow, with stand-ins and path coverage | A test configuration from the platform team | `test-and-mock.md` |
| To open a decision table from the Evaluate Decision activity in Studio | The workflow engineer opens it by name in Decisions | `decide.md` |

## 6. Statements still to be tried

The pages give these statements as fact. The maintainers read them from the source. Nobody has tried them on a host yet.

| Statement | Page |
|---|---|
| The host checks a policy of the form `Elsa.Permission:` in host code against the permissions of the caller | `control-access.md` |
| A role can hold a permission that the platform team registers for the business | `control-access.md` |
| An event with a correlation id resumes only the run that waits with the same id | `wait-for-an-event.md` |
| When you publish an earlier saved version again, it becomes the current version again | `change-a-running-process.md` |
| The reserve-and-release pattern with a first step that only holds the undo | `protect-an-entity.md` |
| The two-path deadline pattern | `deadlines.md` |
| The outer workflow that always reports its result | `notify-the-caller.md` |

## 7. Evidence and contracts

| Not offered yet | What the page does instead | Page |
|---|---|---|
| The decision table version in the result of Evaluate Decision | The step that records takes the version that is selected on the step | `audit-trail.md` |
| Evidence as a host feature. A step marked as evidence writes the event, the outcome, the used configuration with versions, the reasons and references to the case. It does this for every outcome, with the operation key | A step that records after every business event, on every path | `audit-trail.md` |
| A list of which published workflows use which setting, script function, connection and event | The description of the workflow lists them. A report from the platform team | `keep-contracts-stable.md` |
| A check at publication that a script reads only declared fields of a step result, also through a variable that holds a copy | A check in review | `keep-contracts-stable.md` |
| A pick list of published workflows when you make a row of a product table | A pick list from the platform team | `vary-per-product.md` |
