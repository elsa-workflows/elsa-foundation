using Elsa.Activities.Design.Core.Reconciliation.Models;
using Elsa.Activities.Design.Persistence.Core.Entities;

namespace Elsa.Activities.Design.Persistence.Core.Services;

/// <summary>Describes a published activity version as an entry of a JSON activity catalog, which another host loads.</summary>
public static class ActivityCatalogEntry
{
    /// <summary>
    /// The entry carries the content its author published, not what this host compiled from it, so the other host compiles
    /// it itself. It has no id: a host derives the id from the type key and the version.
    /// </summary>
    public static ActivityVersionReconciliationModel From(
        ActivityDefinition definition,
        ActivityDefinitionVersion version,
        ActivityDefinitionVersionPublication publication) => new(
        Id: null,
        Version: publication.Version,
        ActivityTypeKey: publication.ActivityTypeKey,
        DisplayName: definition.DisplayName,
        Category: definition.Category,
        Description: definition.Description,
        ProviderKey: publication.Provider.ProviderKey,
        ProviderSchemaVersion: publication.Provider.SchemaVersion,
        ConsumerKey: version.ConsumerKey,
        ConsumerSchemaVersion: version.ConsumerSchemaVersion,
        Descriptor: publication.Provider.Payload,
        Inputs: version.Inputs.ToArray(),
        Outputs: version.Outputs.ToArray(),
        DesignFacets: version.DesignFacets.ToArray(),
        ExecutionType: version.ExecutionType);
}
