extern alias ActivityContracts;

using System.Globalization;
using System.Text.Json;
using Elsa.Activities.ControlFlow.Exceptions;
using Elsa.Activities.ControlFlow.Loops;
using Elsa.Activities.For.Internal;
using Elsa.Activities.Runtime.Core.Attributes;
using Elsa.Activities.Runtime.Core.Contracts;
using Elsa.Activities.Runtime.Core.Models;
using Elsa.Primitives.Models;
using Elsa.Workflows.Runtime.Core.Constants;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;
using Contracts = ActivityContracts::Elsa.Activities;

namespace Elsa.Activities.For.Activities;

/// <summary>
/// Counted-loop composite. Runs its body once for each index in the numeric range
/// <c>[<see cref="Start"/>, <see cref="End"/>)</c> (end exclusive by default; closed when
/// <see cref="EndInclusive"/> is true), advancing by <see cref="Step"/> each pass. Each pass exposes the
/// current index to the body as a per-iteration scoped variable (#259) and is scheduled with a
/// distinct engine <c>IterationId</c> that encodes the index. When the range is exhausted (or empty) the
/// composite completes with the <see cref="ActivityOutcomes.Done"/> outcome.
/// </summary>
/// <remarks>
/// <para>
/// <b>Range/step semantics.</b> <see cref="Start"/> is inclusive. <see cref="End"/> is exclusive by
/// default (the half-open <c>[Start, End)</c> convention of <c>for (i = start; i &lt; end; i += step)</c>);
/// set <see cref="EndInclusive"/> to walk the closed <c>[Start, End]</c> range. <see cref="Step"/>
/// defaults to <c>1</c>; a positive step counts up and a negative step counts down. A step pointing away
/// from the end (e.g. a positive step with <c>End &lt; Start</c>) yields an empty range: the body never
/// runs and the loop completes immediately. A zero step is a configuration error and faults the activity.
/// </para>
/// <para>
/// The body re-runs as the same executable node with a fresh activity execution per pass. The loop holds
/// no mutable state across passes: on each child completion it recovers the just-completed index from the
/// completed child's <c>IterationId</c> and computes the next index, so it is safe under the runtime's
/// stateless re-construction of composite activities.
/// </para>
/// <para>
/// <b>Early exit.</b> A body that completes with a <c>Break</c> outcome (#261) ends the loop early with
/// <see cref="ActivityOutcomes.Done"/>; any other outcome advances to the next index. <c>Break</c> is
/// recognized by outcome name so the loop does not take a hard dependency on the (separate) Break
/// activity module.
/// </para>
/// </remarks>
[RefusesSecretBinding(nameof(Start), SecretBindingRefusalReason.PersistedByActivity)]
[RefusesSecretBinding(nameof(End), SecretBindingRefusalReason.PersistedByActivity)]
[RefusesSecretBinding(nameof(Step), SecretBindingRefusalReason.PersistedByActivity)]
[Activity("Elsa.For", Icon = "Repeat1")]
[ActivityStructure("elsa.for.structure", "1.0.0")]
[ActivityChildSlot("For.Body", "body", "Body", ActivityChildSlotCardinalities.Single)]
[ActivitySideEffectProfile(SideEffectProfile.ReplaySafe)]
public sealed class For : Contracts.CompositeActivity, Contracts.ICompositePublicationValidation, IActivity, IActivityResult<ActivityUnit>, IRuntimeStructuralActivity, IRuntimeActivityChildCompletionHandler
{
    public const string BodySlotName = "For.Body";
    public const string StructureKind = "elsa.for.structure";
    public const string StructureSchemaVersion = "1.0.0";

    /// <summary>The outcome a body emits to break out of the loop early (#261/#299); matched by name.</summary>
    public const string BreakOutcome = ActivityOutcomes.Break;

    /// <summary>The reference key / authored name of the per-iteration current-index variable.</summary>
    public const string IndexVariableName = "index";

    /// <summary>The first index (inclusive). Defaults to <c>0</c> when unbound.</summary>
    [ActivityInput(Key = nameof(Start), Order = 0)]
    public int Start { get; set; }

    /// <summary>The end index. Exclusive unless <see cref="EndInclusive"/> is set. Defaults to <c>0</c> when unbound.</summary>
    [ActivityInput(Key = nameof(End), Order = 10)]
    public int End { get; set; }

