using System.Text.Json;

namespace Elsa.Activities;

/// <summary>A composite decides which children to schedule and what to do on each child transition.</summary>
public abstract class CompositeActivity : IActivityImplementation
{
    public virtual int StateVersion => 1;

    public abstract void Execute(CompositeContext context);
    public abstract void OnChildCompleted(CompositeContext context, ChildCompleted child);

    public virtual void OnChildFaulted(CompositeContext context, ChildFaulted child) => context.Fault(child.Fault);

    /// <summary>Returns the stable occurrence of this child within the composite, or null when it runs once.</summary>
    public virtual string? IterationOf(JsonElement? state, ChildActivation child) => null;

    /// <summary>Returns the child nodes from which a workflow may start for this compiled structure.</summary>
    public virtual IReadOnlyList<string> StartChildren(JsonElement? structure) => [];

    /// <summary>Validates an executable occurrence and returns its entry children or a diagnostic for its author.</summary>
    public bool TryGetPublicationStartChildren(JsonElement? structure, IReadOnlySet<string> inputs,
        IReadOnlyList<(string Slot, string Child)> children, out IReadOnlyList<string> entries, out string? refusal)
    {
        try
        {
            if (this is ICompositePublicationValidation validation)
                validation.ValidatePublication(new(structure, inputs, children));
            entries = StartChildren(structure);
            refusal = null;
            return true;
        }
        catch (CompositeStructureException invalid)
        {
            entries = [];
            refusal = invalid.Message;
            return false;
        }
    }

    /// <summary>Returns the state from which a faulted child may run again, or null when retry is unavailable.</summary>
    public virtual JsonElement? PrepareRetry(JsonElement? state, ChildActivation child) => null;

    public virtual JsonElement MigrateState(int fromVersion, JsonElement state) =>
        fromVersion == StateVersion ? state : throw new ActivityStateVersionException(fromVersion, StateVersion);

    public virtual StructureMigration MigrateStructure(StructureMove move) =>
        new(null, new ActivityFault("activity.structure.migration.unsupported", "This composite cannot move live state to a different structure."));
}

/// <summary>Raised when the activity cannot read the recorded state version.</summary>
public sealed class ActivityStateVersionException(int fromVersion, int stateVersion)
    : InvalidOperationException($"State version {fromVersion} cannot be read as version {stateVersion}.")
{
    public ActivityFault Fault { get; } = new("activity.state.version.unsupported", $"State version {fromVersion} cannot be read as version {stateVersion}.");
}

/// <summary>The callbacks and data the engine exposes to one composite activation.</summary>
public abstract class CompositeContext
{
    public abstract string ActivityId { get; }

    /// <summary>The persisted identity of this occurrence of the composite.</summary>
    public abstract string ActivationId { get; }
    public abstract IReadOnlyList<ChildActivation> Running { get; }
    public abstract string? StartAt { get; }

    public abstract IReadOnlyList<string> Children(string slot);
    public abstract T? Structure<T>();
    public abstract JsonElement? Input(string key);
    public abstract T? GetState<T>();
    public abstract void SetState<T>(T state);
    public abstract void Schedule(string child, string? tag = null, IReadOnlyDictionary<string, JsonElement>? variables = null);

    /// <summary>Schedules a child whose own recoverable fault leaves this occurrence pending for operator retry.</summary>
    public virtual void ScheduleForRetry(string child, string? tag = null, IReadOnlyDictionary<string, JsonElement>? variables = null) =>
        throw new NotSupportedException("This host does not support selectively retryable children.");
    public abstract void Cancel(string activation);

    /// <summary>Completes on an outcome. Only a <see cref="CompositeActivity{TResult}"/> may give a result.</summary>
    public abstract void Complete(string outcome = "Done", JsonElement? result = null);

    /// <summary>Completes with an ordered selection. An empty selection takes no outcome.</summary>
    public virtual void CompleteWithOutcomes(IReadOnlyList<string> outcomes, JsonElement? result = null)
    {
        ArgumentNullException.ThrowIfNull(outcomes);
        if (outcomes.Count == 1)
            Complete(outcomes[0], result);
        else
            throw new NotSupportedException("This context cannot commit multiple outcomes or an empty selection.");
    }
    /// <summary>Ends this activation without outputs when a descendant faulted under ContinueWithIncidents.</summary>
    public virtual bool CompleteIfDescendantFaulted() => false;

    public abstract void Fault(ActivityFault fault);

