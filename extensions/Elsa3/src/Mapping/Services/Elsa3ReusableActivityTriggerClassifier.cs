using System.Text.Json;
using Elsa.Activities.Design.Core.Contracts;
using Elsa.Activities.Design.Core.Models;
using Elsa.Activities.Runtime.Core.Attributes;
using Elsa.Activities.Runtime.Core.Models;
using Elsa.Primitives.Models;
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
/// resolves to is a trigger when its catalog version says so or its registered CLR type is marked
/// <see cref="TriggerActivityAttribute"/>, the rule publication classifies trigger nodes by. A type that resolves to no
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

    private readonly Elsa3ActivityResolver? _resolver = activityLookup is null ? null : new(map, activityLookup, aliasIndex);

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

        var version = await activityLookup!.GetVersion(resolved.ActivityVersionId, cancellationToken);
        return version.ExecutionType == ActivityExecutionType.Trigger || IsClrTrigger(version);
    }

    /// <summary>Whether the version runs a registered CLR type marked as a trigger (publication's trigger rule).</summary>
    private bool IsClrTrigger(IActivityDefinitionVersion version)
    {
        if (wellKnownTypeRegistry is null ||
            !StringComparer.Ordinal.Equals(version.ConsumerKey, WellKnownRuntimeActivityConsumers.ClrActivity))
            return false;

        try
        {
            var descriptor = version.DescriptorPayload.Deserialize<ClrActivityDescriptor>(JsonBaseline.Options);
            return !string.IsNullOrWhiteSpace(descriptor?.TypeAlias) &&
                   wellKnownTypeRegistry.TryGetTypeOrDefault(descriptor.TypeAlias, out var clrType) &&
                   clrType != typeof(object) &&
                   ActivityTypeMetadata.IsTrigger(clrType);
        }
        catch (JsonException)
        {
            // An unreadable descriptor fails publication on its own; it says nothing about a trigger here.
            return false;
        }
    }
}
