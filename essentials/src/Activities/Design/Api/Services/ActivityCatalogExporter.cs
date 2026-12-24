using System.Text.Json;
using Elsa.Activities.Design.Api.Commands;
using Elsa.Activities.Design.Api.Models;
using Elsa.Activities.Design.Api.Requests;
using Elsa.Activities.Design.Core.Models;
using Elsa.Activities.Design.Core.Reconciliation.Models;
using Elsa.Activities.Design.Persistence.Core.Entities;
using Elsa.Activities.Design.Persistence.Core.Services;
using Elsa.Activities.Design.Persistence.Core.Stores;
using Elsa.Primitives.Diagnostics;
using Elsa.Serialization.Core;

namespace Elsa.Activities.Design.Api.Services;

/// <summary>Writes a published activity version as a JSON activity catalog that another host loads.</summary>
public interface IActivityCatalogExporter
{
    /// <summary>
    /// The version and every reusable activity version it uses, each after the ones it uses. Activities that come from a
    /// package are left out: the other host installs the package.
    /// </summary>
    Task<JsonElement> ExportAsync(ExportReusableActivityVersion request, CancellationToken cancellationToken);
}

public sealed class ActivityCatalogExporter(
    IActivityDefinitionStore definitionStore,
    IActivityDefinitionVersionStore versionStore,
    IActivityDefinitionVersionPublicationStore publicationStore,
    IActivityDirectDependencyStore dependencyStore,
    IActivityAuthoringContextAsync context,
    IPayloadSerializer serializer) : IActivityCatalogExporter
{
    public async Task<JsonElement> ExportAsync(ExportReusableActivityVersion request, CancellationToken cancellationToken)
    {
        var root = await publicationStore.FindAsync(request.VersionId, cancellationToken);
        if (root is null || !IsVisible(root))
            throw new ActivityAuthoringException(404, "activity.version.not-found", "Activity version not found", "The requested activity version was not found.");
        if (!IsReusable(root))
            throw new ActivityAuthoringException(409, "activity.version.export-packaged", "Activity version comes from a package",
                $"{Name(root)} comes from a package. Install the package on the other host instead.");

        var entries = new List<ActivityVersionReconciliationModel>();
        await AddAsync(root, entries, new HashSet<string>(StringComparer.Ordinal), cancellationToken);
        return serializer.SerializeToElement(entries.ToArray());
    }

    private async Task AddAsync(
        ActivityDefinitionVersionPublication publication,
        List<ActivityVersionReconciliationModel> entries,
        HashSet<string> visited,
        CancellationToken cancellationToken)
    {
        if (!visited.Add(publication.DefinitionVersionId))
            return;
        if (publication.Lifecycle == ActivityDefinitionVersionLifecycle.Revoked)
            throw new ActivityAuthoringException(409, "activity.version.export-revoked", "Activity version is revoked",
                $"{Name(publication)} is revoked, so it cannot be taken to another host.");
        if (!await context.CanReadProviderPayloadAsync(publication.Provider.ProviderKey, cancellationToken))
            throw new ActivityAuthoringException(403, ActivityErrorCodes.AuthorizationDenied, "Activity content is not readable",
                $"You do not have permission to read the content of {Name(publication)}.");

        foreach (var dependency in await ReusableDependenciesAsync(publication, cancellationToken))
            await AddAsync(dependency, entries, visited, cancellationToken);

        entries.Add(ActivityCatalogEntry.From(
            await definitionStore.GetAsync(publication.DefinitionId, cancellationToken),
            await versionStore.GetAsync(publication.DefinitionVersionId, cancellationToken),
            publication));
    }

    private async Task<IReadOnlyList<ActivityDefinitionVersionPublication>> ReusableDependenciesAsync(
        ActivityDefinitionVersionPublication owner,
        CancellationToken cancellationToken)
    {
        var edges = await dependencyStore.ListOutboundAsync(owner.DefinitionVersionId, cancellationToken);
        var dependencies = new List<ActivityDefinitionVersionPublication>();
        foreach (var versionId in edges.Select(edge => edge.DependencyVersionId).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))
        {
            var dependency = await publicationStore.FindAsync(versionId, cancellationToken);
            if (dependency is null || !IsVisible(dependency))
                throw new ActivityAuthoringException(500, ActivityErrorCodes.OperationFailed, "Activity export failed",
                    $"{Name(owner)} uses activity version '{versionId}', which is not available.");
            if (IsReusable(dependency))
                dependencies.Add(dependency);
        }
        return dependencies;
    }

    private bool IsVisible(ActivityDefinitionVersionPublication publication) =>
        publication.TenantId is null || StringComparer.Ordinal.Equals(publication.TenantId, context.TenantId);

    private static bool IsReusable(ActivityDefinitionVersionPublication publication) =>
        publication.ResolveWorkflowResolutionKind() == ActivityDefinitionVersionResolutionKind.ReusableTemplateBoundary;

    private static string Name(ActivityDefinitionVersionPublication publication) => $"'{publication.ActivityTypeKey}' {publication.Version}";
}
