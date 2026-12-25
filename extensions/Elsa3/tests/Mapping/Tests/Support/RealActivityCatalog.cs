using System.Reflection;
using System.Text.Json;
using CShells.Features;
using Elsa.Activities;
using Elsa.Activities.Design.Core.Contracts;
using Elsa.Activities.Design.Core.Models;
using Elsa.Activities.Design.Core.Reconciliation;
using Elsa.Activities.Design.Core.Reconciliation.Models;
using Elsa.Activities.Design.Persistence.Core.Entities;
using Elsa.Activities.Design.Persistence.Core.Stores;
using Elsa.Activities.Design.Reconciliation.Clr.Options;
using Elsa.Activities.Design.Reconciliation.Clr.Services;
using Elsa.Activities.ControlFlow;
using Elsa.Activities.Primitives;
using Elsa.Activities.Scheduling;
using Elsa.Activities.Sequence;
using Elsa.Primitives.Exceptions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using CompleteActivity = Elsa.Activities.Graph.Runtime.Activities.Complete;
using DelayActivity = Elsa.Activities.Scheduling.Activities.Delay;
using DispatchWorkflowActivity = Elsa.Activities.DispatchWorkflow.Runtime.Activities.DispatchWorkflow;
using FlowchartActivity = Elsa.Activities.Flowchart.Activities.Flowchart;
using HttpEndpointActivity = Elsa.Activities.Http.Activities.HttpEndpoint;
using IfActivity = Elsa.Activities.If.Activities.If;
using RunJavaScriptActivity = Elsa.Activities.Scripting.Activities.RunJavaScript;
using SequenceActivity = Elsa.Activities.Sequence.Activities.Sequence;
using WriteLineActivity = Elsa.Activities.Primitives.Activities.WriteLine;

namespace Elsa3.Mapping.Tests.Support;

/// <summary>
/// An activity catalog built the way CLR reconciliation builds it: the shipped Elsa 4 modules' activity registrations,
/// and the real <see cref="ClrAssemblyScanner"/> over the shipped activity assemblies that do not register yet, with the
/// reconciler's stable definition and version ids. Tests
/// resolve real type keys, versions, input keys, slots and outcomes through it (spec 236 SC-002), never a stub that
/// answers any key.
/// </summary>
internal sealed class RealActivityCatalog : IActivityDefinitionLookup, IActivityDefinitionVersionStore
{
    private static readonly Lazy<IReadOnlyList<ActivityVersionReconciliationModel>> Shipped = new(() => [.. Scan(ShippedAssemblies!), .. ReadRegistered(services =>
    {
        IShellFeature[] modules =
        [
            new ActivitiesPrimitivesFeature(), new KernelActivitiesSchedulingFeature(), new ActivitiesControlFlowFeature(),
            new ActivitiesSequenceFeature()
        ];
        foreach (var module in modules)
            module.ConfigureServices(services);
    })]);

    private readonly List<CatalogVersion> _versions = [];

    private RealActivityCatalog(IEnumerable<ActivityVersionReconciliationModel> models)
    {
        foreach (var model in models)
            Add(model);
    }

    /// <summary>
    /// One anchor type per shipped activity assembly the map targets. Referencing a type makes the compiler enforce
    /// the project reference.
    /// </summary>
    public static IReadOnlyList<Type> Anchors { get; } =
    [
        typeof(IfActivity),
        typeof(SequenceActivity),
        typeof(FlowchartActivity),
        typeof(WriteLineActivity),
        typeof(DelayActivity),
        typeof(HttpEndpointActivity),
        typeof(DispatchWorkflowActivity),
        typeof(RunJavaScriptActivity),
        typeof(CompleteActivity),
    ];

    private static IReadOnlyList<Assembly> ShippedAssemblies { get; } =
        Anchors.Select(anchor => anchor.Assembly).Distinct().ToArray();

    /// <summary>Every activity version the shipped assemblies declare, as CLR reconciliation records them.</summary>
    public static IReadOnlyList<ActivityVersionReconciliationModel> ShippedModels => Shipped.Value;

    /// <summary>A catalog holding every shipped activity at its reconciled version.</summary>
    public static RealActivityCatalog Create() => new(Shipped.Value);

    /// <summary>A catalog holding the shipped activities plus every activity in <paramref name="assemblies"/>.</summary>
    public static RealActivityCatalog CreateWith(params Assembly[] assemblies) =>
        new(Shipped.Value.Concat(Scan(assemblies)));

