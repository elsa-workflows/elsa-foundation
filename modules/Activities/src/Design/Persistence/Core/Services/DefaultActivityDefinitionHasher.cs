using Elsa.Activities.Design.Core.Contracts;
using Elsa.Activities.Design.Core.Models;

namespace Elsa.Activities.Design.Persistence.Core.Services;

/// <summary>
/// Default implementation of <see cref="IActivityDefinitionHasher"/>. Computes a SHA-256
/// hash of the (definition, version) projection through the shared JsonHashInput exact canonical form.
/// </summary>
/// <remarks>
/// Hash projections use JsonHashInput; canonical hash bytes are never persisted as domain data.
/// The hash covers the contract of a version. Left out are <c>LastModifiedAt</c>/<c>CreatedAt</c>/<c>RowNumber</c>, provenance,
/// identity fields such as <c>Id</c> and <c>Version</c>, and what <see cref="ActivityVersionPresentation"/> names as
/// presentation. The definition's name, category and description are left out too: they can change after a version is
/// published, and the version stays the same.
/// </remarks>
public sealed class DefaultActivityDefinitionHasher : IActivityDefinitionHasher
{
    public string Hash(IActivityDefinition definition, IActivityDefinitionVersion version)
    {
        var payload = new
        {
            definition.ActivityTypeKey,
            Version = ProjectVersion(version),
        };

        return Elsa.Serialization.Core.JsonHashInput.Hash(payload).ToUpperInvariant();
    }

    // Version is deliberately excluded here: it identifies the version row, not its projected content.
    private static object ProjectVersion(IActivityDefinitionVersion v) => new
    {
        v.ProviderKey,
        v.ProviderSchemaVersion,
        v.ConsumerKey,
        v.ConsumerSchemaVersion,
        v.DescriptorPayload,
        v.ExecutionType,
        Inputs = v.Inputs.Select(ActivityVersionPresentation.Remove),
        Outputs = v.Outputs.Select(ActivityVersionPresentation.Remove),
        DesignFacets = ActivityVersionPresentation.Remove(v.DesignFacets),
    };
}
