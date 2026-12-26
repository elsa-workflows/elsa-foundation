# Activity test archives

The classic Sequence and scheduling execution witnesses use the earlier Runtime.
Run them from the pinned checkout with its original fixtures and package locks.

```sh
archive="$(mktemp -d)"
git -c core.fsmonitor=false worktree add --detach "$archive/source" 0866f655606838d26fe8b628f1e5709b9fee3109
(
  cd "$archive/source"
  dotnet test modules/Activities/tests/Sequence/Tests/Elsa.Activities.Sequence.Tests.csproj \
    -c Release -p:RestoreLockedMode=true \
    --filter 'FullyQualifiedName~SequenceActivityTests|FullyQualifiedName~SequenceResultVisibilityTests|FullyQualifiedName~SequenceRuntimeTests'
  dotnet test modules/Activities/tests/Scheduling/Tests/Elsa.Activities.Scheduling.Tests.csproj \
    -c Release -p:RestoreLockedMode=true \
    --filter 'FullyQualifiedName~DelayExecutionTests|FullyQualifiedName~DelayHistoryExecutionTests|FullyQualifiedName~DurableTimerRestartCrashTests|FullyQualifiedName~RecurringTriggerSampleWorkflowTests'
)
```

Current suites keep Sequence authoring, start-entry and child-result contracts,
the typed Delay contract, authored Timer and Cron metadata and Test Run drivers,
and prepared standalone schedule registration. The workflow engine's Native and
Engine Host suites exercise supported workflow execution and restart behavior.

## Control-flow execution and JavaScript input hydration

From the same pinned checkout, run the control-flow module suite for the earlier
activity scheduler and the focused RunJavaScript test for classic input hydration.

```sh
dotnet test modules/Activities/tests/ControlFlow/Tests/Elsa.Activities.ControlFlow.Tests.csproj \
  -c Release -p:RestoreLockedMode=true
dotnet test modules/Activities/tests/Scripting/Tests/Elsa.Activities.Scripting.Tests.csproj \
  -c Release -p:RestoreLockedMode=true --filter FullyQualifiedName~RunJavaScriptPreparationTests
```

Current source keeps the control-flow authoring and executable structure contracts,
including the compiled and remapped loop bytes. It also keeps the typed RunJavaScript
activity and real script evaluator assertions using the shared Activity execution context.

## Classic Flowchart execution

The same pinned checkout retains the classic Flowchart scheduler, checkpoint
and join-policy fixtures, including both historical join policy inputs.

```sh
dotnet test modules/Activities/tests/Flowchart/Tests/Elsa.Activities.Flowchart.Tests.csproj \
  -c Release -p:RestoreLockedMode=true
```

Current Flowchart tests keep the authoring, routing, start-entry, policy and
serialized state contracts. The workflow engine Workbench checks exercise
retained authored Flowcharts on SQLite and PostgreSQL.

## Classic full-library activity drives

The pinned Behavioral suite drives the previous engine and records its declared
outcomes, outputs and missing-input failures. It includes the complete classic
DispatchWorkflow outcome matrix, including cancellation and terminal delivery failure.
The classic BPMN gateway-loop and mixed HTTP/Cron Flowchart trigger cases use this archive.

```sh
dotnet test modules/Activities/tests/Behavioral/Tests/Elsa.Activities.Behavioral.Tests.csproj \
  -c Release -p:RestoreLockedMode=true \
  --filter 'FullyQualifiedName~ActivityOutcomeReachabilityTests|FullyQualifiedName~ActivityOutputPopulationTests|FullyQualifiedName~RequiredInputEnforcementTests|FullyQualifiedName~ActivityDriveHealthTests'
dotnet test modules/Activities/tests/Behavioral/Tests/Elsa.Activities.Behavioral.Tests.csproj \
  -c Release -p:RestoreLockedMode=true \
  --filter 'FullyQualifiedName~A_reader_beside_its_producer_in_a_sequence_on_a_bpmn_gateway_loop|FullyQualifiedName~FlowchartTriggerStartBehaviorTests'
```

The final classic Behavioral checkout also holds the reusable boundary outcome,
Graph scope and Complete tests, including cancellation on memory and SQLite.
It holds the classic causal member, activity-result and workflow-input tests,
including scheduler poison and recovery assertions.

```sh
archive="$(mktemp -d)"
git -c core.fsmonitor=false worktree add --detach "$archive/source" e1d66e87c2301a2f731c393b24e53a3ef566cdba
(
  cd "$archive/source"
  dotnet test modules/Activities/tests/Behavioral/Tests/Elsa.Activities.Behavioral.Tests.csproj \
    -c Release -p:RestoreLockedMode=true
)
```

Current Behavioral tests keep activity contract and capability composition checks.
They also exercise the real compiler's member selection and refusals and the
validated supplied and default workflow inputs. The Native and Engine Host
suites exercise engine execution, including Graph boundary outcomes and scope,
Flowchart trigger entry selection, authored HTTP entries and exact schedule identity.

## Classic Graph runtime execution and recovery

Run the pinned Graph suite for the previous Runtime's child scheduling,
checkpoint participation, cancellation and retry tests.

```sh
dotnet test modules/Activities/tests/Graph/Tests/Elsa.Activities.Graph.Tests.csproj \
  -c Release -p:RestoreLockedMode=true
```

Current Graph tests retain provider discovery, authored projection and validation,
descriptor compatibility, boundary scope lookup and activation through the current
registration. The Native and Engine Host suites exercise the engine Graph workflow path.