    /// <summary>A catalog holding the shipped activities plus the activities that <paramref name="register"/> installs.</summary>
    public static RealActivityCatalog CreateWith(Action<IServiceCollection> register) =>
        new(Shipped.Value.Concat(ReadRegistered(register)));

    /// <summary>All versions currently in the catalog.</summary>
    public IReadOnlyList<IActivityDefinitionVersion> Versions => _versions;

    /// <summary>Adds a version of an existing type at <paramref name="version"/>, cloned from its first version.</summary>
    public RealActivityCatalog WithVersion(string activityTypeKey, string version)
    {
        var template = _versions.First(item => StringComparer.Ordinal.Equals(item.Definition.ActivityTypeKey, activityTypeKey));
        _versions.Add(template with
        {
            Id = ActivityCatalogStableIds.VersionId(activityTypeKey, version)!,
            Version = version
        });
        return this;
    }

    /// <summary>
    /// Adds a test activity at version 1.0.0 under <paramref name="activityTypeKey"/> (a key no shipped activity uses),
    /// declaring <paramref name="inputs"/>; an Elsa 3 node of that type resolves to it verbatim.
    /// </summary>
    public RealActivityCatalog WithActivity(string activityTypeKey, params InputDefinition[] inputs)
    {
        Add(new ActivityVersionReconciliationModel(
            null, "1.0.0", activityTypeKey, activityTypeKey, "Test", null,
            "elsa.clr-activity", "1", "elsa.clr-activity", "1", new object(),
            inputs, [], [], ActivityExecutionType.Action));
        return this;
    }

    /// <summary>
    /// Adds a newer version of <paramref name="activityTypeKey"/> without the design facet <paramref name="facetKind"/>,
    /// as when an activity drops a declaration in a new version.
    /// </summary>
    public RealActivityCatalog WithVersionWithoutFacet(string activityTypeKey, string version, string facetKind)
    {
        var template = _versions.First(item => StringComparer.Ordinal.Equals(item.Definition.ActivityTypeKey, activityTypeKey));
        _versions.Add(template with
        {
            Id = ActivityCatalogStableIds.VersionId(activityTypeKey, version)!,
            Version = version,
            DesignFacets = template.DesignFacets.Where(facet => facet.Kind != facetKind).ToArray()
        });
        return this;
    }

    /// <summary>
    /// Corrupts the structure facet of every version of <paramref name="activityTypeKey"/>: the facet keeps its shape,
    /// but a slot is not an object, so reading it fails.
    /// </summary>
    public RealActivityCatalog WithUnreadableStructure(string activityTypeKey)
    {
        for (var index = 0; index < _versions.Count; index++)
        {
            var version = _versions[index];
            if (!StringComparer.Ordinal.Equals(version.Definition.ActivityTypeKey, activityTypeKey))
                continue;
            _versions[index] = version with
            {
                DesignFacets = version.DesignFacets
                    .Select(facet => facet.Payload.ValueKind == JsonValueKind.Object && facet.Payload.TryGetProperty("slots", out _)
                        ? new ActivityDesignFacet(facet.Kind, facet.SchemaVersion, WithSlots(facet.Payload, "[5]"))
                        : facet)
                    .ToArray()
            };
        }

        return this;
    }

    private static JsonElement WithSlots(JsonElement payload, string slots)
    {
        var node = System.Text.Json.Nodes.JsonNode.Parse(payload.GetRawText())!.AsObject();
        node["slots"] = System.Text.Json.Nodes.JsonNode.Parse(slots);
        return JsonSerializer.SerializeToElement(node);
    }

    /// <summary>Adds a version whose version string is not valid SemVer, which resolution must ignore.</summary>
    public RealActivityCatalog WithInvalidVersion(string activityTypeKey, string version)
    {
        var template = _versions.First(item => StringComparer.Ordinal.Equals(item.Definition.ActivityTypeKey, activityTypeKey));
        _versions.Add(template with { Id = $"{template.Id}:invalid:{version}", Version = version });
        return this;
    }

