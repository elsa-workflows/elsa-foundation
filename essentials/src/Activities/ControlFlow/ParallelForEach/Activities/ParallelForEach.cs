using System.Text.Json;
using Elsa.Activities.ControlFlow;
using Elsa.Activities.ControlFlow.Loops;
using Elsa.Serialization.Core;
using Elsa.Workflows.Runtime.Core.Constants;

namespace Elsa.Activities.ParallelForEach.Activities;

/// <summary>
/// Looping composite. Runs its single body activity once per item of <see cref="Collection"/>, with up to
/// <see cref="MaxDegreeOfParallelism"/> passes in progress at a time, and completes with
/// <see cref="ActivityOutcomes.Done"/> when every pass has completed. Passes start in item order. A null or empty
/// collection, or an empty body, completes at once.
/// </summary>
/// <remarks>
/// The passes take turns on the run's own queue: one that waits lets the others go on, and no two run on separate
/// threads. The state holds the items and the passes that have not completed yet, so a completion counts once, also
/// after a restart. A body that completes with <see cref="ActivityOutcomes.Break"/> ends its own pass only.
/// </remarks>
[RefusesSecretBinding(nameof(Collection), SecretBindingRefusalReason.PersistedByActivity)]
[RepeatableCompositeInputs]
[Activity("Elsa.ParallelForEach", Icon = "ListRestart")]
[ActivityStructure(StructureKind, StructureSchemaVersion)]
[ActivityChildSlot(BodySlotName, "body", "Body", ActivityChildSlotCardinalities.Single)]
[ActivitySideEffectProfile(SideEffectProfile.ReplaySafe)]
[LegacyIterationVisibility(LoopItems.IndexVariableName, nameof(ExposeIndex))]
public sealed class ParallelForEach : CompositeActivity, ICompositePublicationValidation
{
    public const string BodySlotName = "ParallelForEach.Body";
    public const string StructureKind = "elsa.parallelforeach.structure";
    public const string StructureSchemaVersion = "1.0.0";

    private const int DefaultDegree = 16;
    private const int MaxDegree = 64;

    /// <summary>The collection; each item is exposed to the body for one pass.</summary>
    [ActivityInput]
    public object? Collection { get; set; }

    /// <summary>When <c>true</c>, the zero-based index is exposed to the body alongside the current item.</summary>
    [ActivityInput(DefaultValue = "true")]
    public bool ExposeIndex { get; set; } = true;

    /// <summary>How many passes may be in progress at the same time, from 1 to 64.</summary>
    [ActivityInput(DefaultValue = "16", DisplayName = "Max degree of parallelism",
        Description = "How many items may be in progress at the same time, from 1 to 64.")]
    public int MaxDegreeOfParallelism { get; set; } = DefaultDegree;

    public override string? IterationOf(JsonElement? state, ChildActivation child) => child.Tag;

    void ICompositePublicationValidation.ValidatePublication(CompositePublication publication) =>
        RegisteredLoop.ValidateBody(publication, nameof(ParallelForEach), BodySlotName);

    public override void Execute(CompositeContext context)
    {
        if (LoopItems.Read(context, nameof(Collection), nameof(ParallelForEach)) is not { } items) return;
        var degree = RegisteredLoop.Read(context, nameof(MaxDegreeOfParallelism), DefaultDegree);
        if (degree is < 1 or > MaxDegree)
        {
            context.Fault(new("parallelforeach.degree.invalid", $"ParallelForEach runs 1 to {MaxDegree} items at the same time. It was asked for {degree}."));
            return;
        }

        var body = RegisteredLoop.Body(context, BodySlotName);
        if (body is null || items.Length == 0)
        {
            context.Complete();
            return;
        }

        var passes = new Passes(body, items, Enumerable.Range(0, Math.Min(degree, items.Length)).ToList(),
            LoopItems.HidesIndex(context, nameof(ExposeIndex)));
        context.SetState(passes);
        foreach (var index in passes.Open) Schedule(context, passes, index);
    }

    public override void OnChildCompleted(CompositeContext context, ChildCompleted child)
    {
        var passes = context.GetState<Passes>() ?? throw new InvalidOperationException("Missing ParallelForEach state.");
        var ended = passes.Open.FindIndex(index => RegisteredLoop.Iteration(index) == child.Tag);
        if (passes.Body != child.Child || ended < 0) return;

        passes.Open.RemoveAt(ended);
        if (passes.Next < passes.Items.Length)
        {
            Schedule(context, passes, passes.Next);
            passes.Open.Add(passes.Next++);
        }

        context.SetState(passes);
        if (passes.Open.Count == 0 && !context.CompleteIfDescendantFaulted()) context.Complete();
    }

    /// <summary>The loop starts no further pass and leaves the open ones to the run's incident strategy, as Parallel does.</summary>
    public override void OnChildFaulted(CompositeContext context, ChildFaulted child) => context.PropagateChildFault(child);

    public override JsonElement? PrepareRetry(JsonElement? state, ChildActivation child) =>
        state is { } current && FindPass(current, child) is not null ? state : null;

    public override StructureMigration MigrateStructure(StructureMove move) =>
        RegisteredLoop.KeepBody(move) ?? base.MigrateStructure(move);

    internal static long? RecoveryPosition(int version, JsonElement state, ChildActivation child) =>
        version == 1 ? FindPass(state, child) : null;

    private static int? FindPass(JsonElement state, ChildActivation child)
    {
        if (state.Deserialize<Passes>(JsonBaseline.Options) is not { Body: not null, Items: not null, Open: not null } passes) return null;
        foreach (var index in passes.Open)
            if (index >= 0 && index < passes.Items.Length && LoopItems.IsPass(child, passes.Body, passes.Items[index], index, passes.HidesIndex))
                return index;
        return null;
    }

    private static void Schedule(CompositeContext context, Passes passes, int index) =>
        context.Schedule(passes.Body, RegisteredLoop.Iteration(index), LoopItems.Variables(passes.Items[index], index, passes.HidesIndex));

    /// <param name="Open">The indexes of the passes that have started and not completed.</param>
    private sealed record Passes(string Body, JsonElement[] Items, List<int> Open, bool HidesIndex)
    {
        /// <summary>The index of the first item without a pass.</summary>
        public int Next { get; set; } = Open.Count;
    }
}
