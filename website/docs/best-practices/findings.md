# Findings: where the guide works around the product

This file belongs to the best-practices guide and is kept for its maintainers. It is not a page of the guide and is not in the table of contents.

The guide evolves with the product. Every page was checked against the Elsa 4 source. Where a practice needs something that Elsa 4 does not offer yet, the page gives that work to the .NET engineer, and the gap is noted here. That a page asks more of the .NET engineer today than it will later is normal.

This is a record, not a plan. No work is scheduled from it and no issues are filed for it. When the product gains one of these capabilities, update the page named in the row so that the work moves from the .NET engineer to the product, and remove the row.

Add a row whenever writing or changing a page turns up a new gap.

Everything here was read from source and docs at the time of writing. Nothing was run.

## 1. Designed, and refused by the default engine

These capabilities exist in Elsa 4. The default engine refuses them when a workflow is published, or does not act on them. The guide describes them as designed.

| Capability | Pages that rest on it |
|---|---|
| Compensation Scope, Compensate, Confirm | `undo-partial-work.md`, `protect-an-entity.md`, `fail-and-reject.md` |
| A custom activity with a connection or credential input | `call-a-system.md` |
| A custom activity that waits or takes child activities | `people-in-the-process.md` (the check for a different person) |
| Correlation id on Event, Publish Event and Dispatch Workflow | `wait-for-an-event.md`, `carry-context.md`, `hand-off-between-domains.md` |
| Match deadline on Event; Local event on Publish Event | `wait-for-an-event.md` |
| Authorize, Policy, request timeout, size limit and background response on HTTP Endpoint | `control-access.md`, `expose-http-api.md` |
| Bulk Dispatch Workflows | `process-many-items.md`, `parallel-work.md` |
| The workflow's incident strategy, incidents on a run, retry of a faulted step | `fail-and-reject.md`, `operate-and-recover.md` |

## 2. Access

| Not offered yet | What the page does instead | Page |
|---|---|---|
| A pick list on the HTTP Endpoint's Policy input | The process engineer types the policy; a pipeline check compares it with the agreed list | `control-access.md` |
| A check at publication for an unknown policy, for Authorize on without a policy, and for a policy with Authorize off | The same checks run as a script in review and in the pipeline | `control-access.md` |
| A host setting that requires authorization on endpoints, with an allow list | A list of public endpoints kept beside the access matrix | `control-access.md` |
| Named caller facts: a workflow input filled from a claim of the authenticated caller | The .NET engineer builds an intake that sets the facts as workflow inputs | `caller-identity.md` |
| The acting user among the results of a user task | A check activity from the .NET engineer | `people-in-the-process.md`, `control-access.md` |
| Access to one workflow, one decision table or one connection | Separate tenants | `control-access.md` |

## 3. Waiting, deadlines and people

| Not offered yet | What the page does instead | Page |
|---|---|---|
| A wait that ends on an event or a deadline, whichever comes first, with the other cancelled | Two parallel paths; the system that owns the item decides which one acts | `deadlines.md` |
| A due date, timeout and escalation on Create User Task | A deadline path beside the task | `people-in-the-process.md`, `deadlines.md` |
| Keeping an event that arrives before its wait exists | Start the wait before asking; make the answer re-requestable; recover through the deadline path | `wait-for-an-event.md` |

## 4. Operating and changing

| Not offered yet | What the page does instead | Page |
|---|---|---|
| A retry policy with back-off for technical failures | The .NET engineer builds retrying into each activity | `operate-and-recover.md` |
| An operator action to cancel a run | Deleting the run | `operate-and-recover.md` |
| A metric or notification for faults, incidents and parked runs | The .NET engineer raises alerts from logs | `operate-and-recover.md` |
| Moving a run in flight to a newer version | Operations lets runs finish, or ends and restarts them | `change-a-running-process.md` |
| A report of open runs per workflow version | A query by the .NET engineer | `change-a-running-process.md` |
| Import and file reconciliation for decision tables and reusable activities | Promotion by hand, or tooling from the .NET engineer | `change-a-running-process.md` |

## 5. Measuring, reading and testing

| Not offered yet | What the page does instead | Page |
|---|---|---|
| The business result of a run (outcome, reason) in the run dataset | A step writes the result to the system of record; measures are taken there | `measure-the-process.md` |
| Measures per step or milestone, and an export for process mining | Run-level figures only; the rest from the system of record | `measure-the-process.md` |
| A style check at publication: names, size, depth | A pipeline check from the .NET engineer | `readable-diagram.md` |
| An owner field on a workflow | A tag and the description | `scope-a-process.md` |
| A runner for scenario tests of a workflow, with stand-ins and path coverage | A test set-up from the .NET engineer | `test-and-mock.md` |
| Opening a decision table from the Evaluate Decision activity in Studio | The process engineer opens it in Decisions by name | `decide.md` |

## 6. Statements still to be tried

These are on pages as fact, read from source, and have not been tried on a running host.

| Statement | Page |
|---|---|
| A policy written as `Elsa.Permission:` followed by a permission is checked against the caller's permissions | `control-access.md` |
| A role can hold a permission that the .NET engineer registers for the business | `control-access.md` |
| Evaluate Decision works in a run that an HTTP endpoint or a trigger started | `decide.md`, `caller-identity.md` |
| An event with a correlation id resumes only the run that waits with the same id | `wait-for-an-event.md` |
| An operator can retry a faulted step in Studio | `operate-and-recover.md` |
| Publishing an earlier saved version again brings it back | `change-a-running-process.md` |
| The reserve-and-release pattern with a first step that only carries the undo | `protect-an-entity.md` |
| The two-path deadline pattern | `deadlines.md` |
| The outer workflow that always reports its result | `notify-the-caller.md` |
