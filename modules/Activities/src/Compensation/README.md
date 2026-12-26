# Elsa.Activities.Compensation

The authoring half of native compensation: the `CompensationScope`, `Confirm` and `Compensate` activities, their
structure handler and their Draft validators. The workflow engine does not run them yet
([#6855](https://github.com/elsa-workflows/elsa-foundation/issues/6855)), so a workflow that contains one can be drafted
but publishing refuses it.

A scope runs named steps in order. Each step is a forward activity in slot `CompensationScope.Step[{name}]` with an
optional handler in `CompensationScope.Compensation[{name}]`. When a step faults, the scope undoes the completed steps by
running their handlers one at a time, newest first, then completes with `Compensated`; `faultAfterCompensation` makes it
fault with the step's fault instead. `Confirm` keeps the work done so far, and `Compensate` starts recovery explicitly.

The semantics are specified in [spec 250](https://github.com/elsa-workflows/elsa-foundation/blob/2e994579112fb01293ac4055591416990131a8bb/specs/250-native-compensation/spec.md),
[spec 251](https://github.com/elsa-workflows/elsa-foundation/blob/0ca147264ba72bca1bfa7b8a6e8aae30e52f418d/specs/251-compensation-uncertainty/spec.md), [spec 258](https://github.com/elsa-workflows/elsa-foundation/blob/0ca147264ba72bca1bfa7b8a6e8aae30e52f418d/specs/258-compensation-nesting/spec.md),
[spec 260](https://github.com/elsa-workflows/elsa-foundation/tree/8bd3441b0/specs/260-compensation-operator-actions) and
[spec 261](https://github.com/elsa-workflows/elsa-foundation/tree/2e9945791/specs/261-compensation-qualification). Native compensation is separate from BPMN compensation
([ADR 0086](../../../../docs/adr/0086-native-and-bpmn-compensation-stay-separate.md)).