    /// <summary>Removes every version of <paramref name="activityTypeKey"/>, keeping its definition.</summary>
    public RealActivityCatalog WithoutVersions(string activityTypeKey)
    {
        var definition = _versions.First(item => StringComparer.Ordinal.Equals(item.Definition.ActivityTypeKey, activityTypeKey)).Definition;
        _versions.RemoveAll(item => ReferenceEquals(item.Definition, definition));
        _orphanDefinitions.Add(definition);
        return this;
    }

    private readonly List<IActivityDefinition> _orphanDefinitions = [];
    private readonly HashSet<string> _removedDefinitionIds = new(StringComparer.Ordinal);

    /// <summary>
    /// Marks the definition of <paramref name="activityTypeKey"/> removed, as reconciliation does when its provider no
    /// longer ships it: its versions stay in the store, but the picker query no longer lists it.
    /// </summary>
    public RealActivityCatalog WithRemoved(string activityTypeKey)
    {
        _removedDefinitionIds.Add(ActivityCatalogStableIds.DefinitionId(activityTypeKey)!);
        return this;
    }

    /// <summary>The catalog version id of the highest shipped version of <paramref name="activityTypeKey"/>.</summary>
    public string VersionIdOf(string activityTypeKey) =>
        _versions.First(item => StringComparer.Ordinal.Equals(item.Definition.ActivityTypeKey, activityTypeKey)).Id;

    public Task<IActivityDefinition> GetDefinition(string idOrActivityTypeKey, CancellationToken cancellationToken = default)
    {
        var definition = Definitions()
            .FirstOrDefault(item => StringComparer.Ordinal.Equals(item.Id, idOrActivityTypeKey) ||
                                    StringComparer.Ordinal.Equals(item.ActivityTypeKey, idOrActivityTypeKey));
        return definition is null
            ? Task.FromException<IActivityDefinition>(new EntityNotFoundException($"Activity definition could not be found for activity-type-key/id '{idOrActivityTypeKey}'"))
            : Task.FromResult(definition);
    }

    public Task<IEnumerable<IActivityDefinition>> ListDefinitions(
        string? id = null,
        string? category = null,
        string? searchTerm = null,
        string? displayName = null,
        string? description = null,
        bool? tenantAgnostic = null,
        CancellationToken cancellationToken = default) =>
        Task.FromResult<IEnumerable<IActivityDefinition>>(Definitions().Where(item => !_removedDefinitionIds.Contains(item.Id)).ToArray());

    public Task<IActivityDefinitionVersion> GetVersion(string versionId, CancellationToken cancellationToken = default)
    {
        var version = _versions.FirstOrDefault(item => StringComparer.Ordinal.Equals(item.Id, versionId));
        return version is null
            ? Task.FromException<IActivityDefinitionVersion>(new EntityNotFoundException($"Activity version '{versionId}' could not be found."))
            : Task.FromResult<IActivityDefinitionVersion>(version);
    }

    public Task<IActivityDefinitionVersion?> FindVersion(string versionId, CancellationToken cancellationToken = default) =>
        Task.FromResult<IActivityDefinitionVersion?>(_versions.FirstOrDefault(item => StringComparer.Ordinal.Equals(item.Id, versionId)));

    public Task<IEnumerable<ActivityDefinitionVersionSummary>> ListVersions(string definitionId, CancellationToken cancellationToken = default) =>
        Task.FromResult<IEnumerable<ActivityDefinitionVersionSummary>>(_versions
            .Where(item => StringComparer.Ordinal.Equals(item.DefinitionId, definitionId))
            .Select(item => new ActivityDefinitionVersionSummary(item.Id, item.Version, DateTimeOffset.UnixEpoch, item.ExecutionType))
            .ToArray());

    public Task<IReadOnlyList<ActivityDefinitionVersion>> ListAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<ActivityDefinitionVersion>>(_versions.Select(item => ActivityDefinitionVersion.From(item)).ToArray());

    public Task<ActivityDefinitionVersion> GetAsync(string versionId, CancellationToken cancellationToken = default) =>
        Task.FromResult(ActivityDefinitionVersion.From(_versions.Single(item => item.Id == versionId)));

    public Task<ActivityDefinitionVersion> GetWithDefinitionAsync(string versionId, CancellationToken cancellationToken = default) =>
        GetAsync(versionId, cancellationToken);

