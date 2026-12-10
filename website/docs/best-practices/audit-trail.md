# Leave a business audit trail

## Problem

One year after a policy is issued, someone asks: why was the application accepted? Who approved the exception? Which acceptance rules were used, and which version? Today someone else asks: why did a run stop last night?

These questions need different records. The second question is about the run and the engine. The engine already keeps the data to answer it. The first question is about the business. The organisation must be able to answer it long after the run is gone, in its own system.

When the two are mixed, the workflow carries a status object that every step updates. The business record is then whatever was logged by chance.

## Three kinds of record

| Record | What it contains | Who needs it | Who writes it | How long to keep it |
|---|---|---|---|---|
| Technical history | Which activity ran, when, with which values; incidents and exceptions | Operations and engineers, to debug the run and the engine | The engine, automatically | Set by operations |
| Configuration used | The configurable parts the process used: rule set, decision table, reference table, service. Each with its version | Compliance, auditors, the business | A recording step | Set by compliance |
| Business outcome | The result of the process, and the data it changed or the actions it started | Compliance, auditors, the business | A recording step | Set by compliance |

Use the technical history to find out why a run or the engine failed. The configuration used and the business outcome together are the evidence: what was decided or done, and why.

## Practice

**The engine keeps the technical history. The evidence is written by a separate step to the system of record. It is written when the event happens, on every path. It contains the outcome and the configuration that produced it.**

```mermaid
flowchart LR
    A[Evaluate acceptance rules] --> B[Record decision:<br/>outcome, rule set and version, reasons]
    B --> C{Accepted?}
    C -->|Yes| D[Issue policy]
    C -->|No| E[Inform applicant]
    D --> F[Record: policy issued]
    E --> G[Record: applicant informed]
```

"Record decision" is a step that is visible in the diagram. It writes who or what made the decision, the result, the reasons, and the rule set with its version. The engine already keeps everything else, for example which step ran when and with which values. No step is needed for that.

### Why each step records its own evidence

A process can run for weeks or months. During that time, a new version of a decision table, reference table or service can be published. The run can also be migrated to a new version of the workflow. Steps after that point use the new version.

So you cannot collect the evidence once, at the start or at the end:

- At the start, you do not know which versions later steps will use.
- The end may never happen, because the run is cancelled or fails.
- At the end, you cannot tell which version was used by which step.

Therefore, every step that must serve as evidence has its own recording step. It records the versions that this step actually used.

### Option: return the version in the result

One option to consider is to make the version used part of the result. A decision table then returns the decision and the version of the table that produced it. No extra step is needed to find out which version was used.

This can be extended to a general integration convention. Every service call, plugin execution and reference table lookup then returns, in its result:

- the outcome;
- the name of what answered;
- the version that answered.

The recording step then takes the version directly from the result of the step it records.

### Rules

1. **Do not copy what the engine keeps.** Do not add a step only to say that the previous step ran.
2. **Record the evidence where it happens, for every outcome.** A recording is a write to the system of record. Draw it as a step directly after the business event: a decision, an approval, an issue, a rejection, a cancellation. If the event has more than one outcome, record each outcome.
3. **Record the outcome and what it is based on.** The result, the reasons, and every configurable part that produced it, with name and version. For decisions, see [Make a business decision](decide.md).
4. **Record only a few items, but record them completely.** Record only what the organisation must be able to show. Each recording contains all of these items, not some of them.
5. **Record facts and references, not copies.** The record names the policy and the document. It does not contain the full message. Record personal data only when the record needs it. Never record a secret. See [Handle large or sensitive values](payloads.md).
6. **Keep the evidence as long as compliance requires.** This is the retention of the system of record. It is not the retention of the engine's run history or of the host's logging.

## In the workflow

1. Know what you get automatically. For every run, the engine keeps:
   - the timeline of the run: which activities started and completed, in which order, with which outcome;
   - per activity: its recorded inputs, outputs and incidents, depending on the capture settings of the host and your access rights;
   - the incidents of the run, and the actions taken on them;
   - per variable: the history of its writes;
   - per user task: who claimed, reassigned and completed it, the chosen action, and the time.

   Also know how long you can access it. Run history is removed after the retention period that operations sets, and the capture settings decide what is stored at all. Agree this period with the people who need the history, such as support, operations and compliance. Do not assume the history is still there when someone asks a question later. If something must be available longer, record it in the system of record.
