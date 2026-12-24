extern alias ActivityContracts;

using System.Text.Json;
using Elsa.Activities.ControlFlow.Exceptions;
using Elsa.Activities.ControlFlow.Loops;
using Elsa.Activities.Runtime.Core.Attributes;
using Elsa.Activities.Runtime.Core.Contracts;
using Elsa.Activities.Runtime.Core.Models;
using Elsa.Primitives.Models;
using Elsa.Workflows.Runtime.Core.Constants;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;
using Contracts = ActivityContracts::Elsa.Activities;

namespace Elsa.Activities.While.Activities;

/// <summary>
/// Conditional-loop composite. Evaluates a boolean <see cref="Condition"/> input <b>before</b> each pass
/// and, while it holds, schedules the single <c>Body</c> branch (in the <see cref="BodySlotName"/> child
/// slot). The condition is re-evaluated on entry and again after every body completion, so the body runs
/// zero or more times: a condition that is false on entry completes the composite immediately without ever
/// running the body. The composite completes with a <see cref="ActivityOutcomes.Done"/> outcome once the
/// condition no longer holds.
/// </summary>
/// <remarks>
/// <para>
/// Each pass is scheduled with a distinct engine <see cref="ActivitySchedulingProvenance.IterationId"/>
/// (#259): the loop owner publishes a per-pass iteration identity and threads it through the
/// body child's scheduling provenance, so the body execution's
/// <see cref="ActivityExecutionState.IterationId"/> is distinct for every pass. <c>While</c> is a
/// condition-only loop with no current item or index, so it declares no per-iteration item variable; the
/// iteration identity is its per-pass loop state.
/// </para>
/// <para>
/// <b>What the body can change to make the loop terminate.</b> The runtime re-materializes this
/// composite's inputs before every condition re-evaluation, drawing them from persisted runtime state.
/// So the condition terminates the loop when it reads state the body actually <em>persists</em> per pass:
/// an <b>activity output</b> the body produces (e.g. a counter activity whose output the condition
/// compares), or a <b>container-scoped variable</b> the body mutates (scope mutations are
/// written back and re-projected each pass). For example, a body that produces output <c>count</c> with a
/// condition <c>count &lt; 3</c> runs three times and then stops.
/// </para>
/// <para>
/// A <b>workflow-scope</b> variable mutated mid-run by the body (e.g. via a SetVariable activity) also drives
/// the condition: the mutation is persisted as a durable value and re-projected into <c>variables.*</c> each
/// pass (#286 mid-run write-back), so a <c>While</c> whose condition reads a workflow-scope variable the body
/// updates terminates just like the activity-output and container-scoped-variable cases.
/// </para>
/// <para>
/// An unbound or null <see cref="Condition"/> resolves to <c>false</c> (the default of <c>bool</c>),
/// mirroring <c>If</c>: a <c>While</c> with no condition wired up never runs its body and completes
/// immediately.
/// </para>
/// </remarks>
[Activity("Elsa.While", Icon = "Repeat")]
[ActivityStructure("elsa.while.structure", "1.0.0")]
[ActivityChildSlot("While.Body", "body", "Body", ActivityChildSlotCardinalities.Single)]
[ActivitySideEffectProfile(SideEffectProfile.ReplaySafe)]
public sealed class While : Contracts.CompositeActivity, Contracts.ICompositePublicationValidation, IActivity, IActivityResult<ActivityUnit>, IRuntimeStructuralActivity, IRuntimeActivityChildCompletionHandler, IRuntimeRematerializeInputsOnChildCompletion
{
    public const string BodySlotName = "While.Body";
    public const string StructureKind = "elsa.while.structure";
    public const string StructureSchemaVersion = "1.0.0";

    /// <summary>The boolean condition evaluated before each pass; the body runs while it holds.</summary>
    [ActivityInput(Key = nameof(Condition))]
    public bool Condition { get; set; }

    ValueTask<ActivityTransition> IActivity.ExecuteAsync(ActivityExecutionContext context) =>
        throw new InvalidOperationException("While must be invoked through its structural callbacks.");

    public override string? IterationOf(JsonElement? state, Contracts.ChildActivation child) => child.Tag;

    void Contracts.ICompositePublicationValidation.ValidatePublication(Contracts.CompositePublication publication) =>
        RegisteredLoop.ValidateBody(publication, nameof(While), BodySlotName);

    public override void Execute(Contracts.CompositeContext context)
    {
        if (!RegisteredLoop.Read(context, nameof(Condition), false)) context.Complete();
        else RegisteredLoop.ScheduleConditional(context, null, BodySlotName);
    }

