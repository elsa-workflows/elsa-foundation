using System.Reflection;
using Elsa.Activities.Composition;

namespace Elsa.Workflows.Design.Core.Composition;

public sealed record Claim(string Provider, Fact Fact);
internal sealed record Resolution(Fact Fact, IReadOnlyList<Claim> Claims, bool Conflict = false);
public sealed record RejectedDeclaration(ActivityVersionKey Activity, string Key, string Provider, string Reason);

/// <summary>Host configuration. A package receives only a Declarations object.</summary>
public sealed class CompositionCatalog
{
    private readonly Dictionary<string, BooleanCharacteristic> _definitions = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Declarations> _sources = new(StringComparer.Ordinal);
    private readonly Dictionary<ActivityVersionKey, string> _owners = [];
    private readonly HashSet<string> _trusted = new(StringComparer.Ordinal);
    private readonly Dictionary<(ActivityVersionKey Activity, Type Definition), string> _selections = [];

    public CompositionCatalog Define<T>() where T : BooleanCharacteristic, new()
    {
        AddDefinition(new T(), allowIdentical: false);
        return this;
    }

    /// <summary>Discover owner facts on a registered implementation without constructing the activity.</summary>
    public CompositionCatalog Register(ActivityVersionKey activity, Type implementation)
    {
        return Register(activity, implementation, new Declarations());
    }

    internal CompositionCatalog Register(ActivityVersionKey activity, Type implementation, Declarations declarations)
    {
        foreach (var attribute in implementation.GetCustomAttributes<CharacteristicDeclarationAttribute>(false))
        {
            AddDefinition(attribute.Definition, allowIdentical: true);
            declarations.Add(activity, attribute);
        }

        var provider = $"{activity.TypeKey}@{activity.Version}";
        return Add(provider, declarations).Owner(activity, provider);
    }

    public CompositionCatalog Add(string provider, Declarations declarations)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(provider);
        _sources.Add(provider, declarations);
        return this;
    }

    public CompositionCatalog Owner(ActivityVersionKey activity, string provider)
    {
        _owners.Add(activity, provider);
        return this;
    }

    public CompositionCatalog Trust(string provider)
    {
        _trusted.Add(provider);
        return this;
    }

    public CompositionCatalog Select<T>(ActivityVersionKey activity, string provider) where T : BooleanCharacteristic
    {
        _selections.Add((activity, typeof(T)), provider);
        return this;
    }

    // A standalone catalog can describe arbitrary contracts. A registered host must be able to bind every selection.
    internal void ValidateRegisteredSelections()
    {
        foreach (var (activity, _) in _selections.Keys)
            if (!_owners.ContainsKey(activity))
                throw new InvalidOperationException($"Selected activity '{activity.TypeKey}@{activity.Version}' is not registered.");
    }

    public ExecutionAnalysis Build(ParticipatingChildren children)
    {
        var definitions = _definitions.Values.ToDictionary(item => item.GetType());
        var rejected = new List<RejectedDeclaration>();
        var policies = new Dictionary<(ActivityVersionKey, string), Func<Occurrence, Resolution>>();
        var remaining = _selections.Keys.ToHashSet();
        foreach (var name in _owners.Values.Concat(_trusted))
            if (!_sources.ContainsKey(name))
                throw new InvalidOperationException($"Provider '{name}' is not registered.");

        var rules = _sources.OrderBy(pair => pair.Key, StringComparer.Ordinal)
            .SelectMany(source => source.Value.Rules.Select(rule =>
                (rule.Key, Provider: source.Key, Inspect: rule.Value)));

        foreach (var group in rules.GroupBy(rule => rule.Key))
        {
            var (activity, type) = group.Key;
            if (!definitions.TryGetValue(type, out var definition))
                throw new InvalidOperationException($"Undefined characteristic '{type.Name}'.");

            var owner = _owners.GetValueOrDefault(activity);
            var declaringOwner = group.Any(rule => rule.Provider == owner) ? owner : null;
            var selected = _selections.GetValueOrDefault(group.Key);
            var accepted = new List<(string Provider, Func<Occurrence, Fact> Inspect)>();
            foreach (var rule in group)
            {
                var refusal = Refusal(rule.Provider, declaringOwner, selected);
                if (refusal != null)
                    rejected.Add(new(activity, definition.Key, rule.Provider, refusal));
                else
                    accepted.Add((rule.Provider, rule.Inspect));
            }

            if (accepted.Count == 0) continue;
            remaining.Remove(group.Key);
            policies.Add((activity, definition.Key), occurrence => Resolve(accepted.Select(rule =>
                new Claim(rule.Provider, rule.Inspect(occurrence))).ToArray()));
        }

        if (remaining.Count > 0)
        {
            var key = remaining.First();
            throw new InvalidOperationException(
                $"Cannot select '{_selections[key]}' for {key.Activity} and {key.Definition.Name}. " +
                "Select a trusted declaration for this version without overriding its owner.");
        }

        return new(children, _definitions.Values.OrderBy(item => item.Key, StringComparer.Ordinal).ToArray(),
            policies, rejected.AsReadOnly());
    }

    private void AddDefinition(BooleanCharacteristic definition, bool allowIdentical)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(definition.Key);
        if (!Enum.IsDefined(definition.Aggregation))
            throw new ArgumentException($"Unsupported aggregation for '{definition.Key}'.");
        if (_definitions.TryAdd(definition.Key, definition)) return;
        if (!allowIdentical || _definitions[definition.Key] != definition)
            throw new ArgumentException($"Duplicate characteristic definition '{definition.Key}'.");
    }

    private string? Refusal(string provider, string? declaringOwner, string? selected)
    {
        if (declaringOwner != null && provider != declaringOwner)
            return $"Protected declaration from {declaringOwner}.";
        if (declaringOwner == null && !_trusted.Contains(provider))
            return "Provider is not trusted.";
        return selected != null && selected != provider ? $"Host selected {selected}." : null;
    }

    private static Resolution Resolve(Claim[] claims)
    {
        var sources = Array.AsReadOnly(claims);
        if (claims.Length == 1) return new(claims[0].Fact, sources);
        var known = claims.Where(c => c.Fact.Value != Answer.Unknown).ToArray();
        if (known.Select(c => c.Fact.Value).Distinct().Count() > 1)
        {
            var answers = string.Join(", ", known.Select(claim => $"{claim.Provider} reports {claim.Fact.Value}"));
            return new(new(Answer.Unknown, $"Trusted providers disagree. {answers}."), sources, Conflict: true);
        }

        // A provider with no answer abstains. Preserve its explanation alongside all other claims.
        return new((known.FirstOrDefault() ?? claims[0]).Fact, sources);
    }
}