2. List the business events that the organisation must be able to show later. Ask a domain expert or the compliance officer. The list is short.
3. For each event, list the configurable parts the step uses: decision tables, reference tables, rule sets, services. Each of these goes into the recording with its version.
4. Add one recording step for each event, on every path where the event can happen. Use the recording activity for your system of record. Give it business values: the case, the event, the person or the rule, the configuration used, the reasons.
5. Pass the result of the step to the recording step. After **Evaluate Decision**, this is the decision, the table version and the rules that produced it. After a service call, plugin execution or reference table lookup, this is the outcome with the name and version that answered, if the result contains them. After **Create User Task**, this is the action, the entered reason and the task id.
6. If a recording must not be lost, combine it with the write it belongs to. If both must succeed or both must fail, put them in one compensation scope. See [Undo partial work](undo-partial-work.md).
7. Use **Log** for operational milestones that operators want to follow. For example: "Renewal job started for 2026-12" and "Renewal job finished: 4,812 renewed, 37 rejected". Give it a message with named placeholders, a level and a category. A few per process is enough.
8. Do not keep a status object in a variable that every step updates and the last step saves. The timeline already contains the order of the steps. The recordings contain the evidence.

Log is not the business record:

- A log entry goes to the logging of the host.
- A log entry can be written twice when a step is repeated after a crash.
- How long a log entry is kept is decided by operations.

Do not put personal data or secrets in a log message.

## Provided by the .NET engineer

| What | Why |
|---|---|
| A recording activity for the system of record, named after the business event or with the event as input | The evidence is one visible step with business values |
| The recording activity uses the operation key | A repeated step does not record the event twice |
| A way to know the name and version that answered a decision table, service call, plugin execution or reference table lookup, for example by returning it in the result | The configuration used can be recorded with the outcome |
| A decision activity that returns the rule set, its version and the reasons, when another system makes the decision | The basis of the decision can be recorded |
| Host logging routed by category, with the workflow instance id on every entry | Log entries from processes go where operations looks |
| Capture and retention settings for run history that match the data rules of the organisation | The technical history does not keep personal data longer than allowed |
| A link from a business record to the run, for example the run id or correlation id stored with the record | A question about a case leads to the technical history, as long as it exists |

## Elsa 4 capabilities used

- **Run timeline and history**: the committed activity events of a run, in Studio and through the API.
- **Activity inspection**: recorded inputs, outputs, outcomes and incidents per activity execution.
- **Incidents**: the failures of a run, their state and the actions taken.
- **Variable write history**: every applied write per variable, with the step that wrote it.
- **User task history**: person, operation, action and time.
- **Evaluate Decision**: the result and the rules that produced it. Published decision versions do not change.
- **Log**: message, level, category, arguments and attributes. Written to the host's logging with the workflow instance id. A Log step never fails its workflow.

## Open: evidence as an engine feature

Today, the process engineer must add a recording step for every event, on every path. Every recording has the same small shape: the event, the outcome, the configuration used with versions, the reasons, and references to the case. This makes it a candidate for an engine feature: an activity is marked as evidence, and for every outcome it writes this record to the system of record, using the operation key. This still needs to be designed. Until then, the recording step is added by hand.

## Signs it is going wrong

**The process engineer changes the workflow when:**

- a Log or "write history" step follows every activity, or one status object collects statuses, ids and errors through all steps;
- evidence is collected at the start or end of the run, turned on by a flag, or missing on the rejection or cancellation path;
- a recording has no versions or no reasons, so a decision cannot be explained one month later;
- log messages contain full requests or personal data.

**The .NET engineer adds a capability when:**

- a script builds a "history" object and sends it at the end;
- a service returns only yes or no, or the workflow cannot tell which version of a service, plugin or table answered;
- Log is used for something a regulator must see.

## Checks

- [ ] Every business event has a recording step on every path, using the operation key.
- [ ] Every recording contains the outcome, the reasons, and each configurable part with its version.
- [ ] Evidence is recorded per step, not at the start or end of a run, and not only with Log.
- [ ] No step only says that another step ran; no status object is updated by several steps.
- [ ] No recording or log message contains a secret, a full request or unneeded personal data.
- [ ] Retention of the recordings matches compliance.
