# Migrating from Elsa 3: analyse your setup

Converting Elsa 3 workflows gives you Elsa 4 workflows with the same shape. They run, and they carry every workaround they had. This part of the guide helps you decide what to change on the way, so that the migration ends with workflows that read as your business procedures.

The practices themselves are on the pages of the main guide. Each page here mirrors one of them: it shows the typical Elsa 3 shape, how to find it in an export, what the converter does with it, and what to put in your plan.

## Why analyse first

In one analysed setup of 220 definitions:

- about 65% of the 4,108 activities were not business steps. They moved data, joined paths, signalled errors or prepared calls;
- the largest definition had 169 activities for about 6 business steps;
- the longest chain of definitions that call each other was 12 deep;
- 38% of the scripts of 100 characters or more were exact copies of another script;
- about 20 definitions existed only to wrap one call to another system;
- copies of the same process had drifted apart in more than a dozen behaviours, and the drift had produced defects nobody had noticed.

A conversion alone would have moved all of that to Elsa 4 unchanged. What a readable diagram looks like instead is on [Draw a diagram people can read](../readable-diagram.md).

## Step 1: take stock

From an export of your definitions, record per definition:

- its name, whether it is usable as an activity, its triggers;
- its inputs, outputs and outcomes;
- the count of activities per type;
- the definitions it calls, and how: as an activity, by dispatch, by execute, by bulk dispatch;
- the size of its scripts.

Count a call to a reusable definition even when the call site carries no version. Older definitions leave it out, and a count that skips them comes out too low.

## Step 2: draw the call graph

List who calls whom. From it you read:

- the entry points: definitions that nothing calls;
- the most-called definitions. These are the first candidates for an activity in code;
- the longest chain of calls, and how many definitions one request can reach;
- definitions that nothing calls and nothing triggers. Check before you call them dead: a target can be computed at run time or named in configuration.

## Step 3: measure what the diagrams are made of

Group every activity by its purpose:

| Group | Typical Elsa 3 activity types | Guide page |
|---|---|---|
| Moving data | Set Variable, Set Output, scripts that copy | [Keep process context](carry-context.md), [Map data](transform-data.md) |
| Graph mechanics | Start, End, joins, containers | [Do work in parallel](../parallel-work.md) |
| Signalling errors | Fault, Complete with a failure outcome, hand-written error responses, dispatch to an incident workflow | [Failure and rejection](fail-and-reject.md) |
| Preparing calls | Configuration lookups, token requests, raw HTTP requests | [Calls to other systems](call-a-system.md) |
| Calls to other definitions | Reusable definitions, dispatch, execute | [Sub-processes](compose.md) |
| Decisions | Decision, Switch | [Business decisions](decide.md) |
| Business steps | Custom activities that validate, transform, calculate | the page for that problem |

The share of the first four groups is your measure of how far the diagrams are from the business procedures.

Then measure the scripts: how many are exact copies, and which ones are copied most. The most-copied scripts become shared functions; see [Map data](transform-data.md) and [Configuration](configuration.md).

## Step 4: find the shapes

Go through the mirror pages and search your export for each shape. Record every find with the definition it is in. The pages are:

- Entering and leaving: [HTTP APIs](expose-http-api.md), [Input validation](validate-input.md), [Reporting the result](notify-the-caller.md).
- Access: [Access to processes](control-access.md), [The caller's identity](caller-identity.md).
- Working with other systems: [Calls to other systems](call-a-system.md), [Mapping data](transform-data.md), [Hand-offs between domains](hand-off-between-domains.md).
- Deciding: [Business decisions](decide.md), [Variation per product](vary-per-product.md).
- Structure: [Sub-processes](compose.md), [Process context](carry-context.md), [Configuration](configuration.md), [Large and sensitive values](payloads.md).
- When things go wrong: [Failure and rejection](fail-and-reject.md), [Undoing partial work](undo-partial-work.md), [Protecting an entity](protect-an-entity.md), [Repeated requests](repeat-safely.md).
- Volume and people: [Many items](process-many-items.md), [People in the process](people-in-the-process.md).
- Keeping track: [Audit trail](audit-trail.md), [Testing and mocking](test-and-mock.md).

Some problems leave no shape to search for, because Elsa 3 setups often solved them outside the engine. If your workflows poll, end and get re-submitted, or use very short delays, look at [Wait for something outside the workflow](../wait-for-an-event.md), [Act when something takes too long](../deadlines.md), [Do work in parallel](../parallel-work.md) and [Keep a process alive for days or months](../long-running-process.md).

## Step 5: look for defects while you are there

Copies drift. A search by script finds four kinds of defect that are worth fixing before you migrate, because converting preserves them:

- an outcome that a definition declares and no path ever completes with;
- a script that reads a variable the definition does not declare, often on an error path that has never run;
- an HTTP response whose status contradicts its body;
- a credential in the default value of a variable.

## Step 6: sort every definition

Give each definition one of four destinations:

| Destination | Meaning | Who acts |
|---|---|---|
| Stays a workflow | It holds a business procedure. Convert it, then apply the practices | Workflow engineer |
| Becomes an activity | It is a technical capability wrapped in a workflow | Platform team |
| Becomes configuration or data | It exists to pass constants or to select a variant | Workflow engineer and platform team |
| Leaves the engine | It holds no process: a query, documentation, test tooling | Architect |

Do not sort by name or folder. Sort by what the definition contains: a decision on business data, an order of business steps, or neither.

## Step 7: write the plan

Each mirror page ends with plan items and an owner. Collect the items for the shapes you found. A sound overall order is:

1. Connections and secrets, so that converted workflows can run.
2. The activities in code, most-called first.
3. Failure handling, because it removes the most boxes and most of the joins.
4. Decisions, starting with the ones the business changes most often.
5. Everything else, one process at a time, each with its own test.

Convert early and often during all of this. The converter's findings tell you which definitions need attention first.
