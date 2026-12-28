using System.Text.Json.Nodes;

namespace Elsa.Workflows.Engine.Model;

/// <summary>
/// The host's runner for the composites a host or module installs (spec 1265, ADR 0101 slice 4): a node whose registration
/// is a composite on the public activity contract. The engine calls it for each callback of such a node, inside the turn,
/// with the node's own <see cref="CompositeContext"/>; the host creates the registered class for that one callback and
/// lets it decide over its children. A callback runs synchronously and deterministically: from the committed state, the
/// child event and the node's inputs as evaluated for it. An exception other than a binding that does not evaluate is
/// the host's to turn into a fault of the composite.
/// </summary>
internal interface INativeHostedComposites
{
    void Execute(NativeHostedComposite composite, CompositeContext context);
    void OnChildCompleted(NativeHostedComposite composite, CompositeContext context, ChildCompleted child);
    void OnChildFaulted(NativeHostedComposite composite, CompositeContext context, ChildFaulted child);

    /// <summary>Which activation of <paramref name="child"/> this is, from the composite's committed state; null when it runs each child once.</summary>
    string? IterationOf(NativeHostedComposite composite, JsonNode? state, NativeChildActivation child);

    /// <summary>Prepares the composite's state for one child retry, or declines without changing it.</summary>
    bool TryPrepareRetry(NativeHostedComposite composite, JsonNode? state, NativeChildActivation child, out JsonNode? prepared)
    {
        prepared = null;
        return false;
    }

    /// <summary>Prepares a live composite's state for a different compiled structure, without changing its waits.</summary>
    bool TryMigrateStructure(NativeHostedComposite composite, JsonNode? before, JsonNode? after, JsonNode? state, out JsonNode? prepared)
    {
        prepared = null;
        return false;
    }
}

/// <summary>An installed composite as its node pins it: the registration's type key and version, and the outcomes it may complete on.</summary>
/// <param name="Outcomes">The outcomes the node's registration declares (with those its structure adds); empty to allow any.</param>
internal sealed record NativeHostedComposite(string Activity, string? PinnedVersion, IReadOnlyList<string> Outcomes);

/// <summary>One live or scheduled activation of a child: its frame, its node, the tag it was scheduled with and its iteration variables.</summary>
internal sealed record NativeChildActivation(string Frame, string Node, string? Tag, IReadOnlyDictionary<string, JsonNode?>? Scope);

/// <summary>
/// The engine's node for an installed composite (<see cref="INativeHostedComposites"/>). It holds no behaviour of its own:
/// every callback goes to the host's runner, which creates the registered class for that callback. Its inputs are not
/// evaluated when it is created; the runner binds them through the context, where an input that does not evaluate faults
/// the composite as any binding does.
/// </summary>
internal sealed class HostedComposite : CompositeActivity
{
    internal HostedActivityRef Ref { get; init; } = new("");

    internal NativeHostedComposite Composite => new(Ref.Activity, Ref.PinnedVersion, Ref.Outcomes);

    protected internal override void Execute(CompositeContext context)
    {
        if (Runner(context) is not { } runner) return;
        if (context.Node.CompositeVariables is { Count: > 0 } variables)
            context.CreateLexicalScope(variables.ToDictionary(pair => pair.Key, pair => pair.Value.InitialValue, StringComparer.Ordinal));
        runner.Execute(Composite, context);
    }

    protected internal override void OnChildCompleted(CompositeContext context, ChildCompleted child)
    {
        if (Runner(context) is { } runner) runner.OnChildCompleted(Composite, context, child);
    }

    protected internal override void OnChildFaulted(CompositeContext context, ChildFaulted child)
    {
        if (Runner(context) is { } runner) runner.OnChildFaulted(Composite, context, child);
    }

    private INativeHostedComposites? Runner(CompositeContext context)
    {
        if (context.HostedComposites is { } runner) return runner;
        context.Fault(new ActivityFault("hosted.unavailable", $"This host runs no installed composites, so '{Ref.Activity}' cannot run."));
        return null;
    }
}
