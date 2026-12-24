using System.Text.Json;
using Elsa.Activities;
using Elsa.Activities.Primitives.Activities;
using Elsa.Primitives.Models;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;

namespace Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Tests;

internal static class RuntimeEventExecutableTestFixture
{
    private const string LocalResumeTargetId = "resume-target:event";

    /// <summary>
    /// An executable whose root waits on an event. A later <paramref name="version"/> is another artifact of the same workflow
    /// definition with the same node, as a republish produces.
    /// </summary>
    public static WorkflowExecutable Create(string prefix, int version = 1)
    {
        var nodeId = $"{prefix}-event";
        var resumeTargetId = WorkflowExecutableResumeTarget.ComposeScopedId(nodeId, LocalResumeTargetId);
        var node = new ExecutableNode(
            executableNodeId: nodeId,
            authoredActivityId: $"authored-{nodeId}",
            activityType: Event.ActivityType,
            activityTypeVersion: "1.0.0",
            descriptorType: ActivityRegistry.CatalogConsumer,
            descriptorPayload: JsonSerializer.SerializeToElement(new { }),
            inputBindings: new Dictionary<string, RuntimeInputBinding>
            {
                [nameof(Event.EventName)] = Literal(nameof(Event.EventName), "String", $"{prefix}-ready"),
                [nameof(Event.CanStartWorkflow)] = Literal(nameof(Event.CanStartWorkflow), "Boolean", false)
            },
            metadata: new Dictionary<string, string>());

        return new WorkflowExecutable(
            version == 1
                ? new WorkflowExecutableIdentity($"{nodeId}-artifact", $"{prefix}-definition", $"{prefix}-version", "1.0.0", $"{prefix}-hash")
                : new WorkflowExecutableIdentity($"{nodeId}-artifact-v{version}", $"{prefix}-definition", $"{prefix}-version-{version}", $"{version}.0.0", $"{prefix}-hash-v{version}"),
            node,
            new Dictionary<string, WorkflowExecutableResumeTarget>(StringComparer.Ordinal)
            {
                [resumeTargetId] = new(resumeTargetId, nodeId, "ResumeAsync", new Dictionary<string, string>(), LocalResumeTargetId)
            },
            DateTimeOffset.UtcNow,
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
