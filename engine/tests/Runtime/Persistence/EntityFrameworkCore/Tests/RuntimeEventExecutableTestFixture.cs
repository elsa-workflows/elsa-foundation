using System.Text.Json;
using Elsa.Activities;
using Elsa.Activities.Primitives;
using Elsa.Activities.Primitives.Activities;
using Elsa.Primitives.Models;
using Elsa.Workflows.Engine.Serving;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;
using Microsoft.Extensions.DependencyInjection;

namespace Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Tests;

internal static class RuntimeEventExecutableTestFixture
{
    /// <summary>The activities the engine maps these executables with: those of the primitives module, which has the event.</summary>
    public static IActivityRegistry InstalledActivities { get; } = InstallPrimitives();

    /// <summary>The version every executable pins its event to. It is read from the installed activity because that version comes from the assembly.</summary>
    private static readonly string InstalledEventVersion =
        InstalledActivities.All.Single(activity => activity.Descriptor.Type == Event.ActivityType).Descriptor.Version;

    /// <summary>
    /// An executable whose root waits on an event. A later <paramref name="version"/> is another artifact of the same workflow
    /// definition with the same node, as a republish produces.
    /// </summary>
    public static WorkflowExecutable Create(string prefix, int version = 1)
    {
        var nodeId = $"{prefix}-event";
        return Create(
            version == 1
                ? new WorkflowExecutableIdentity($"{nodeId}-artifact", $"{prefix}-definition", $"{prefix}-version", "1.0.0", $"{prefix}-hash")
                : new WorkflowExecutableIdentity($"{nodeId}-artifact-v{version}", $"{prefix}-definition", $"{prefix}-version-{version}", $"{version}.0.0", $"{prefix}-hash-v{version}"),
            nodeId,
            $"{prefix}-ready",
            DateTimeOffset.UtcNow);
    }

    /// <summary>
    /// An executable of <paramref name="identity"/> whose root, <paramref name="nodeId"/>, waits on <paramref name="eventName"/>
    /// and starts no run. It has no trigger, so the engine prepares an empty projection for it.
    /// </summary>
    public static WorkflowExecutable Create(WorkflowExecutableIdentity identity, string nodeId, string eventName, DateTimeOffset createdAt)
    {
        var node = new ExecutableNode(
            executableNodeId: nodeId,
            authoredActivityId: $"authored-{nodeId}",
            activityType: Event.ActivityType,
            activityTypeVersion: InstalledEventVersion,
            descriptorType: ActivityRegistry.CatalogConsumer,
            descriptorPayload: JsonSerializer.SerializeToElement(new { }),
            inputBindings: new Dictionary<string, RuntimeInputBinding>
            {
                [nameof(Event.EventName)] = Literal(nameof(Event.EventName), "String", eventName),
                [nameof(Event.CanStartWorkflow)] = Literal(nameof(Event.CanStartWorkflow), "Boolean", false)
            },
            metadata: new Dictionary<string, string>());

        return new WorkflowExecutable(
            identity,
            node,
            createdAt,
            new Dictionary<string, string>(),
            IncidentStrategyBuiltIns.FaultReference);
    }

    private static IActivityRegistry InstallPrimitives()
    {
        var services = new ServiceCollection();
        new ActivitiesPrimitivesFeature().ConfigureServices(services);
        var installed = services.BuildServiceProvider();
        return new EngineActivityRegistry(installed.GetServices<ActivityRegistration>(), [], installed);
    }

    private static RuntimeInputBinding Literal(string inputName, string typeAlias, object value)
    {
        var type = new ValueTypeDescriptor(typeAlias);
        return new RuntimeInputBinding(
            inputName,
            type,
            ValueProtectionPolicy.InstanceInline,
            RuntimeInputBindingSource.Literal,
            literal: ValueEnvelope.Inline(type, JsonSerializer.SerializeToElement(value), ValueProtectionPolicy.InstanceInline));
    }
}