    /// <summary>The amount each pass advances the index by. Defaults to <c>1</c> when unbound; must be non-zero.</summary>
    [ActivityInput(Key = nameof(Step), Order = 20, DefaultValue = "1", DefaultSyntax = "Literal")]
    public int Step { get; set; } = 1;

    /// <summary>
    /// When <see langword="true"/>, the loop visits <see cref="End"/> if the index lands exactly on it,
    /// whether counting up or down. The default is <see langword="false"/>, which excludes the end.
    /// <para>
    /// When manually porting an Elsa 3 loop with a nonzero step (#1117), keep <see cref="Start"/>,
    /// <see cref="End"/> and <see cref="Step"/> unchanged and set <see cref="EndInclusive"/> to the old
    /// loop's <c>OuterBoundInclusive</c> value (default <see langword="true"/>).
    /// Check any <see cref="Step"/> expression that can return zero. With a zero step, Elsa 3 could
    /// finish an empty range without running the body. Elsa 4 faults before checking the bounds.
    /// </para>
    /// </summary>
    [ActivityInput(Key = nameof(EndInclusive), Order = 30)]
    public bool EndInclusive { get; set; }

    ValueTask<ActivityTransition> IActivity.ExecuteAsync(ActivityExecutionContext context) =>
        throw new InvalidOperationException("For must be invoked through its structural callbacks.");

    public override string? IterationOf(JsonElement? state, Contracts.ChildActivation child) => child.Tag;

    void Contracts.ICompositePublicationValidation.ValidatePublication(Contracts.CompositePublication publication) =>
        RegisteredLoop.ValidateBody(publication, nameof(For), BodySlotName);

    public override void Execute(Contracts.CompositeContext context)
    {
        var start = RegisteredLoop.Read(context, nameof(Start), 0);
        var end = RegisteredLoop.Read(context, nameof(End), 0);
        var step = RegisteredLoop.Read(context, nameof(Step), 1);
        var inclusive = RegisteredLoop.Read(context, nameof(EndInclusive), false);
        if (step == 0)
        {
            context.Fault(new("for.step.invalid", "A For loop's step must not be zero."));
            return;
        }
        var body = RegisteredLoop.Body(context, BodySlotName);
        if (body is null || !ForRange.Create(start, end, step, inclusive).HasFirst) context.Complete();
        else Schedule(context, new RegisteredRange(body, start, end, step, inclusive));
    }

    public override void OnChildCompleted(Contracts.CompositeContext context, Contracts.ChildCompleted child)
    {
        var range = context.GetState<RegisteredRange>();
        if (range?.Body != child.Child || child.Tag != RegisteredLoop.Iteration(range.Index) || RegisteredLoop.Stop(context, child)) return;
        if (ForRange.Create(range.Index, range.End, range.Step, range.Inclusive).Next(range.Index) is { } next)
            Schedule(context, range with { Index = next });
        else context.Complete();
    }

    private static void Schedule(Contracts.CompositeContext context, RegisteredRange range)
    {
        context.SetState(range);
        context.Schedule(range.Body, RegisteredLoop.Iteration(range.Index),
            new Dictionary<string, JsonElement>(StringComparer.Ordinal) { [IndexVariableName] = JsonSerializer.SerializeToElement(range.Index) });
    }

    private sealed record RegisteredRange(string Body, int Index, int End, int Step, bool Inclusive);

    public ValueTask<RuntimeStructuralContinuation> ExecuteStructureAsync(IRuntimeActivityExecutionContext runtimeContext)
    {
        var range = ResolveRange();
        var navigator = runtimeContext.ExecutableNode.GetOrAddRoutingStructure(static node => LoopNavigator.From(node, LoopKind.For));

        if (!range.HasFirst || navigator.Body is null)
        {
            return ValueTask.FromResult(RuntimeStructuralContinuation.Complete());
        }

        ScheduleBody(runtimeContext, navigator.Body, range.Start);
        return ValueTask.FromResult(RuntimeStructuralContinuation.Defer);
    }

