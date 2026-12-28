using Elsa.Activities;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Primitives.Models;

namespace Elsa.Workflows.Runtime.Services.Executables;

/// <summary>Default provider-neutral runtime requirement checker.</summary>
internal sealed class RuntimeRequirementChecker(
    IEnumerable<IRuntimeActivityConsumerCapability> activityConsumers,
    IRuntimeDurableValueStorageDriverRegistry storageDrivers,
    IActivityRegistry? activityRegistry = null) : IRuntimeRequirementChecker
{
    public RuntimeRequirementCheckResult Check(RuntimeRequirementCheckSubject subject)
    {
        ArgumentNullException.ThrowIfNull(subject);

        return new(
            subject.ArtifactId,
            CheckConsumers(subject.RuntimeRequirements),
            CheckStorageDrivers(subject.StorageDriverRequirements),
            [.. CheckActivities(subject.Nodes)]);
    }

    private IReadOnlyList<RuntimeRequirementStatusEntry> CheckConsumers(
        IReadOnlyCollection<RuntimeRequirement> requirements)
    {
        var consumersByKey = activityConsumers
            .GroupBy(capability => capability.ConsumerKey, StringComparer.Ordinal)
            .ToDictionary(
                group => group.Key,
                group => group
                    .SelectMany(capability => capability.SupportedSchemaVersions)
                    .Distinct(StringComparer.Ordinal)
                    .Order(StringComparer.Ordinal)
                    .ToArray(),
                StringComparer.Ordinal);

        return requirements
            .Distinct()
            .OrderBy(requirement => requirement.ConsumerKey, StringComparer.Ordinal)
            .ThenBy(requirement => requirement.SchemaVersion, StringComparer.Ordinal)
            .Select(requirement =>
            {
                IReadOnlyCollection<string> supported = consumersByKey.GetValueOrDefault(requirement.ConsumerKey) ?? [];
                var status = supported.Contains(requirement.SchemaVersion, StringComparer.Ordinal)
                    ? RuntimeRequirementStatus.Available
                    : supported.Count == 0
                        ? RuntimeRequirementStatus.Missing
                        : RuntimeRequirementStatus.UnsupportedSchema;
                return new RuntimeRequirementStatusEntry(
                    requirement.ConsumerKey,
                    requirement.SchemaVersion,
                    status,
                    supported.Order(StringComparer.Ordinal).ToArray());
            })
            .ToArray();
    }

    private IReadOnlyList<StorageDriverStatusEntry> CheckStorageDrivers(
        IReadOnlyCollection<RuntimeStorageDriverRequirement> requirements) =>
        requirements
            .Distinct()
            .OrderBy(requirement => requirement.DriverKey, StringComparer.Ordinal)
            .Select(requirement => new StorageDriverStatusEntry(
                requirement.DriverKey,
                storageDrivers.Contains(requirement.DriverKey)
                    ? RuntimeRequirementStatus.Available
                    : RuntimeRequirementStatus.Missing))
            .ToArray();

    private IEnumerable<ActivityTypeStatusEntry> CheckActivities(IReadOnlyCollection<ExecutableNode> nodes) =>
        nodes
            .Where(node => node.IntrinsicKind is null && node.DescriptorType == ActivityRegistry.CatalogConsumer)
            .GroupBy(node => (node.ActivityType, node.ActivityTypeVersion))
            .OrderBy(group => group.Key.ActivityType, StringComparer.Ordinal)
            .ThenBy(group => group.Key.ActivityTypeVersion, StringComparer.Ordinal)
            .Select(group => new ActivityTypeStatusEntry(
                group.Key.ActivityType,
                group.Select(node => node.ExecutableNodeId).Order(StringComparer.Ordinal).ToArray(),
                activityRegistry?.Find(group.Key.ActivityType, group.Key.ActivityTypeVersion) is null
                    ? RuntimeRequirementStatus.MissingActivityType
                    : RuntimeRequirementStatus.Available));
}
