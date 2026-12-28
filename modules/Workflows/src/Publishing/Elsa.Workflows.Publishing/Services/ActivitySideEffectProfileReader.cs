using Elsa.Activities.Design.Persistence.Core.Stores;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Primitives.Exceptions;
using Elsa.Activities;

namespace Elsa.Workflows.Publishing.Services;

/// <summary>
/// Publishing's <see cref="IActivitySideEffectProfileReader"/> (spec 261 FR-513): reads the activity version's pinned
/// descriptor as <see cref="ExecutableNodeCompiler"/> does. A registered activity gets its declared profile; any other
/// consumer, such as a reusable activity, is <see cref="SideEffectProfile.External"/>.
/// </summary>
internal sealed class ActivitySideEffectProfileReader(IActivityDefinitionVersionStore activityVersions) : IActivitySideEffectProfileReader
{
    public async ValueTask<SideEffectProfile?> ReadAsync(string activityVersionId, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(activityVersionId))
            return null;

        Activities.Design.Persistence.Core.Entities.ActivityDefinitionVersion version;
        try
        {
            version = await activityVersions.GetAsync(activityVersionId, cancellationToken);
        }
        catch (EntityNotFoundException)
        {
            return null;
        }

        var descriptor = new RuntimeActivityDescriptor(version.ConsumerKey, version.ConsumerSchemaVersion, version.DescriptorPayload);
        return RegistryActivityDescriptorReader.Read(descriptor)?.SideEffects ?? SideEffectProfile.External;
    }
}
