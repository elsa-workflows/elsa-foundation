using System.Text.Json;
using Elsa.Activities;
using Elsa.Activities.Primitives.Activities;
using Elsa.Primitives.Models;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;

namespace Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Tests;

internal static class RuntimeEventExecutableTestFixture
{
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
            DateTimeOffset.UtcNow,
            eventVersion: "1.0.0");
    }

    /// <summary>
    /// An executable of <paramref name="identity"/> whose root, <paramref name="nodeId"/>, waits on <paramref name="eventName"/>.
    /// The engine maps it only when <paramref name="eventVersion"/> is the version of the event activity it has installed.
    /// </summary>
    public static WorkflowExecutable Create(WorkflowExecutableIdentity identity, string nodeId, string eventName, DateTimeOffset createdAt,
        string eventVersion)
    {
        var node = new ExecutableNode(
            executableNodeId: nodeId,
            authoredActivityId: $"authored-{nodeId}",
            activityType: Event.ActivityType,
            activityTypeVersion: eventVersion,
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
