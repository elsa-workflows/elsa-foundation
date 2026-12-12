# Implementation Plan: An honest refusal when a run is not admitted to the host's connections

**Spec**: [spec.md](spec.md) · **Branch**: `claude/testrun-connection-feedback-e730c4`

## Summary

One code and one message builder on `WorkflowConnectionAdmission`, used by the kernel runner and the HTTP connection
applicator. The kernel runner records a classified exception with that code as its own fault.

## Constitution and constraints

- No new module, feature or dependency edge. `Elsa.Connections.Core` already references `Elsa.Workflows.Runtime.Core`,
  so `ConnectionFaultCodes.NotAdmitted` aliases the Runtime Core constant.
- Runtime Core's public API file lists the new constant and method.
- Tests are xunit only. Build the touched projects; run the changed test classes once, filtered.

## Design

### Code and message (`Elsa.Workflows.Runtime.Core.Models.WorkflowConnectionAdmission`)

- `public const string NotAdmittedCode = "ConnectionNotAdmitted";`
- `public static string NotAdmittedMessage(string subject)`: `"{subject} is not applied to this run. The refusal is about
  the run, not the connection, which was not looked up: …"`, then what to do.

### Kernel runner (`InstalledActivities`)

- The bound-input fault uses the code, with the subject `"{Type}'s connection input '{key}'"`.
- `RunCoreAsync`, while the admission is closed: an exception whose cause is an `IRuntimeFaultClassification` with
  `FailureCode == NotAdmittedCode` becomes `Fault(code, message)`, masked. It is caught before the existing masked
  catch, and only for that code.

### Applicator (`HttpConnectionApplicator`)

- The closed-admission throw uses `ConnectionFaultCodes.NotAdmitted` and the message with the subject
  `"The connection '{name}'"`.

## Docs

`docs/architecture/definitions-on-the-kernel.md`, `essentials/src/Workflows/Runtime/KernelHost/EXTENSION_POINTS.md`,
`extensions/Http/src/Activities/EXTENSION_POINTS.md` and `extensions/Connections/src/Workflows/EXTENSION_POINTS.md`. No
reference doc lists connection fault codes.