    public ValueTask<RuntimeStructuralContinuation> OnChildCompletedAsync(ActivityChildCompletedContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        var runtimeContext = RequireRuntimeContext(context.ParentContext);
        var navigator = runtimeContext.ExecutableNode.GetOrAddRoutingStructure(static node => LoopNavigator.From(node, LoopKind.For));

        if (!navigator.IsBody(context.CompletedChildExecutableNodeId))
            throw new ControlFlowExecutionException($"Completed child executable node '{context.CompletedChildExecutableNodeId}' is not the For body.");

        if (context.OutcomeNames.Contains(BreakOutcome, StringComparer.Ordinal))
        {
            return ValueTask.FromResult(RuntimeStructuralContinuation.Complete());
        }

        var range = ResolveRange();
        var completedIndex = ReadIterationIndex(context);
        var nextIndex = range.Next(completedIndex);

        if (nextIndex is not { } index || navigator.Body is null)
        {
            return ValueTask.FromResult(RuntimeStructuralContinuation.Complete());
        }

        ScheduleBody(runtimeContext, navigator.Body, index);
        return ValueTask.FromResult(RuntimeStructuralContinuation.Defer);
    }

    private void ScheduleBody(IRuntimeActivityExecutionContext runtimeContext, ExecutableNode body, int index)
    {
        var ownerNodeId = runtimeContext.ExecutableNode.ExecutableNodeId;
        var iterationId = FormatIterationId(index);
        var indexEnvelope = ValueEnvelope.Inline(
            new ValueTypeDescriptor("Int32"),
            JsonSerializer.SerializeToElement(index, Elsa.Serialization.Core.JsonBaseline.Options),
            ValueProtectionPolicy.InstanceInline);

        // #259: publish this pass's iteration variable in the body child's scheduling
        // provenance. The runtime (RuntimeContainerScopeService) reads these keys to layer a fresh
        // per-iteration variable scope — exposing the current index under `index` — as the innermost
        // scope on top of the body's enclosing container chain, so the body's input expressions resolve
        // the index through the real evaluation path. The IterationId (which encodes the index) is the
        // body execution's iteration identity and agrees with that scope's execution id.
        var provenance = ActivitySchedulingProvenance.From(
            runtimeContext.WorkflowExecutionId,
            parentActivityExecutionId: runtimeContext.ActivityExecutionState.Execution.ActivityExecutionId,
            schedulingActivityExecutionId: runtimeContext.ActivityExecutionState.Execution.ActivityExecutionId,
            branchId: null,
            iterationId: iterationId,
            executionPathId: null,
            executionScopeId: null,
            schedulingCause: null,
            metadata: new Dictionary<string, string>
            {
                ["for.parentActivityExecutionId"] = runtimeContext.ActivityExecutionState.Execution.ActivityExecutionId,
                ["for.targetNodeId"] = body.ExecutableNodeId
            });

        runtimeContext.ScheduleChildActivity(
            body.ExecutableNodeId,
            runtimeContext.ActivityExecutionState.Execution.ActivityExecutionId,
            metadata: provenance.Metadata,
            schedulingProvenance: provenance,
            iterationFrame: new LoopIterationScopeRequest(
                ownerNodeId,
                iterationId,
                new Dictionary<string, ValueEnvelope>(StringComparer.Ordinal)
                {
                    [IndexVariableName] = indexEnvelope
                }));
    }

    private ForRange ResolveRange() => ForRange.Create(Start, End, Step, EndInclusive);

    private static string FormatIterationId(int index) => index.ToString(CultureInfo.InvariantCulture);

    private static int ReadIterationIndex(ActivityChildCompletedContext context)
    {
        if (context.CompletedChildIterationId is not { } iterationId
            || !int.TryParse(iterationId, NumberStyles.Integer, CultureInfo.InvariantCulture, out var index))
            throw new ControlFlowExecutionException(
                $"For body completion '{context.CompletedChildActivityExecutionId}' carried no parseable iteration index (IterationId '{context.CompletedChildIterationId}').");

        return index;
    }

    private static IRuntimeActivityExecutionContext RequireRuntimeContext(IActivityExecutionContext context)
    {
        if (context is IRuntimeActivityExecutionContext runtimeContext)
            return runtimeContext;

        throw new ControlFlowExecutionException("For requires an Elsa runtime activity execution context.");
    }
}
