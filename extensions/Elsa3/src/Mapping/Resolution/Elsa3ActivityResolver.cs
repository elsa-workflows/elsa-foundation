using System.Text.Json;
using Elsa.Activities.Design.Core.Contracts;
using Elsa.Activities.Design.Core.Models;
using Elsa.Primitives.Exceptions;
using Elsa.Primitives.Models;
using Elsa.Primitives.Versioning;
using Elsa.Workflows.Design.Core.Models;
using Elsa3.Mapping.ActivityMap;
using Elsa3.Mapping.Mappings;
using Elsa3.Models;

namespace Elsa3.Mapping.Resolution;

/// <summary>
/// Resolves an Elsa 3 node to the Elsa 4 activity it becomes, for both value-flow lowering and node mapping, so the two
/// cannot disagree (spec FR-011). Order: plan replacement → built-in map → replaced-type alias → verbatim catalog key →
/// "unmapped activity type". A catalog target takes its highest valid-SemVer version; the Elsa 3 node's integer version
/// never selects it. Results are cached per Elsa 3 type name for the conversion scope.
/// </summary>
/// <remarks>Never throws for input or catalog content: a miss is an <see cref="Elsa3ResolutionFailure"/>.</remarks>
internal sealed class Elsa3ActivityResolver(
    IElsa3ActivityMap map,
    IActivityDefinitionLookup activityLookup,
    Elsa3ReplacedActivityTypeIndex? aliasIndex = null,
    Elsa.Serialization.Core.IWellKnownTypeRegistry? wellKnownTypeRegistry = null)
{
    private const string OutcomesFacetKind = "elsa.outcomes";
    private static readonly JsonSerializerOptions FacetJsonOptions = new(Elsa.Serialization.Core.JsonBaseline.Options);
    private readonly Dictionary<string, Elsa3Resolution> _byType = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Elsa3Resolution> _byTypeKey = new(StringComparer.Ordinal);

    /// <summary>Resolves <paramref name="node"/>, honouring the plan's <paramref name="replacements"/> first.</summary>
    public async ValueTask<Elsa3Resolution> ResolveAsync(
        Elsa3Activity node,
        IReadOnlyDictionary<string, Elsa3ActivityExactReplacement> replacements,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(node);
        ArgumentNullException.ThrowIfNull(replacements);
        if (!string.IsNullOrWhiteSpace(node.NodeId) && replacements.TryGetValue(node.NodeId, out var replacement))
            return Elsa3Resolution.Resolved(FromReplacement(replacement));

        var type = node.Type ?? string.Empty;
        if (_byType.TryGetValue(type, out var cached))
            return cached;

        var resolution = await ResolveTypeAsync(type, cancellationToken);
        _byType[type] = resolution;
        return resolution;
    }

    /// <summary>Resolves an Elsa 4 catalog type key directly, for activities the conversion emits itself (e.g. Complete).</summary>
    public async ValueTask<Elsa3Resolution> ResolveCatalogTypeKeyAsync(string activityTypeKey, CancellationToken cancellationToken)
    {
        if (_byTypeKey.TryGetValue(activityTypeKey, out var cached))
            return cached;

        var resolution = await ResolveCatalogAsync(activityTypeKey, Elsa3ResolvedSource.BuiltInMap, null, cancellationToken)
                         ?? Elsa3Resolution.Failed(
                             Elsa3ActivityDiagnosticCodes.VersionUnavailable,
                             $"Elsa 4 activity '{activityTypeKey}' has no valid version in the activity catalog.",
                             "Install the Elsa 4 module that provides this activity and reconcile the catalog before converting.");
        _byTypeKey[activityTypeKey] = resolution;
        return resolution;
    }

    private async ValueTask<Elsa3Resolution> ResolveTypeAsync(string type, CancellationToken cancellationToken)
    {
        var entry = map.Find(type);
        if (entry is not null)
            return await ResolveEntryAsync(entry, cancellationToken);

        // A built-in entry wins over an alias; an alias wins over the type used verbatim as a catalog key.
        if (aliasIndex is not null && !string.IsNullOrWhiteSpace(type))
        {
            var alias = await aliasIndex.FindAsync(type, cancellationToken);
            if (alias.Failure is { } failure)
                return Elsa3Resolution.Failed(failure.Code, failure.Message, failure.Guidance);
            if (alias.DefinitionId is not null &&
                await ResolveCatalogAsync(alias.DefinitionId, Elsa3ResolvedSource.Alias, null, cancellationToken) is { } aliased)
                return aliased;
        }

        if (!string.IsNullOrWhiteSpace(type))
        {
            var verbatim = await ResolveCatalogAsync(type, Elsa3ResolvedSource.Verbatim, null, cancellationToken);
            if (verbatim is not null)
                return verbatim;
        }

        return Elsa3Resolution.Failed(
            Elsa3ActivityDiagnosticCodes.UnmappedType,
            $"Elsa 3 activity type '{type}' is not mapped to an Elsa 4 activity, not claimed by a replaced-type alias and not an Elsa 4 catalog key.",
            "Rebuild the activity for Elsa 4 and mark it [ReplacesActivityType(\"" + type + "\")]. Or, in Elsa 3, remove the activity: what it did is then lost (its effect, and any output a later activity reads from it), " +
            "so do that only when the workflow no longer needs it. Removing it also removes its connections: in a Flowchart, delete the connections whose 'source.activity' or 'target.activity' is this activity's id " +
            "and connect each activity that led to it to each activity that followed it; in a Sequence the next activity follows by itself.",
            // A node without a type names no component to build, so the metadata carries no ComponentName then.
            string.IsNullOrWhiteSpace(type)
                ? null
                : new Dictionary<string, string>(StringComparer.Ordinal) { [Elsa3MigrationDiagnosticMetadataKeys.ComponentName] = type });
    }

    private async ValueTask<Elsa3Resolution> ResolveEntryAsync(Elsa3ActivityMapEntry entry, CancellationToken cancellationToken)
    {
        switch (entry.Target)
        {
            case Elsa3ActivityTarget.CatalogActivity catalog:
                return await ResolveCatalogAsync(catalog.ActivityTypeKey, Elsa3ResolvedSource.BuiltInMap, entry, cancellationToken)
                       ?? Elsa3Resolution.Failed(
                           Elsa3ActivityDiagnosticCodes.VersionUnavailable,
                           $"Elsa 3 activity type '{entry.Elsa3TypeName}' maps to Elsa 4 activity '{catalog.ActivityTypeKey}', which has no valid version in the activity catalog.",
                           "Install the Elsa 4 module that provides this activity and reconcile the catalog before converting.");
            case Elsa3ActivityTarget.Intrinsic intrinsic:
                return Elsa3Resolution.Resolved(Elsa3IntrinsicContracts.Resolve(intrinsic.ActivityVersionId, entry));
            case Elsa3ActivityTarget.GraphConstruct:
                // Consumed by graph conversion, never placed as a node, so it needs no catalog version (spec 239 R-2).
                return Elsa3Resolution.Resolved(new Elsa3ResolvedActivity(
                    Elsa3ResolvedSource.GraphConstruct, entry, string.Empty, null, [], [], null)
                {
                    Outcomes = Elsa3ActivityOutcomes.None
                });
            case Elsa3ActivityTarget.NoCounterpart none:
                return Elsa3Resolution.Failed(
                    Elsa3ActivityDiagnosticCodes.NoCounterpart,
                    $"Elsa 3 activity type '{entry.Elsa3TypeName}' has no Elsa 4 counterpart: {none.Reason}",
                    "Elsa 4 has no activity that does the same. In Elsa 3, replace this activity by activities that do convert, or remove it when the workflow does not need it, and run the migration again.");
            default:
                throw new InvalidOperationException($"Unknown activity target '{entry.Target.GetType().Name}'.");
        }
    }

    /// <summary>
    /// The highest valid-SemVer catalog version of <paramref name="idOrTypeKey"/>, or null when the catalog has no such
    /// definition or no valid version.
    /// </summary>
    private async ValueTask<Elsa3Resolution?> ResolveCatalogAsync(
        string idOrTypeKey,
        Elsa3ResolvedSource source,
        Elsa3ActivityMapEntry? entry,
        CancellationToken cancellationToken)
    {
        try
        {
            var definition = await activityLookup.GetDefinition(idOrTypeKey, cancellationToken);
            var versions = await activityLookup.ListVersions(definition.Id, cancellationToken);
            var highest = versions
                .Select(summary => (summary, valid: SemVer.TryParse(summary.Version, out var semVer), semVer))
                .Where(item => item.valid)
                .OrderByDescending(item => item.semVer)
                .ThenBy(item => item.summary.Id, StringComparer.Ordinal)
                .Select(item => item.summary)
                .FirstOrDefault();
            if (highest is null)
                return null;

            var version = await activityLookup.GetVersion(highest.Id, cancellationToken);
            Elsa3StructureContract? structure;
            Elsa3ActivityOutcomes outcomes;
            try
            {
                structure = ReadStructure(version.DesignFacets);
                outcomes = ReadOutcomes(version.DesignFacets);
            }
            catch (JsonException exception)
            {
                return Elsa3Resolution.Failed(
                    Elsa3ActivityDiagnosticCodes.StructureUnreadable,
                    $"Elsa 4 activity '{definition.ActivityTypeKey}' version '{version.Version}' has a structure or outcomes facet that cannot be read: {exception.Message}",
                    "Reconcile the activity catalog so the version's design facets are rewritten, then convert again.");
            }

            return Elsa3Resolution.Resolved(new Elsa3ResolvedActivity(
                source,
                entry,
                version.Id,
                definition.ActivityTypeKey,
                version.Inputs.ToArray(),
                version.Outputs.ToArray(),
                structure)
            {
                Version = version.Version,
                Outcomes = outcomes,
                IsTrigger = Elsa3ActivityTriggerRule.IsTrigger(version, wellKnownTypeRegistry)
            });
        }
        catch (EntityNotFoundException)
        {
            return null;
        }
    }

    private static Elsa3StructureContract? ReadStructure(IEnumerable<ActivityDesignFacet> facets)
    {
        if (!ActivityStructureDesignFacetReader.TryReadSingle(facets, out var facet) || facet is null)
            return null;

        var payload = facet.Payload.Deserialize<ActivityStructureDesignFacetPayload>(FacetJsonOptions);
        return payload is null ? null : new Elsa3StructureContract(facet.Kind, facet.SchemaVersion, payload);
    }

    private static Elsa3ResolvedActivity FromReplacement(Elsa3ActivityExactReplacement replacement) =>
        new(
            Elsa3ResolvedSource.Replacement,
            null,
            replacement.ActivityVersionId,
            null,
            replacement.Inputs.ToArray(),
            replacement.OutputNames
                .Order(StringComparer.Ordinal)
                .Select(name => new OutputDefinition(name, name, new TypeReference(TypeAliasConvention.AnyAlias), null, name, null, true))
                .ToArray(),
            null)
        {
            // The reusable's contract outcomes; its graph activity completes with these names (spec 239 R-3).
            Outcomes = replacement.OutcomeNames is { } names
                ? new Elsa3ActivityOutcomes(names.Order(StringComparer.Ordinal).ToArray())
                : Elsa3ActivityOutcomes.DoneOnly
        };

    /// <summary>
    /// The outcomes a catalog version emits, from its <c>elsa.outcomes</c> facet
    /// (<c>{ ports: [{ name }], dynamicOutcomes?: { kind, source, unmatched } }</c>); no facet means <c>Done</c>.
    /// </summary>
    private static Elsa3ActivityOutcomes ReadOutcomes(IEnumerable<ActivityDesignFacet> facets)
    {
        var facet = facets.FirstOrDefault(candidate => StringComparer.Ordinal.Equals(candidate.Kind, OutcomesFacetKind));
        if (facet is null)
            return Elsa3ActivityOutcomes.DoneOnly;

        var payload = facet.Payload;
        if (payload.ValueKind != JsonValueKind.Object)
            throw new JsonException("The outcomes facet payload is not an object.");

        var ports = new List<string>();
        if (payload.TryGetProperty("ports", out var portsElement) && portsElement.ValueKind == JsonValueKind.Array)
        {
            foreach (var port in portsElement.EnumerateArray())
            {
                if (port.ValueKind == JsonValueKind.Object &&
                    port.TryGetProperty("name", out var name) &&
                    name.ValueKind == JsonValueKind.String &&
                    !string.IsNullOrWhiteSpace(name.GetString()))
                    ports.Add(name.GetString()!);
            }
        }

        Elsa3DynamicOutcomes? dynamic = null;
        if (payload.TryGetProperty("dynamicOutcomes", out var dynamicElement) &&
            dynamicElement.ValueKind == JsonValueKind.Object &&
            dynamicElement.TryGetProperty("source", out var source) &&
            source.ValueKind == JsonValueKind.String &&
            !string.IsNullOrWhiteSpace(source.GetString()))
        {
            var unmatched = dynamicElement.TryGetProperty("unmatched", out var unmatchedElement) && unmatchedElement.ValueKind == JsonValueKind.String
                ? unmatchedElement.GetString()
                : null;
            // A catalog without the flag predates the Done rule: its items always selected one outcome.
            var selectsOnEveryCompletion = !dynamicElement.TryGetProperty("selectsOnEveryCompletion", out var selects) ||
                                           selects.ValueKind != JsonValueKind.False;
            dynamic = new Elsa3DynamicOutcomes(source.GetString()!, unmatched, selectsOnEveryCompletion);
        }

        return ports.Count == 0 && dynamic is null ? Elsa3ActivityOutcomes.DoneOnly : new Elsa3ActivityOutcomes(ports, dynamic);
    }
}
