extern alias ActivityContracts;

using System.Text.Json;
using Elsa.Activities.ControlFlow;
using Elsa.Activities.ControlFlow.Loops;
using Elsa.Activities.Runtime.Core.Attributes;
using Elsa.Activities.Runtime.Core.Contracts;
using Elsa.Activities.Runtime.Core.Models;
using Elsa.Serialization.Core;
using Elsa.Workflows.Runtime.Core.Constants;
using Contracts = ActivityContracts::Elsa.Activities;

namespace Elsa.Activities.ForEach.Activities;

/// <summary>
/// Looping composite. Iterates a <see cref="Collection"/> input and runs its single body activity once
/// per item, exposing the current item (and an optional zero-based index) to the body through a
/// per-iteration variable scope. The body lives in a named child slot (<see cref="BodySlotName"/>); its
/// node id is recorded in the compiled structure. Each pass schedules that same body node under a
/// distinct engine iteration identity; on each body completion the loop advances to the next item, and
/// when the collection is exhausted it completes with a <see cref="ActivityOutcomes.Done"/> outcome. A
/// null or empty collection short-circuits to <see cref="ActivityOutcomes.Done"/> without scheduling the
/// body.
/// </summary>
/// <remarks>
/// Each pass schedules the body with a distinct iteration tag and a fresh variable scope containing
/// the current item and, when exposed, the current index. The composite stores the collection and
/// current pass in its state so a fresh composite instance can validate completions and retry the
/// current body activation with the same variables.
/// </remarks>
[RefusesSecretBinding(nameof(Collection), SecretBindingRefusalReason.PersistedByActivity)]
[Contracts.RepeatableCompositeInputs]
[Activity(TypeKey, Icon = Icon)]
[ActivityStructure("elsa.foreach.structure", "1.0.0")]
[ActivityChildSlot("ForEach.Body", "body", "Body", ActivityChildSlotCardinalities.Single)]
[ActivitySideEffectProfile(SideEffectProfile.ReplaySafe)]
[Contracts.LegacyIterationVisibility("currentIndex", nameof(ExposeIndex))]
public sealed class ForEach : Contracts.CompositeActivity, Contracts.ICompositePublicationValidation, IActivity, IActivityResult<ActivityUnit>
{
    private const string TypeKey = "Elsa.ForEach";
    private const string Icon = "ListRestart";

    public const string BodySlotName = "ForEach.Body";
    public const string StructureKind = "elsa.foreach.structure";
    public const string StructureSchemaVersion = "1.0.0";

    /// <summary>
    /// The variable name body activities use to read the current item. Per the merged loop-scope wiring
    /// (#296), this name doubles as the iteration scope's reference key: a body input bound to a
    /// <c>Variable</c> expression <c>{ referenceKey: "currentItem", declaringScopeId: &lt;ForEach node id&gt; }</c>
    /// resolves to the current pass's item.
    /// </summary>
    public const string CurrentItemVariableName = "currentItem";

    /// <summary>
    /// The variable name body activities use to read the zero-based iteration index (also its reference
    /// key within the iteration scope). Surfaced only when <see cref="ExposeIndex"/> is <c>true</c>.
    /// </summary>
    public const string CurrentIndexVariableName = "currentIndex";

    /// <summary>The collection iterated over; each item is exposed to the body for one pass.</summary>
    [ActivityInput(Key = nameof(Collection))]
    public object? Collection { get; set; }

    /// <summary>When <c>true</c>, the zero-based iteration index is exposed to the body alongside the current item.</summary>
    [ActivityInput(Key = nameof(ExposeIndex), DefaultValue = "true")]
    public bool ExposeIndex { get; set; } = true;

    internal static Contracts.ActivityRegistration Register() => ControlFlowRegistration.Create<ForEach>(
        TypeKey, Icon, new(StructureKind, StructureSchemaVersion),
        [
            ControlFlowRegistration.Input<object>(nameof(Collection)) with
            {
                IsNullable = true,
                SecretBindingRefusal = Contracts.SecretBindingRefusalReason.PersistedByActivity
            },
            ControlFlowRegistration.Input<bool>(nameof(ExposeIndex)) with { DefaultValue = JsonSerializer.SerializeToElement(true) }
        ],
        [new(BodySlotName, ActivityChildSlotCardinalities.Single, "body", "Body")]);

    ValueTask<ActivityTransition> IActivity.ExecuteAsync(ActivityExecutionContext context) =>
        throw new InvalidOperationException("ForEach must be invoked through its structural callbacks.");

