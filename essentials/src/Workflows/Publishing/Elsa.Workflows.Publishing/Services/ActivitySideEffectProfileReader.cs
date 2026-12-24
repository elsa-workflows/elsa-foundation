extern alias ActivityContracts;

using Elsa.Activities.Design.Persistence.Core.Stores;
using Elsa.Activities.Runtime.Core.Contracts;
using Elsa.Activities.Runtime.Core.Models;
using Elsa.Primitives.Exceptions;
using Elsa.Primitives.Models;
using Elsa.Serialization.Core;
using Contracts = ActivityContracts::Elsa.Activities;

namespace Elsa.Workflows.Publishing.Services;

/// <summary>
/// Publishing's <see cref="IActivitySideEffectProfileReader"/> (spec 261 FR-513): resolves the activity version's
/// descriptor as <see cref="ExecutableNodeCompiler"/> does and applies the same rule. A registered or CLR activity gets its
/// declared profile; any other consumer, such as a reusable (graph) activity, compiles without a CLR contract and is
/// treated as <see cref="SideEffectProfile.External"/>.
/// </summary>
public sealed class ActivitySideEffectProfileReader(
    IActivityDefinitionVersionStore activityVersions,
    IWellKnownTypeRegistry wellKnownTypeRegistry,
    IEnumerable<RuntimeActivityRegistration>? installedActivities = null) : IActivitySideEffectProfileReader
{
    private readonly RuntimeActivityRegistration[] _installedActivities = installedActivities?.ToArray() ?? [];

    internal Contracts.IActivityRegistry? InstalledRegistry { get; set; }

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
        if (RegistryActivityDescriptorReader.Read(descriptor) is { } registered)
            return (SideEffectProfile)registered.SideEffects;
        if (!StringComparer.Ordinal.Equals(version.ConsumerKey, WellKnownRuntimeActivityConsumers.ClrActivity))
            return SideEffectProfile.External;

        var activityType = ClrActivityTypeResolver.Resolve(wellKnownTypeRegistry, descriptor, version.Version, _installedActivities,
            installedRegistry: InstalledRegistry);
        return activityType is not null
            ? ActivitySideEffectProfiles.Of(activityType)
            : null;
    }
}
