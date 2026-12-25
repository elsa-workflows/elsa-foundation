# Elsa.Activities.Compensation Extension Points

This module does not expose replaceable service contracts in v1. Its activity-owned contracts are:

- `CompensationScope.Step[{name}]` child slots (one per step, exactly one forward activity each)
- `CompensationScope.Compensation[{name}]` child slots (one per step, at most one handler each)
- `Done` and `Compensated` outcomes
- The `Confirm` and `Compensate` activities, with `scope` (an enclosing scope's node id) and, on Compensate, `reason`.
  The `scope` input carries the UI hint `compensation-confirm-target` or `compensation-compensate-target`, which
  Studio's target picker claims (spec 258 R23).
- Handler retry backoff (spec 261): the inputs `handlerRetryDelay` (default `00:00:00`, at most 24 hours),
  `handlerRetryBackoffMultiplier` (default `2`, at least 1) and `handlerRetryMaxDelay` (default `00:05:00`, at least the
  delay and at most 24 hours).

## Cross-domain contributions

- `CompensationScopeStructureHandler` implements `IActivityStructureHandler` (`Elsa.Workflows.Design.Core`). It
  projects two slots per step from the authored structure, compiles the executable structure (the ordered steps with
  their forward and handler node ids) and remaps it through publishing. Its `ChildrenCompletedBefore` tells expression
  authoring which results are guaranteed: a step sees the steps before it, and a handler sees its own step first, then
  the earlier steps, nearest first. Its `AssessChildResult` adapts that order and states
  `EarlierProducerRunCanReachConsumer = false` for every pair, a child with itself included. A forward step runs
  once; a handler can run more than once when it is retried, but every attempt is scheduled from its own step's run,
  and the producers a handler reads are forward steps, so no earlier run is behind a reader.
- `CompensationScopeValidator` implements `IDraftValidator` (`Elsa.Workflows.Design.Validations.Core`). It reports a
  blank or duplicate step name and a step without a forward activity, with path `{scopeNodeId}/steps/{index}`. The
  compile-time guard in the structure handler is a backstop.
- `CompensationTargetValidator` implements `IDraftValidator`. It reports a Confirm or Compensate without an enclosing
  scope (`Compensation/NoEnclosingScope`), a literal `scope` that names no enclosing scope
  (`Compensation/TargetNotEnclosing`) and one placed in a compensation handler (`Compensation/InsideHandler`), with
  the node id as path. It resolves the node's catalog version through `IActivityDefinitionLookup`
  (`Elsa.Activities.Design.Core`).
- `CompensationHandlerVariableValidator` implements `IDraftValidator`. For a scope that can hand over, it reports a
  compensation handler that uses a variable declared by a container between that scope and the outermost scope its
  entries can reach (`Compensation/HandlerUsesContainerVariable`, path `{nodeId}/inputs/{key}`,
  `{nodeId}/outputs/{key}` or `{nodeId}/variable`). It reads container declarations through
  `IActivityStructureService.ProjectScopedVariables` and checks structured `Variable` references only; script
  expressions are not analyzed (spec 258 R18).
- `CompensationScopeValidator` also refuses literal retry inputs out of range (spec 261 FR-509):
  `CompensationScope/InvalidRetryDelay`, `CompensationScope/InvalidBackoffMultiplier` and
  `CompensationScope/InvalidRetryMaxDelay`, with path `{scopeNodeId}/inputs/{key}`. An expression input is not
  validated at design time.
- `CompensationReplaySafeValidator` implements `IDraftValidator` (spec 261 FR-514, spec 250 FR-014). It reports, with
  severity `Warning` and so without blocking promotion, a step that has a compensation and whose forward activity is a
  `ReplaySafe` leaf (`CompensationScope/ReplaySafeStep`) and a compensation that is one
  (`CompensationScope/ReplaySafeHandler`), with path `{scopeNodeId}/steps/{index}`. A node with a structure never warns.
  It reads profiles through `IActivitySideEffectProfileReader` (`Elsa.Workflows.Runtime.Core`), whose one
  implementation, `ActivitySideEffectProfileReader`, is registered by `WorkflowsPublishingFeature` and applies the
  executable compiler's own rule; without a reader (a host without Publishing) it reports nothing.
- `CompensationScopeStructureHandler.RelateChildren` (spec 266) states one total order, forward steps in order, then handlers newest first, and it completes after its children (it cancels live children before completing).