    private const int MaxRegisteredItems = 1_000;

    public override string? IterationOf(JsonElement? state, Contracts.ChildActivation child) => child.Tag;

    void Contracts.ICompositePublicationValidation.ValidatePublication(Contracts.CompositePublication publication) =>
        RegisteredLoop.ValidateBody(publication, nameof(ForEach), BodySlotName);

    public override void Execute(Contracts.CompositeContext context)
    {
        var items = RegisteredLoop.Read<JsonElement[]>(context, nameof(Collection), []);
        if (items.Length > MaxRegisteredItems)
        {
            context.Fault(new("foreach.items.limit", $"ForEach accepts at most {MaxRegisteredItems} items. It received {items.Length}."));
            return;
        }
        var expose = context.Input(nameof(ExposeIndex));
        var hide = expose is { ValueKind: JsonValueKind.False } ||
            expose is { ValueKind: JsonValueKind.String } text && bool.TryParse(text.GetString(), out var parsed) && !parsed;
        var body = RegisteredLoop.Body(context, BodySlotName);
        if (body is null || items.Length == 0) context.Complete();
        else Schedule(context, new RegisteredPass(body, items, 0, hide));
    }

    public override void OnChildCompleted(Contracts.CompositeContext context, Contracts.ChildCompleted child)
    {
        var pass = context.GetState<RegisteredPass>();
        if (pass?.Body != child.Child || child.Tag != RegisteredLoop.Iteration(pass.Index) || RegisteredLoop.Stop(context, child)) return;
        var next = pass.Index + 1;
        if (next >= pass.Items.Length) context.Complete();
        else Schedule(context, pass with { Index = next });
    }

    public override JsonElement? PrepareRetry(JsonElement? state, Contracts.ChildActivation child)
    {
        var pass = state?.Deserialize<RegisteredPass>(JsonBaseline.Options);
        if (pass is null || pass.Items is null || pass.Index < 0 || pass.Index >= pass.Items.Length || pass.Body != child.Child ||
            child.Tag != RegisteredLoop.Iteration(pass.Index) || child.Variables.Count != (pass.HidesIndex ? 1 : 2) ||
            !child.Variables.TryGetValue(CurrentItemVariableName, out var item) || !JsonElement.DeepEquals(item, pass.Items[pass.Index]) ||
            (!pass.HidesIndex && (!child.Variables.TryGetValue(CurrentIndexVariableName, out var index) ||
                index.ValueKind != JsonValueKind.Number || !index.TryGetInt32(out var current) || current != pass.Index)))
            return null;
        return state;
    }

    public override Contracts.StructureMigration MigrateStructure(Contracts.StructureMove move) =>
        RegisteredLoop.KeepBody(move) ?? base.MigrateStructure(move);

    internal static long? RecoveryPosition(int version, JsonElement state, Contracts.ChildActivation child)
    {
        if (version != 1 ||
            !state.TryGetProperty("body", out var body) || body.ValueKind != JsonValueKind.String || body.GetString() != child.Child ||
            !state.TryGetProperty("index", out var index) || index.ValueKind != JsonValueKind.Number ||
            !index.TryGetInt32(out var position) || position < 0 || child.Tag != RegisteredLoop.Iteration(position) ||
            !state.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array || position >= items.GetArrayLength() ||
            !state.TryGetProperty("hidesIndex", out var hides) || hides.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            return null;

        if (hides.GetBoolean()) return child.Variables.ContainsKey(CurrentIndexVariableName) ? null : position;
        return child.Variables.TryGetValue(CurrentIndexVariableName, out var saved) &&
            saved.ValueKind == JsonValueKind.Number && saved.TryGetInt32(out var savedIndex) && savedIndex == position ? position : null;
    }

    private static void Schedule(Contracts.CompositeContext context, RegisteredPass pass)
    {
        var variables = new Dictionary<string, JsonElement>(StringComparer.Ordinal) { [CurrentItemVariableName] = pass.Items[pass.Index] };
        if (!pass.HidesIndex) variables.Add(CurrentIndexVariableName, JsonSerializer.SerializeToElement(pass.Index));
        context.SetState(pass);
        context.Schedule(pass.Body, RegisteredLoop.Iteration(pass.Index), variables);
    }

    private sealed record RegisteredPass(string Body, JsonElement[] Items, int Index, bool HidesIndex);
}