    /// <summary>
    /// Propagates the same notification received by the current <see cref="CompositeActivity.OnChildFaulted"/> callback.
    /// The host applies its incident strategy to any work already scheduled.
    /// </summary>
    public virtual void PropagateChildFault(ChildFaulted child) => Fault(child.Fault);

    public abstract void Record(JsonElement entry);
}

/// <summary>A composite that completes with a value: pass it as the result of <see cref="CompositeContext.Complete"/>.</summary>
/// <typeparam name="TResult">The type the catalog declares for that value, as for <see cref="Activity{TResult}"/>.</typeparam>
public abstract class CompositeActivity<TResult> : CompositeActivity;

/// <summary>One live occurrence of a child, identified independently of the child node.</summary>
public sealed record ChildActivation(
    string Activation, string Child, string? Tag, IReadOnlyDictionary<string, JsonElement> Variables);

public sealed record ChildCompleted(string Activation, string Child, string Outcome, JsonElement? Result, string? Tag)
{
    /// <summary>The selected outcomes in order, or null when the child selected only <see cref="Outcome"/>.</summary>
    public IReadOnlyList<string>? Outcomes { get; init; }

    /// <summary>Whether the child faulted under ContinueWithIncidents. A named Faulted outcome does not set this flag.</summary>
    public bool Faulted { get; init; }
}

public sealed record ChildFaulted(string Activation, string Child, ActivityFault Fault, string? Tag);

/// <summary>Supplies the compiled structures and state when moving a live composite to another executable.</summary>
public sealed class StructureMove(JsonElement from, JsonElement to, JsonElement? state)
{
    public JsonElement? State { get; } = state;

    public T? From<T>() => ActivityValues.FromJson<T>(from);

    public T? To<T>() => ActivityValues.FromJson<T>(to);
}

/// <summary>Either the migrated state or the activity's reason the move is refused.</summary>
public sealed record StructureMigration(JsonElement? State, ActivityFault? Refusal = null);

// Module-owned callbacks that read their bindings before altering state, scheduling work or producing effects.
// A retried OnChildCompleted is told of its child without the child's result, so one that reads the result cannot be marked.
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
internal sealed class RepeatableCompositeInputsAttribute(bool onStart = true, bool onBodyCompleted = false) : Attribute
{
    internal bool OnStart { get; } = onStart;
    internal bool OnBodyCompleted { get; } = onBodyCompleted;
}

// A module validates its own structure against the compiled graph before that graph can serve.
internal interface ICompositePublicationValidation
{
    void ValidatePublication(CompositePublication publication);
}

internal sealed class CompositePublication(
    JsonElement? structure,
    IReadOnlySet<string> inputs,
    IReadOnlyList<(string Slot, string Child)> children)
{
    internal IReadOnlySet<string> Inputs => inputs;

    internal T? Read<T>() => ActivityValues.FromJson<T>(structure);

    internal void RequireChildren(string activity, IEnumerable<(string Slot, string? Child)> expected)
    {
        var placed = expected.Where(child => child.Child is not null).Select(child => (child.Slot, child.Child!)).ToArray();
        if (placed.Length != children.Count || placed.Distinct().Count() != placed.Length || !placed.ToHashSet().SetEquals(children))
            throw new CompositeStructureException($"The compiled {activity} children do not match its child slots. Republish the workflow from source.");
    }
}

// Opts a legacy module into the declared scopes embedded by the existing publication compiler.
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
internal sealed class ReadsPublishedScopeDeclarationsAttribute : Attribute;

// Retains the visibility of older publications that projected a disabled value from object syntax.
[AttributeUsage(AttributeTargets.Class, AllowMultiple = true, Inherited = false)]
internal sealed class LegacyIterationVisibilityAttribute(string name, string hideWhenFalse) : Attribute
{
    public string Name { get; } = name;
    public string HideWhenFalse { get; } = hideWhenFalse;
}

// A module may read an older compiled payload without changing the catalog's current descriptor.
[AttributeUsage(AttributeTargets.Class, AllowMultiple = true, Inherited = false)]
internal sealed class ReadsCompositeStructureVersionAttribute(string version) : Attribute
{
    public string Version { get; } = version;
}

// Only module-authored, value-free publication diagnostics are carried back to the author.
internal sealed class CompositeStructureException(string message) : InvalidOperationException(message);

// The production context always completes normally. The Native conformance runner alone can perturb the join.
internal interface ICompositeCompletionMutation
{
    bool AllowsRepeatedCompletion { get; }
    void ReportCompletionWithoutEndingActivation();
}
