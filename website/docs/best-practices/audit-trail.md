# Leave a business audit trail

## Problem

One year after a policy is issued, someone asks: why was the application accepted? Who approved the exception? Which acceptance rules were used, and which version? Today someone else asks: why did a run stop last night?

These questions need different records. The second question is about the run and the engine. The engine already keeps the data to answer it. The first question is about the business. The organisation must be able to answer it long after the run is gone, in its own system.

When the two are mixed, the workflow carries a status object that every step updates. The business record is then whatever was logged by chance.

## What you get without doing anything

For every run, the engine keeps:

- the timeline of the run: which activities started and completed, in which order, with which outcome;
- per activity: its recorded inputs, outputs and incidents, depending on what the host is set to keep and on your access rights;
- the [incidents](../glossary.md#incident) of the run, and the actions taken on them;
- per variable: the history of its writes;
- per user task: who claimed, reassigned and completed it, the chosen action, and the time.

This is the technical history. It is not kept for ever. Operations sets how long run history is kept and which values are stored at all. Do not assume it is still there when someone asks a question a year later.

## Practice

**The engine keeps the technical history. The evidence is written by a separate step to the system of record. It is written when the business event happens, on every path. It contains the outcome and the configuration that produced it.**

For example, in an insurance company:

```mermaid
flowchart LR
    A[Evaluate acceptance rules] --> B[Record decision:<br/>outcome, rule set and version, reasons]
    B --> C{Accepted?}
    C -->|Yes| D[Issue policy]
    C -->|No| E[Inform applicant]
    D --> F[Record: policy issued]
    E --> G[Record: applicant informed]
```

| Record | What it contains | Who needs it | Who writes it | How long to keep it |
|---|---|---|---|---|
| Technical history | Which activity ran, when, with which values; incidents | Operations and the workflow engineer, to find out why a run failed | The engine, automatically | Set by operations |
| Configuration used | The configurable parts a step used: decision table, rule set, service. Each with its version | Compliance, auditors, the business | A recording step | Set by compliance |
| Business outcome | The result of the step, and the data it changed or the actions it started | Compliance, auditors, the business | A recording step | Set by compliance |

The configuration used and the business outcome together are the evidence: what was decided or done, and why.

## Why

- **The technical history ends.** It is removed after the period operations sets. The evidence must outlive it.
- **Not everything a step uses is fixed when the run starts.** A published workflow keeps the versions of its reusable activities and decision tables. Other things move while a run waits: an activity built in code can be replaced by a newer compatible version, and another system, a setting or a script library can change. A run that waits for weeks can meet a different version at a later step than at the first one. Only the step itself knows what it used. See [Keep the contracts a workflow depends on stable](keep-contracts-stable.md).
- **The end may never come.** A run can be cancelled or fail halfway. Evidence collected at the end is then missing.
- **Evidence collected at the start or the end cannot tell which step used which version.**

So every step that must serve as evidence has its own recording step. It records what this step actually used.

## Rules

1. **Do not copy what the engine keeps.** Do not add a step only to say that the previous step ran.
2. **Record the evidence where it happens, for every outcome.** A recording is a write to the system of record. Draw it as a step directly after the business event: a decision, an approval, an issue, a rejection, a cancellation. If the event has more than one outcome, record each outcome.
3. **Record the outcome and what it is based on.** The result, the reasons, and every configurable part that produced it, with its name and version. For decisions, see [Make a business decision](decide.md).
4. **Record only a few items, but record them completely.** Record only what the organisation must be able to show. Each recording contains all of these items, not some of them.
5. **Record facts and references, not copies.** The record names the entity and the document, such as the policy and the signed application. It does not contain the full message. Record personal data only when the record needs it. Never record a secret. See [Handle large or sensitive values](payloads.md).
6. **Keep the evidence as long as compliance requires.** That is the retention of the system of record. It is not the retention of the run history or of the host's logging.
7. **Log is not the business record.** A Log entry goes to the logging of the host. It can be written twice when a step is repeated after a crash. Operations decides how long it is kept.

## In the workflow

1. List the business events that the organisation must be able to show later. Ask a domain expert or the compliance officer. The list is short.
2. For each event, list the configurable parts the step uses: decision tables, rule sets, services. Each goes into the recording with its name and version.
3. Add one recording step for each event, on every path where the event can happen. Use the recording activity for your system of record. Give it business values: the case, the event, the person or the rule, the configuration used, the reasons.
4. Pass the result of the step to the recording step:
   - After **Evaluate Decision**: the decision, the rules that produced it, and the decision table with the version you selected on the step. The result itself carries no version number.
   - After a call to another system: the outcome, and the name and version of what answered, if the result contains them.
   - After **Create User Task**: the action, the entered reason and the task id.
5. If a recording must not be lost, combine it with the write it belongs to. If both must succeed or both must fail, put them in one compensation scope. See [Undo partial work](undo-partial-work.md).
6. Use **Log** for operational milestones that operators want to follow. For example: "Renewal job started for 2026-12" and "Renewal job finished: 4,812 renewed, 37 rejected". Give it a message with named placeholders, a level and a category. A few per process are enough.
7. Do not keep a status object in a variable that every step updates and the last step saves. The timeline already contains the order of the steps. The recordings contain the evidence.

## Building blocks

| Building block | Kind | You need it when |
|---|---|---|
| A recording activity for the system of record, named after the business event or with the event as an input | Activity | A business event must be shown later, or a script builds a "history" object and sends it at the end |
| The recording activity uses the [operation key](../glossary.md#operation-key) | Activity | Always: a repeated step must not record the event twice |
| Results that name what answered and its version, for calls to services and rule engines | Activity | The workflow cannot tell which version of a service or rule set answered |
| A decision activity that returns the rule set, its version and the reasons, when another system makes the decision | Decision activity | A service decides and the workflow receives only yes or no |
| Host logging routed by category, with the workflow instance id on every entry | Host setting | Log entries of processes do not reach the place where operations looks |
| How long run history is kept, and which values are stored | Host setting | The technical history keeps personal data longer than allowed, or is gone before support needs it |
| A link from a business record to the run, such as the run id or correlation id stored with the record | Activity | A question about a case cannot be traced to the technical history |

When you ask for a recording activity, give the list of business events, the fields each recording must hold, and the system of record it writes to.

## Elsa 4 capabilities used

- **Run timeline and activity records**: every run keeps the order of its steps, their inputs, outputs and outcomes.
- **Incidents**: the failures of a run, their state and the actions taken.
- **Variable write history**: every applied write per variable, with the step that wrote it.
- **User task history**: person, operation, action and time.
- **[Evaluate Decision](../reference/activities/runtime/evaluate-decision.md)**: the result and the rules that produced it. The decision table version is pinned when the workflow is published.
- **[Log](../reference/activities/primitives/log.md)**: message, level, category, arguments and attributes. Written to the host's logging with the workflow instance id. A Log step never fails its workflow.
- **[Compensation Scope](../reference/activities/compensation/compensation-scope.md)**: runs the steps inside it and undoes the completed ones when a later step fails. *Not yet run by the default host.*

## Checks

- [ ] Every business event on the organisation's list has a recording step on every path where it can happen.
- [ ] Every recording activity uses the operation key.
- [ ] Every recording contains the outcome and the reasons.
- [ ] Every recording names each configurable part the step used, with its version.
- [ ] Evidence is recorded after each event, not only at the start or the end of a run.
- [ ] No fact that must be kept is recorded only with Log.
- [ ] No step exists only to say that another step ran.
- [ ] No variable holds a status object that more than one step updates.
- [ ] No recording or Log message contains a secret or a full request.
- [ ] No recording or Log message contains personal data that the record does not need.
