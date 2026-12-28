using Elsa.Activities.Design.Api.Contracts;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Elsa.Activities.Design.Api.Commands;
using Elsa.Activities.Design.Api.Models;
using Elsa.Activities.Design.Api.Requests;
using Elsa.Activities.Design.Core.Contracts;

namespace Elsa.Activities.Design.Api.Services;

/// <summary>The authoring capabilities projection the Design endpoints dispatch to.</summary>
internal sealed class ActivityAuthoringCapabilitiesReader(
    IActivityProviderRegistry providers,
    IActivityContractCapabilityCatalog contractTypes,
    IActivityTypeKeyPolicy typeKeys,
    IActivityAuthoringContextAsync context) : IActivityAuthoringCapabilitiesReader
{
    public async Task<ActivityAuthoringCapabilitiesView> GetAsync(GetActivityAuthoringCapabilities request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var providerViews = new List<ActivityProviderAuthoringCapabilityView>();
        foreach (var provider in providers.Providers.OrderBy(x => x.ProviderKey, StringComparer.Ordinal))
        {
            if (!await context.CanAuthorProviderAsync(provider.ProviderKey, cancellationToken))
                continue;

            providerViews.Add(new(
                provider.ProviderKey,
                provider.AuthoringCapabilities.DisplayName,
                provider.AuthoringCapabilities.ManifestSchemas
                    .OrderBy(x => x.SchemaVersion, StringComparer.Ordinal)
                    .Select(x => new ActivityProviderManifestSchemaCapabilityView(
                        x.SchemaVersion,
                        x.IsAuthorable,
                        x.MigratableFromSchemaVersions.Order(StringComparer.Ordinal).ToArray())
                    {
                        MigratableFrom = x.MigratableFrom is { Count: > 0 }
                            ? x.MigratableFrom
                                .OrderBy(source => source.ProviderKey, StringComparer.Ordinal)
                                .ThenBy(source => source.SchemaVersion, StringComparer.Ordinal)
                                .Select(source => new ActivityProviderManifestSourceView(source.ProviderKey, source.SchemaVersion))
                                .ToArray()
                            : null
                    })
                    .ToArray(),
                provider.AuthoringCapabilities.ContractConstraints.RequiredOutcomes
                    .OrderBy(x => x.ReferenceKey, StringComparer.Ordinal)
                    .Select(x => new ActivityOutcomeContractView(x.ReferenceKey, x.Name, x.IsEmitted, x.Description))
                    .ToArray()));
        }
        var typeViews = contractTypes.Types
            .OrderBy(x => x.Alias, StringComparer.Ordinal)
            .Select(x => new ActivityContractTypeCapabilityView(
                x.Alias,
                x.DisplayName,
                x.Category,
                x.DefaultEditor,
                x.SupportedCollectionKinds.Select(kind => kind.ToString()).Order(StringComparer.Ordinal).ToArray(),
                x.SupportsDurability,
                x.CompatibleStorageDriverKeys.Order(StringComparer.Ordinal).ToArray()))
            .ToArray();
        var drivers = typeViews.SelectMany(x => x.CompatibleStorageDriverKeys).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        var snapshot = new ActivityAuthoringCapabilitiesSnapshot(
            ["1"],
            typeKeys.Rules,
            providerViews,
            typeViews,
            drivers);
        var fingerprint = $"sha256:{Elsa.Serialization.Core.JsonHashInput.Hash(Elsa.Serialization.Core.JsonHashInput.ProjectOpaqueClr(snapshot, _ => null))}";
        return new ActivityAuthoringCapabilitiesView(
            snapshot.ContractSchemaVersions,
            snapshot.ActivityTypeKeyRules,
            snapshot.Providers,
            snapshot.Types,
            snapshot.StorageDriverKeys,
            fingerprint);
    }
}

/// <summary>The authoring capabilities seam.</summary>
internal interface IActivityAuthoringCapabilitiesReader
{
    Task<ActivityAuthoringCapabilitiesView> GetAsync(GetActivityAuthoringCapabilities request, CancellationToken cancellationToken);
}
