using Elsa.AI.Core;
using Elsa.AI.Core.Capabilities;
using Elsa.AI.Workflows.Runtime.Executables;
using Elsa.AI.Workflows.Runtime.Runs;

namespace Elsa.AI.Workflows.Runtime;

/// <summary>The Runtime-side workflow capabilities: explaining one exact, immutable Executable, and one exact Run read-only.</summary>
internal sealed class WorkflowRuntimeAssistantCapabilityProvider : IAssistantCapabilityProvider
{
    public ValueTask<IReadOnlyCollection<AssistantCapability>> GetCapabilitiesAsync(CancellationToken cancellationToken = default)
        => ValueTask.FromResult<IReadOnlyCollection<AssistantCapability>>([
            new("workflow.executable-explain", WorkflowExecutableContext.ModuleId, "Explain workflow Executable",
                "Explains one exact, immutable workflow Executable at its Artifact Hash: its compiled graph and the Source References that point at it. Executables are never changed.",
                AssistantCapabilityKind.Answer, AssistantRisk.ReadOnly, ["/workflows"], ["workflows/runtime:read"], [WorkflowExecutableContext.ExecutableKind]) { Modes = ["explain"] },
            new("workflow.run-explain", WorkflowRunContext.ModuleId, "Explain workflow Run",
                "Explains one exact workflow Run read-only: why it faulted, where it waits and what a selected activity execution recorded, from its recorded incidents, activity executions and value evidence. Withheld values stay withheld, unavailable data is reported by reason, and a Run is never retried, cancelled, deleted or dispatched.",
                AssistantCapabilityKind.Answer, AssistantRisk.ReadOnly, ["/workflows"], ["workflows/runtime:read"], [WorkflowRunContext.RunKind]) { Modes = ["explain"] }
        ]);
}