    public override void OnChildCompleted(Contracts.CompositeContext context, Contracts.ChildCompleted child)
    {
        var pass = context.GetState<RegisteredLoop.LoopPass>();
        if (pass?.Body != child.Child || child.Tag != RegisteredLoop.Iteration(pass.Iteration) || RegisteredLoop.Stop(context, child)) return;
        if (RegisteredLoop.Read(context, nameof(Condition), false)) RegisteredLoop.ScheduleConditional(context, pass, BodySlotName);
        else context.Complete();
    }

    public override Contracts.StructureMigration MigrateStructure(Contracts.StructureMove move) =>
        RegisteredLoop.KeepBody(move) ?? base.MigrateStructure(move);

    public ValueTask<RuntimeStructuralContinuation> ExecuteStructureAsync(IRuntimeActivityExecutionContext runtimeContext)
    {
        var navigator = runtimeContext.ExecutableNode.GetOrAddRoutingStructure(static node => LoopNavigator.From(node, LoopKind.While));

        // First condition evaluation: false on entry means the body never runs.
        return ValueTask.FromResult(ContinueOrComplete(runtimeContext, navigator, Condition, completedChildActivityExecutionId: null));
    }

    public ValueTask<RuntimeStructuralContinuation> OnChildCompletedAsync(ActivityChildCompletedContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        var runtimeContext = RequireRuntimeContext(context.ParentContext);
        var navigator = runtimeContext.ExecutableNode.GetOrAddRoutingStructure(static node => LoopNavigator.From(node, LoopKind.While));

        // #381: validate the completed child is actually this loop's body (mirroring For/ForEach/If/
        // Switch/Parallel) so a stray callback fails diagnosably instead of silently rescheduling.
        if (!navigator.IsBody(context.CompletedChildExecutableNodeId))
            throw new ControlFlowExecutionException($"Completed child executable node '{context.CompletedChildExecutableNodeId}' is not the While body.");

        // Early exit (#299): a body that completes with a Break outcome ends the loop now, before the
        // condition is re-evaluated. Recognized by outcome name so While takes no dependency on the
        // (separate) Break activity module — mirroring For/ForEach/Do.
        if (context.OutcomeNames.Contains(ActivityOutcomes.Break, StringComparer.Ordinal))
        {
            return ValueTask.FromResult(RuntimeStructuralContinuation.Complete());
        }

        // The runtime re-materializes this composite's inputs for every child-completion evaluation, so
        // this read reflects any state the body mutated this pass: the condition is re-evaluated before
        // the next pass.
        return ValueTask.FromResult(ContinueOrComplete(runtimeContext, navigator, Condition, context.CompletedChildActivityExecutionId));
    }

    private static RuntimeStructuralContinuation ContinueOrComplete(
        IRuntimeActivityExecutionContext runtimeContext,
        LoopNavigator navigator,
        bool condition,
        string? completedChildActivityExecutionId)
    {
        if (!condition || navigator.Body is not { } body)
        {
            return RuntimeStructuralContinuation.Complete();
        }

        var compositeExecutionId = runtimeContext.ActivityExecutionState.Execution.ActivityExecutionId;
        var iterationId = NewIterationId(compositeExecutionId, completedChildActivityExecutionId);

        runtimeContext.ScheduleChildActivity(
            body.ExecutableNodeId,
            compositeExecutionId,
            new Dictionary<string, string>
            {
                ["while.parentActivityExecutionId"] = compositeExecutionId,
                ["while.targetNodeId"] = body.ExecutableNodeId,
                ["while.iterationId"] = iterationId
            },
            ActivitySchedulingProvenance.From(
                runtimeContext.WorkflowExecutionId,
                parentActivityExecutionId: compositeExecutionId,
                schedulingActivityExecutionId: compositeExecutionId,
                branchId: null,
                iterationId: iterationId,
                executionPathId: null,
                executionScopeId: null,
                schedulingCause: null));

        return RuntimeStructuralContinuation.Defer;
    }

    /// <summary>
    /// Builds a per-pass iteration identity that is distinct for every pass and derivable statelessly
    /// from the composite execution id plus the completed child's execution id (the entry pass uses the
    /// fixed <c>:iter:0</c> seed). Every body execution has a unique activity-execution id, so successive
    /// passes never share an iteration id (a distinct <c>IterationId</c> per pass).
    /// </summary>
    private static string NewIterationId(string compositeExecutionId, string? completedChildActivityExecutionId) =>
        $"{compositeExecutionId}:iter:{completedChildActivityExecutionId ?? "0"}";

    private static IRuntimeActivityExecutionContext RequireRuntimeContext(IActivityExecutionContext context)
    {
        if (context is IRuntimeActivityExecutionContext runtimeContext)
            return runtimeContext;

        throw new ControlFlowExecutionException("While requires an Elsa runtime activity execution context.");
    }
}
