using Elsa.Activities.Design.Core.Contracts;
using Elsa.Activities.Design.Core.Models;
using Elsa.Activities.Design.Core.Reconciliation;
using Elsa.Activities.Design.Core.Reconciliation.Models;
using Elsa.Activities.Design.Persistence.Core.Entities;
using Elsa.Activities.Design.Persistence.Core.Stores;
using Elsa.Activities.Design.Reconciliation.Clr.Services;
using Elsa.Primitives.Exceptions;
using Elsa.Serialization.Core;

namespace Elsa.Hosting;

/// <summary>The activity classes installed in this app, as the versions the workflow compiler looks up.</summary>
internal sealed class InstalledActivities(ClrActivityReconciliationSource installed) : IActivityDefinitionVersionStore, IActivityDefinitionLookup
{
    /// <summary>The id a workflow written in C# gives its sequences, because the builder does not know which Sequence is installed.</summary>
    private const string AuthoredSequenceId = "elsa.sequence@1";

    private IReadOnlyDictionary<string, ActivityDefinitionVersion>? _versions;

    public Task<ActivityDefinitionVersion> GetAsync(string versionId, CancellationToken cancellationToken = default) =>
        GetWithDefinitionAsync(versionId, cancellationToken);

    public async Task<ActivityDefinitionVersion> GetWithDefinitionAsync(string versionId, CancellationToken cancellationToken = default) =>
        (await ReadAsync(cancellationToken)).GetValueOrDefault(versionId)
        ?? throw new EntityNotFoundException($"Activity version '{versionId}' is not installed in this app. Add its class with AddActivity<T>().");

    public async Task<ActivityDefinitionVersion?> FindByDefinitionAndSortKeyAsync(string definitionId, string semVerSortKey,
        CancellationToken cancellationToken = default) =>
        (await ListByDefinitionAsync(definitionId, cancellationToken)).FirstOrDefault(version => version.SemVerSortKey == semVerSortKey);

    public Task<IReadOnlyList<ActivityDefinitionVersion>> ListByDefinitionAsync(string definitionId, CancellationToken cancellationToken = default) =>
        ListByDefinitionIdsAsync([definitionId], cancellationToken);

    public async Task<IReadOnlyList<ActivityDefinitionVersion>> ListByDefinitionIdsAsync(IEnumerable<string> definitionIds,
        CancellationToken cancellationToken = default)
    {
        var ids = definitionIds.ToHashSet(StringComparer.Ordinal);
        return (await ListAsync(cancellationToken)).Where(version => ids.Contains(version.DefinitionId)).ToArray();
    }

    public async Task<IReadOnlyList<ActivityDefinitionVersion>> ListAsync(CancellationToken cancellationToken = default) =>
        (await ReadAsync(cancellationToken)).Values.Distinct().ToArray();

    public async Task<IActivityDefinitionVersion> GetVersion(string versionId, CancellationToken cancellationToken = default) =>
        await GetWithDefinitionAsync(versionId, cancellationToken);

    public async Task<IActivityDefinitionVersion?> FindVersion(string versionId, CancellationToken cancellationToken = default) =>
        (await ReadAsync(cancellationToken)).GetValueOrDefault(versionId);

    public async Task<IEnumerable<ActivityDefinitionVersionSummary>> ListVersions(string definitionId, CancellationToken cancellationToken = default) =>
        (await ListByDefinitionAsync(definitionId, cancellationToken))
        .Select(version => new ActivityDefinitionVersionSummary(version.Id, version.Version, version.CreatedAt, version.ExecutionType));

    public async Task<IActivityDefinition> GetDefinition(string idOrActivityTypeKey, CancellationToken cancellationToken = default) =>
        (await ListAsync(cancellationToken)).Select(version => version.Definition!)
        .FirstOrDefault(definition => definition.Id == idOrActivityTypeKey || definition.ActivityTypeKey == idOrActivityTypeKey)
        ?? throw new EntityNotFoundException($"Activity '{idOrActivityTypeKey}' is not installed in this app.");

    public Task<IEnumerable<IActivityDefinition>> ListDefinitions(string? id = null, string? category = null, string? searchTerm = null,
        string? displayName = null, string? description = null, bool? tenantAgnostic = null, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("An embedded app has no designer that searches activities.");

    private async Task<IReadOnlyDictionary<string, ActivityDefinitionVersion>> ReadAsync(CancellationToken cancellationToken)
    {
        if (_versions is { } read)
            return read;
        var versions = (await installed.Read(cancellationToken)).Select(ToVersion)
            .ToDictionary(version => version.Id, StringComparer.Ordinal);
        versions[AuthoredSequenceId] = versions.Values.Single(version => version.Definition!.ActivityTypeKey == "Elsa.Sequence");
        return _versions = versions;
    }

    private static ActivityDefinitionVersion ToVersion(ActivityVersionReconciliationModel activity)
    {
        var definitionId = ActivityCatalogStableIds.DefinitionId(activity.ActivityTypeKey)!;
        return new ActivityDefinitionVersion(activity.Version, definitionId, executionType: activity.ExecutionType)
        {
            Id = ActivityCatalogStableIds.VersionId(activity.ActivityTypeKey, activity.Version)!,
            Definition = new ActivityDefinition { Id = definitionId, ActivityTypeKey = activity.ActivityTypeKey, Category = activity.Category! },
            ProviderKey = activity.ProviderKey,
            ProviderSchemaVersion = activity.ProviderSchemaVersion,
            ConsumerKey = activity.ConsumerKey,
            ConsumerSchemaVersion = activity.ConsumerSchemaVersion,
            DescriptorPayload = JsonConversionContract.SerializeToElement(activity.Descriptor),
            DesignFacets = activity.DesignFacets.ToArray(),
            Inputs = activity.Inputs.ToArray(),
            Outputs = activity.Outputs.ToArray()
        };
    }
}
