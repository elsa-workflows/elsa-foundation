using System.Collections.Immutable;

namespace Elsa.Workflows.Design.Core.Composition;

/// <summary>Visible capabilities at a placement. Deriving one child's context cannot affect its siblings.</summary>
public sealed record Context
{
    private ImmutableDictionary<string, string> Providers { get; init; } = ImmutableDictionary<string, string>.Empty;

    public Context Provide(string key, string provider) => this with { Providers = Providers.SetItem(key, provider) };
    public Context Suppress(string key) => this with { Providers = Providers.Remove(key) };
    public string? Resolve(string key) => Providers.GetValueOrDefault(key);
}

public sealed record RequirementCheck(IReadOnlyList<Occurrence> Missing, IReadOnlyList<Occurrence> Incomplete);

public sealed record Placement(Occurrence Activity, Context Context)
{
    /// <summary>Walk every authored slot in the same stack order as Elsa's draft validators.</summary>
    public IEnumerable<Placement> Walk(Func<Placement, Occurrence, Context>? forChild = null)
    {
        var stack = new Stack<Placement>();
        stack.Push(this);
        while (stack.TryPop(out var current))
        {
            yield return current;
            foreach (var child in current.Activity.Children)
                stack.Push(new(child, forChild?.Invoke(current, child) ?? current.Context));
        }
    }

    public RequirementCheck Check(string definitionId, string requirement,
        Func<Placement, Occurrence, Context>? forChild = null)
    {
        var missing = new List<Occurrence>();
        var incomplete = new List<Occurrence>();
        foreach (var item in Walk(forChild))
        {
            if (item.Activity.IncompleteReason is not null || item.Activity.DefinitionId is null)
                incomplete.Add(item.Activity);
            if (item.Activity.DefinitionId == definitionId && item.Context.Resolve(requirement) is null)
                missing.Add(item.Activity);
        }
        return new(missing.AsReadOnly(), incomplete.AsReadOnly());
    }
}
