extern alias ActivityContracts;

using System.Text.Json;
using Elsa.Activities.ControlFlow;
using Elsa.Activities.ControlFlow.Loops;
using Elsa.Activities.For.Internal;
using Elsa.Activities.Runtime.Core.Attributes;
using Elsa.Activities.Runtime.Core.Contracts;
using Elsa.Activities.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Core.Constants;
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
/// Each pass schedules the same body node as a fresh child activation. The composite stores its range
/// and current index in its state and checks the child activation's tag before advancing. A fresh
/// composite instance can continue from that stored state.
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
[Contracts.RepeatableCompositeInputs]
[Activity(TypeKey, Icon = Icon)]
[ActivityStructure("elsa.for.structure", "1.0.0")]
[ActivityChildSlot("For.Body", "body", "Body", ActivityChildSlotCardinalities.Single)]
[ActivitySideEffectProfile(SideEffectProfile.ReplaySafe)]
public sealed class For : Contracts.CompositeActivity, Contracts.ICompositePublicationValidation, IActivity, IActivityResult<ActivityUnit>
{
    private const string TypeKey = "Elsa.For";
    private const string Icon = "Repeat1";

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

    internal static Contracts.ActivityRegistration Register() => ControlFlowRegistration.Create<For>(
        TypeKey, Icon, new(StructureKind, StructureSchemaVersion),
        [
            ControlFlowRegistration.Input<int>(nameof(Start)) with { SecretBindingRefusal = Contracts.SecretBindingRefusalReason.PersistedByActivity },
            ControlFlowRegistration.Input<int>(nameof(End)) with { Order = 10, SecretBindingRefusal = Contracts.SecretBindingRefusalReason.PersistedByActivity },
            ControlFlowRegistration.Input<int>(nameof(Step)) with
            {
                Order = 20,
                DefaultValue = JsonSerializer.SerializeToElement(1),
                DefaultSyntax = "Literal",
                SecretBindingRefusal = Contracts.SecretBindingRefusalReason.PersistedByActivity
            },
            ControlFlowRegistration.Input<bool>(nameof(EndInclusive)) with { Order = 30 }
        ],
        [new(BodySlotName, ActivityChildSlotCardinalities.Single, "body", "Body")]);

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
        else Schedule(context, new RegisteredRange(body, start, end, step, inclusive, Ordinal: 0));
    }

    public override void OnChildCompleted(Contracts.CompositeContext context, Contracts.ChildCompleted child)
    {
        var range = context.GetState<RegisteredRange>();
        if (range?.Body != child.Child || child.Tag != RegisteredLoop.Iteration(range.Index) || RegisteredLoop.Stop(context, child)) return;
        if (ForRange.Create(range.Index, range.End, range.Step, range.Inclusive).Next(range.Index) is { } next)
            Schedule(context, range with { Index = next, Ordinal = range.Ordinal + 1 });
        else context.Complete();
    }

    public override JsonElement? PrepareRetry(JsonElement? state, Contracts.ChildActivation child)
    {
        var range = state?.Deserialize<RegisteredRange>(RegisteredLoop.StateJson);
        if (range is not { Body.Length: > 0, Step: not 0 } || range.Body != child.Child ||
            child.Tag != RegisteredLoop.Iteration(range.Index) || child.Variables.Count != 1 ||
            !child.Variables.TryGetValue(IndexVariableName, out var index) || index.ValueKind != JsonValueKind.Number ||
            !index.TryGetInt32(out var savedIndex) || savedIndex != range.Index ||
            !ForRange.Create(range.Index, range.End, range.Step, range.Inclusive).HasFirst)
            return null;
        return state;
    }

    internal static long? RecoveryPosition(int version, JsonElement state, Contracts.ChildActivation child)
    {
        if (version != 1 || state.Deserialize<RegisteredRange>(RegisteredLoop.StateJson) is not
                { Ordinal: >= 0 and <= uint.MaxValue } range ||
            range.Body != child.Child || child.Tag != RegisteredLoop.Iteration(range.Index) ||
            range.Step == 0 || !ForRange.Create(range.Index, range.End, range.Step, range.Inclusive).HasFirst ||
            !child.Variables.TryGetValue(IndexVariableName, out var index) ||
            index.ValueKind != JsonValueKind.Number || !index.TryGetInt32(out var savedIndex) || savedIndex != range.Index)
            return null;

        var start = range.Index - range.Ordinal.Value * range.Step;
        return start is >= int.MinValue and <= int.MaxValue ? range.Ordinal : null;
    }

    private static void Schedule(Contracts.CompositeContext context, RegisteredRange range)
    {
        context.SetState(range);
        context.Schedule(range.Body, RegisteredLoop.Iteration(range.Index),
            new Dictionary<string, JsonElement>(StringComparer.Ordinal) { [IndexVariableName] = JsonSerializer.SerializeToElement(range.Index) });
    }

    private sealed record RegisteredRange(string Body, int Index, int End, int Step, bool Inclusive,
        [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        long? Ordinal = null);
}
