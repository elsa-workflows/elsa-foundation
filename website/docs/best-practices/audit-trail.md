---
id: audit-trail
title: Leave a business audit trail
principles: [diagram-is-the-procedure, activity-is-a-technical-capability, pass-data-narrowly]
capabilities: [run-timeline, run-history, incidents, variable-write-history, user-task-history, evaluate-decision, log]
evidence: field
---

# Leave a business audit trail

## Problem

A year after a policy was issued, someone asks why the application was accepted, who approved the exception, and which version of the acceptance rules applied. Another person asks today why a run stopped last night.

These are two different questions with two different records. The second is answered by what the engine keeps about a run. The first is not: the organisation must be able to answer it long after the run is gone, in its own system and in its own words. When the two are mixed, the workflow carries a status object that every step updates, and the business record is whatever happened to be logged.

## Practice

**The engine keeps the technical history of a run. The business record is written by an explicit step, to the system of record, at the moments the business cares about.**

```mermaid
flowchart LR
    A[Evaluate acceptance rules] --> B[Record decision:<br/>outcome, rule version, reasons]
    B --> C{Accepted?}
    C -->|Yes| D[Issue policy]
    C -->|No| E[Inform applicant]
    D --> F[Record: policy issued]
```

"Record decision" is a step that a reader of the diagram can see. It writes who or what decided, the answer, the version of the rules and the reasons. Everything else about the run, such as which step ran when and with which values, is already kept without a step.

Four rules follow:

1. **Do not rebuild what the engine keeps.** No step exists only to note that the previous step ran.
2. **A business record is a write to the system of record, drawn as a step.** It is placed where the business event happens: a decision, an approval, an issue, a rejection.
3. **Record a decision with its explanation.** The answer, the rule set and its version, and the rules that produced the answer. See [Make a business decision](decide.md).
4. **Record facts and references, not copies.** The record names the policy and the document; it does not hold the whole message. Personal data is recorded only where the record needs it. See [Handle large or sensitive values](payloads.md).

## In the workflow

1. Learn what you get without doing anything. For every run the engine keeps:
   - the timeline of the run: which activities started and completed, in which order, with which outcome;
   - per activity, its recorded inputs, outputs and incidents, as far as the capture settings of the host and your access allow;
   - the incidents of the run, with what was done about them;
   - per variable, the history of its writes;
   - per user task, who claimed, reassigned and completed it, with the chosen action and the time.
2. List the business events the organisation must be able to show later. Ask a domain expert or the compliance officer. It is a short list.
3. Draw one recording step at each of these events. Use the recording activity for your system of record and give it business values: the case, the event, the person or the rule, the reasons.
4. After **Evaluate Decision**, pass the decision, its version and the responsible rules to the recording step. After **Create User Task**, pass the action, the entered reason and the id of the task.
5. Put a recording step that must not be lost together with the write it belongs to. When both must happen or neither, they are steps of one compensation scope. See [Undo partial work](undo-partial-work.md).
6. Use **Log** for operational milestones that people who run the system want to follow, such as "Renewal job started for 2026-12" and "Renewal job finished: 4,812 renewed, 37 rejected". Give it a message with named placeholders, a level and a category. A handful per process is enough.
7. Do not keep a status object in a variable that every step updates and the last step saves. The timeline already holds the order of the steps, and the business record holds the events.

Log is not the business record. A log entry goes to the logging of the host, it can be written twice when a step is repeated after a crash, and how long it is kept is a setting of operations. Do not put personal data or a secret in a log message.

## Provided by the .NET engineer

| What | Why |
|---|---|
| A recording activity for the system of record, named after the business event or with the event as an input | So the business record is one visible step with business values |
| That activity written to use the operation key | So a repeated step does not record the event twice |
| A decision activity that returns the rule set, its version and the reasons, where a decision is made by another system | So the explanation can be recorded |
| The logging of the host routed by category, with the workflow instance id kept on every entry | So Log entries of processes end up where operations looks |
| Capture and retention settings for run history that match the data rules of the organisation | So the technical history does not keep personal data longer than allowed |
| A way to get from a business record to the run, for example the run id or the correlation id stored with the record | So a question about a case leads to the technical history while it exists |

Signs that something is missing:

- A workflow builds a "history" or "timeline" object in a script and sends it somewhere at the end.
- A decision is made by a service and the workflow receives only yes or no.
- A Log step is used to keep something that must be shown to a regulator.

## Elsa 4 capabilities used

- **Run timeline and history**: the committed activity events of a run, in Studio and through the API.
- **Activity inspection**: recorded inputs, outputs, outcomes and incidents per activity execution.
- **Incidents**: the failures of a run, their state and the actions taken.
- **Variable write history**: every applied write per variable, with the step that wrote it.
- **User task history**: person, operation, action and time.
- **Evaluate Decision**: the result with the rules responsible for it; published decision versions do not change.
- **Log**: message, level, category, arguments and attributes, written to the logging of the host with the workflow instance id. A Log step never fails its workflow.

## Signs it is going wrong

- A Log or a "write history" step after every activity.
- One large object that travels through all steps and collects statuses, ids and errors.
- The business record is switched on and off by a flag.
- A recording step exists on the successful path and is absent on the rejection path.
- The reason for a decision cannot be found a month later.
- Full requests with personal data in log messages.

## Checks

- [ ] Every business event on the organisation's list has a recording step on every path where it can happen.
- [ ] Every recorded decision includes the rule set, its version and the reasons.
- [ ] No step exists only to note that another step ran.
- [ ] No variable holds a status object that is updated by more than one step.
- [ ] No Log message contains personal data, a secret or a whole request.
- [ ] No fact that must be kept is recorded only with Log.
- [ ] Every recording activity uses the operation key.
