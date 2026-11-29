using Elsa.Activities.Design.Core.Contracts;
using Elsa.Activities.Runtime.Core.Attributes;
using Elsa.Serialization.Core;
using Elsa3.Activities.Design.Import.Contracts;
using Elsa3.Mapping.ActivityMap;
using Elsa3.Mapping.Conversion;
using Elsa3.Mapping.Mappings;
using Elsa3.Mapping.Resolution;
using Elsa3.Models;

namespace Elsa3.Mapping.Services;

/// <summary>
/// Classifies an Elsa 3 activity type the way conversion resolves it. A built-in map entry decides by the rule conversion
/// uses for the start node (spec 248): a mapped type without a <c>canStartWorkflow</c> rule is a non-trigger. Any other
/// type is resolved like the converter does (replaced-type alias, then verbatim catalog key), and the Elsa 4 activity it
/// resolves to is a trigger by <see cref="Elsa3ActivityTriggerRule"/> (catalog execution type, or
/// <see cref="TriggerActivityAttribute"/> on its registered CLR type), the rule publication classifies trigger nodes by;
/// graph conversion's start-path check uses the same rule. A type that resolves to no
/// Elsa 4 activity is not known: conversion reports it as unmapped (#6312).
/// </summary>
internal sealed class Elsa3ReusableActivityTriggerClassifier(
    IElsa3ActivityMap map,
    IActivityDefinitionLookup? activityLookup = null,
    Elsa3ReplacedActivityTypeIndex? aliasIndex = null,
    IWellKnownTypeRegistry? wellKnownTypeRegistry = null) : IReusableActivityTriggerClassifier
{
    private static readonly IReadOnlyDictionary<string, Elsa3ActivityExactReplacement> NoReplacements =
        new Dictionary<string, Elsa3ActivityExactReplacement>(StringComparer.Ordinal);

    private readonly Elsa3ActivityResolver? _resolver = activityLookup is null ? null : new(map, activityLookup, aliasIndex, wellKnownTypeRegistry);

    public async ValueTask<bool?> IsTriggerAsync(string elsa3ActivityType, CancellationToken cancellationToken = default)
    {
        var type = elsa3ActivityType ?? string.Empty;
        if (map.Find(type) is { } entry)
            return !Elsa3ActivityNormalizer.IsNonTrigger(entry);
        if (_resolver is null || string.IsNullOrWhiteSpace(type))
            return null;

        var resolution = await _resolver.ResolveAsync(new Elsa3Activity { Type = type }, NoReplacements, cancellationToken);
        if (resolution.Activity is not { Source: Elsa3ResolvedSource.Alias or Elsa3ResolvedSource.Verbatim } resolved)
            return null;

        return resolved.IsTrigger;
    }
}
