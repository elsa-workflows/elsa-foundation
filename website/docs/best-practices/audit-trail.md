# Leave a business audit trail

## Problem

One year after the business issues a policy, someone asks questions. Why did the business accept the application? Who approved the exception? Which acceptance rules applied, and which version of them? Today another person asks: why did a run stop last night?

These questions need different records. The second question is about the run and the host. The host already keeps the data to answer it. The first question is about the business. The organisation must be able to answer it long after the run is gone, in its own system.

If you mix the two, the workflow carries a status object that every step updates. The business record is then the data that the log contains by chance.

## What Elsa 4 does for you

For every run, the host keeps:

- the timeline of the run: which activities started, completed, faulted or were cancelled, in which order and when;
- per activity: its incidents;
- the [incidents](../glossary.md#incident) of the run;
- per user task: who claimed and completed it, the chosen action, and the time.

This is the technical history. By default the host keeps it. The operator can set how long the host keeps finished, cancelled and faulted runs. A question can come a year later. Do not expect that the history is still there then.

## Practice

**The host keeps the technical history. A separate step writes the evidence to the system of record. The step writes it when the business event happens, on every path. The evidence contains the outcome and the configuration that produced it.**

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
| Technical history | Which activity ran, when, with which values; incidents | The operator and the workflow engineer, to know why a run failed | The host, automatically | Set by the operator |
| Configuration used | The configurable parts that a step used: decision table, rule set, service. Each with its version | Compliance, auditors, the business | A recording step | Set by compliance |
| Business outcome | The result of the step, and the data that it changed or the actions that it started | Compliance, auditors, the business | A recording step | Set by compliance |

The configuration used and the business outcome together are the evidence: what the business decided or did, and why.

## Why

- **The technical history ends.** The host removes it after the period that the operator sets. The evidence must stay longer.
- **Not all that a step uses is fixed when the run starts.** A published workflow keeps the versions of its reusable activities and decision tables.
  Other things change while a run waits. The platform team can replace an activity built in code by a newer compatible version. Another system, a setting or a script library can change.
  A run that waits for weeks can meet a different version at a later step than at the first step. Only the step itself knows what it used. See [Keep the contracts a workflow depends on stable](keep-contracts-stable.md).
- **The run may never reach its end.** Someone can cancel a run, or the run can fail halfway. Then evidence that the workflow collects at the end is missing.
- **Evidence from the start or the end cannot tell which step used which version.**

So every step that must give evidence has its own recording step. The recording step records what this step really used.

## Rules

1. **Do not copy what the host keeps.** Do not add a step only to say that the previous step ran.
2. **Record the evidence where it happens, for every outcome.** A recording is a write to the system of record. Draw it as a step directly after the business event: a decision, an approval, an issue, a rejection, a cancellation. If the event has more than one outcome, record each outcome.
3. **Record the outcome and its basis.** The result, the reasons, and every configurable part that produced it, with its name and version. For decisions, see [Make a business decision](decide.md).
4. **Record only a few items, but record them completely.** Record only what the organisation must be able to show. Each recording contains all of these items, not some of them.
5. **Record facts and references, not copies.** The record names the entity and the document, such as the policy and the signed application. It does not contain the full message.
   Record personal data only when the record needs it. Never record a secret. See [Keep large and sensitive values safe](payloads.md).
6. **Keep the evidence as long as compliance demands.** That is the retention of the system of record. It is not the retention of the run history or of the logging of the host.
7. **Log is not the business record.** A Log entry goes to the logging of the host. If a step runs again after a crash, the host can write the entry twice. The operator decides how long the host keeps it.

## In the workflow

1. List the business events that the organisation must be able to show later. Ask a domain expert or the compliance officer. The list is short.
2. For each event, list the configurable parts that the step uses: decision tables, rule sets, services. Each part goes into the recording with its name and version.
3. Add one recording step for each event, on every path where the event can happen. Use the recording activity for your system of record.
   Give it business values: the case, the event, the person or the rule, the configuration used, the reasons.
4. Give the result of the step to the recording step:
   - After **Evaluate Decision**: the decision and the rules that produced it. Also the decision table, with the version that you selected on the step. The result itself has no version number.
   - After a call to another system: the outcome. If the result contains them, also the name and version of the system that answered.
   - After **Create User Task**: the action, the entered reason and the task id.
5. If a recording must not get lost, combine it with the write that it belongs to. If both must succeed or both must fail, put them in one compensation scope. See [Undo partial work](undo-partial-work.md).
6. Use **Log** for operational milestones that operators want to follow. For example: "Renewal job started for 2026-12" and "Renewal job finished: 4,812 renewed, 37 rejected".
   Give it a message with named placeholders, a level and a category. A few per workflow are enough.
7. Do not keep a status object in a variable that every step updates and the last step saves. The timeline already contains the order of the steps. The recordings contain the evidence.

## Building blocks

| Building block | Kind | You need it when |
|---|---|---|
| A recording activity for the system of record, named after the business event or with the event as an input | Activity | A business event must be visible later. Or a script makes a "history" object and sends it at the end |
| The recording activity uses the [operation key](../glossary.md#operation-key) | Activity | Always: a repeated step must not record the event twice |
| Results that name the system that answered and its version, for calls to services and rule engines | Activity | The workflow cannot tell which version of a service or rule set answered |
| A decision activity that returns the rule set, its version and the reasons, when another system makes the decision | Decision activity | A service decides, and the workflow receives only yes or no |
| Host logging sent to places by category, with the run id on every entry | Host setting | Log entries of workflows do not get to the place where the operator looks |
| How long the host keeps run history, and which values it stores | Host setting | The technical history keeps personal data longer than allowed. Or the history is gone before support needs it |
| A link from a business record to the run, such as the run id or correlation id stored with the record | Activity | Nobody can trace a question about a case to the technical history |

When you ask for a recording activity, give the list of business events and the fields that each recording must hold. Also give the system of record that it writes to.

## Elsa 4 capabilities used

- **Run timeline**: every run keeps the order of its steps, their times and their status.
- **Recorded step values and outcomes**: the outcome of each step in the inspection of a run. The inspection also shows its inputs and outputs if you turn on value recording in the **Properties** of the workflow. A Test Run records them without this setting. The host withholds secrets and sensitive values. An Ephemeral run never records inputs and outputs.
- **Incidents**: the failures of a run and their state.
- **Variable changes per step**: when the workflow records values, the inspection of a step lists the variables that it changed. The Variables tab of a run shows the current values. If a write replaces a newer value, the step gets a warning that names both writers.
- **User task history**: person, operation, action and time.
- **[Evaluate Decision](../reference/activities/decisions/evaluate-decision.md)**: the result and the rules that produced it. The host pins the version of the decision table when you publish the workflow.
- **Evaluate Decision on every start**: the step runs in a run that an HTTP Endpoint, an Event, a schedule, a standalone trigger or **Dispatch Workflow** starts. *Not yet run by the default host.*
- **[Log](../reference/activities/primitives/log.md)**: message, level, category, arguments and attributes. The host writes it to its logging with the run id. A failure to write the entry never makes the step fail.
- **[Compensation Scope](../reference/activities/compensation/compensation-scope.md)**: runs the steps inside it. If a later step fails, it undoes the completed ones. *Not yet run by the default host.*

## Checks

- [ ] Every business event on the list of the organisation has a recording step on every path where it can happen.
- [ ] Every recording activity uses the operation key.
- [ ] Every recording contains the outcome and the reasons.
- [ ] Every recording names each configurable part that the step used, with its version.
- [ ] A recording step records evidence after each event, not only at the start or the end of a run.
- [ ] No fact that the organisation must keep is in Log only.
- [ ] No step exists only to say that another step ran.
- [ ] No variable holds a status object that more than one step updates.
- [ ] No recording or Log message contains a secret or a full request.
- [ ] No recording or Log message contains personal data that the record does not need.
