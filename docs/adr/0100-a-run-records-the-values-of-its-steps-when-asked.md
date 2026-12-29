---
status: accepted
date: 2026-12-24
---

# A run records the values of its steps when asked

Status: accepted (6 December 2026 for one variable at a time; widened 24 December 2026,
[#5647](https://github.com/elsa-workflows/elsa-foundation/issues/5647)).

## Context

Somebody who diagnoses a run wants to see what each step received, what it returned and what it changed. The engine keeps
only what it needs to continue: the current variables and the final outputs. Keeping every value of every run by default
costs storage that grows with traffic, and copies personal data to a place its owner did not choose.

The first version of this decision let an author select one variable, and only of a shape that the host had approved. That
answered neither question about a step, its inputs and its outputs, and needed host configuration for each workflow.

## Decision

### Who decides

- A published workflow records nothing until its author turns recording on, for the whole workflow
  (`strategyOptions.valueRecording`). The choice is part of the published version and of its hash.
- A test run always records. Its values leave with the test run.
- The host has the last word. It can turn recording off, and it limits how many bytes one turn and one run record, and for how
  many days a value is kept. An author can choose fewer days, never more.

### What is recorded

- The complete inputs and outputs of every step, and every change of a workflow variable, as the JSON the engine used. A JSON
  `null` is a value like any other.
- A step's inputs are recorded as it received them, with one exception. Where the workflow lets a type's default replace a
  `null`, an installed leaf activity does that as it runs, so the step lists the `null` and its warning names the input.
- A value that does not fit in the limit of the turn or the run is listed with its size and without its content. The step is not affected.
- **Secrets and sensitive values are withheld**, and so is every value that they came from or that can contain them. An
  activity marks its inputs. An author marks a workflow input, a step's input or a step's output, and an input that is edited in a
  password box counts as marked. The engine works out the rest from the data flow of the published version. A script or an
  expression may compute anything from what it reads, so a withheld value on one side withholds the other side.
- **A value kept in memory or by a host's storage driver is withheld** in every step that reads or writes it, because a record would
  copy it to the database. What a step makes from it, such as a copy in an ordinary variable, is recorded.
- An activity answers for its own outputs. One that returns what it receives declares that the input is echoed
  (`EchoedToOutput`), and then its input and result are withheld together. For any other activity the author marks the output.
- A workflow answers for its own inputs. A workflow that receives a secret from another workflow has to mark that input, because
  the two are published apart from each other.
- **The message of a failure is not a recorded value, so nothing is withheld from it.** An author who puts a secret in it shows
  the secret to everyone with `workflows/activity-executions:inspect-values`. Without that permission the message is redacted.

### Where it is kept

- A turn stores its values in the transaction that commits the turn, in a table of their own (`RecordedValues`). A failed or
  repeated commit leaves no values and no duplicates.
- The run history does not contain values. A payload can therefore expire or be erased while the record that the value existed,
  and the reason it is gone, stays.
- An Ephemeral run records nothing, because it keeps no run in which to show the values.

### Who can read it

- The details of an activity execution list its values without content, under the permission to inspect the run.
- The run's details show the inputs it was started with, the current value of each workflow variable and the outputs of a
  finished run under the sensitive-inspect permission, and redact the ones that a recording would withhold. When a script,
  or an activity with access to the workflow's state, handles a withheld value and can set outputs, every output is redacted.
  The engine does not look at which outputs it sets.
- The outputs are redacted as well when the host no longer has the workflow, or an activity or storage driver it uses,
  because it then cannot tell which ones are sensitive.
- A run's correlation id and name are shown under the same permission whatever they were made from, because an operator
  finds a run by them. An author does not put a secret in them.
- Content is read one value at a time, under the permission to read payloads. Each read is recorded with the reader and the
  request, and a read that cannot be recorded returns nothing.
- Erasing a value takes the permission to manage runs.

## Consequences

- Studio shows step values for every test run, and for the published workflows whose author asked for it.
- An operator cannot look up the values of a published run whose workflow did not record them. They are not stored anywhere.
- Turning recording on costs one row for each value in the turn's transaction.

## Alternatives considered

- **Record everything by default.** Convenient, but every customer would pay for it in storage and in personal data without
  having chosen it.
- **Select individual variables and approve shapes in the host.** This was the first version. Withholding by data flow gives the
  protection that the approval was for, without configuration.
- **Store values in the run history.** Removing one value would mean rewriting the history of the run.

## Related decisions

- [ADR 0099](0099-clean-slate-execution-kernel.md) describes turns, commits and the run history.
- [Spec 1266](https://github.com/elsa-workflows/elsa-foundation/blob/0ca147264ba72bca1bfa7b8a6e8aae30e52f418d/specs/1266-kernel-run-variables/spec.md) covers the *current* value of a run's variables, which is shown under
  the sensitive-inspect permission without an audit record for each read.
