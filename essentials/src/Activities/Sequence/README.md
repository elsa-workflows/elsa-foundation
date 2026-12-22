# Elsa.Activities.Sequence

Runtime-only Sequence activity module. The activity owns ordered executable child scheduling through
the `Sequence.Activities` child slot and the runtime composite-activity seam.

Every run enters a Sequence at its first child, whichever trigger started it. So a start trigger is valid inside a Sequence only as child 0, and publishing refuses one at any later position (spec 238, the start-path rule, answered by `SequenceStartEntryProvider`). A mid-flow wait later in the Sequence sets `CanStartWorkflow` to false.

## Child ordering

At runtime, [Sequence](Activities/Sequence.cs) schedules one child at a time in authored order. If a child completes with `Break`, the Sequence skips the remaining children and completes with `Break`. At design time, [`Internal/SequenceStructureHandler.cs` lines 33-65](Internal/SequenceStructureHandler.cs#L33-L65) uses that order to determine which children must have completed before a given child runs, which results it can read, and which of two children runs first.

Run its focused tests from the repository root:

```bash
dotnet test essentials/tests/Activities/Sequence/Tests -c Release -p:RestoreLockedMode=true -m:1 --filter 'FullyQualifiedName~SequenceChild'
```