    public Task<ActivityDefinitionVersion?> FindByDefinitionAndSortKeyAsync(string definitionId, string semVerSortKey, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("The conversion tests read the catalog through ListAsync only.");

    public Task<IReadOnlyList<ActivityDefinitionVersion>> ListByDefinitionAsync(string definitionId, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<ActivityDefinitionVersion>>(_versions.Where(item => item.DefinitionId == definitionId).Select(item => ActivityDefinitionVersion.From(item)).ToArray());

    public Task<IReadOnlyList<ActivityDefinitionVersion>> ListByDefinitionIdsAsync(IEnumerable<string> definitionIds, CancellationToken cancellationToken = default)
    {
        var ids = definitionIds.ToHashSet(StringComparer.Ordinal);
        return Task.FromResult<IReadOnlyList<ActivityDefinitionVersion>>(_versions.Where(item => ids.Contains(item.DefinitionId)).Select(item => ActivityDefinitionVersion.From(item)).ToArray());
    }

    private IEnumerable<IActivityDefinition> Definitions() =>
        _versions.Select(item => item.Definition).Concat(_orphanDefinitions).Distinct();

    private void Add(ActivityVersionReconciliationModel model)
    {
        var definitionId = ActivityCatalogStableIds.DefinitionId(model.ActivityTypeKey)!;
        var definition = _versions.Select(item => item.Definition)
                             .FirstOrDefault(item => StringComparer.Ordinal.Equals(item.Id, definitionId))
                         ?? new CatalogDefinition(definitionId, model.ActivityTypeKey, model.Category ?? "Elsa", model.DisplayName, model.Description);
        _versions.Add(new CatalogVersion(
            ActivityCatalogStableIds.VersionId(model.ActivityTypeKey, model.Version)!,
            model.Version,
            definition,
            model.ProviderKey,
            model.ProviderSchemaVersion,
            model.ConsumerKey,
            model.ConsumerSchemaVersion,
            model.Inputs.ToArray(),
            model.Outputs.ToArray(),
            model.DesignFacets.ToArray(),
            model.ExecutionType,
            // The descriptor the reconciled row stores, so a reader can find the activity's CLR type (#6312).
            JsonSerializer.SerializeToElement(model.Descriptor, model.Descriptor.GetType(), Elsa.Serialization.Core.JsonBaseline.Options)));
    }

    private static IEnumerable<ActivityVersionReconciliationModel> ReadRegistered(Action<IServiceCollection> register)
    {
        var services = new ServiceCollection();
        register(services);
        using var provider = services.BuildServiceProvider();
        return new ClrActivityReconciliationSource(Scanner(), Options.Create(new ClrReconciliationOptions()),
            provider.GetRequiredService<IActivityRegistry>()).Read(CancellationToken.None).AsTask().GetAwaiter().GetResult();
    }

    private static ClrAssemblyScanner Scanner() =>
        new(new ActivityTypeVersionResolver(), new ActivityTypeCategoryResolver(), NullLogger<ClrAssemblyScanner>.Instance);

    private static IReadOnlyList<ActivityVersionReconciliationModel> Scan(IEnumerable<Assembly> assemblies)
    {
        var directory = Path.Combine(Path.GetTempPath(), "elsa3-mapping-catalog-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            foreach (var assembly in assemblies.Distinct())
                File.Copy(assembly.Location, Path.Combine(directory, Path.GetFileName(assembly.Location)), overwrite: true);

            return Scanner().Scan(directory);
        }
        finally
        {
            try
            {
                Directory.Delete(directory, recursive: true);
            }
            catch (IOException)
            {
                // Best-effort cleanup; a locked file must not fail the test.
            }
        }
    }

    private sealed record CatalogDefinition(
        string Id,
        string ActivityTypeKey,
        string Category,
        string? DisplayName,
        string? Description) : IActivityDefinition;

    private sealed record CatalogVersion(
        string Id,
        string Version,
        IActivityDefinition Definition,
        string ProviderKey,
        string ProviderSchemaVersion,
        string ConsumerKey,
        string ConsumerSchemaVersion,
        IEnumerable<InputDefinition> Inputs,
        IEnumerable<OutputDefinition> Outputs,
        IEnumerable<ActivityDesignFacet> DesignFacets,
        ActivityExecutionType ExecutionType,
        JsonElement DescriptorPayload) : IActivityDefinitionVersion
    {
        public string DefinitionId => Definition.Id;
        public string SourceKind => "clr";
        public string SourceId => Definition.ActivityTypeKey;
        public string? Hash => null;
    }
}
