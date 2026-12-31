using Elsa.AI.Core;
using Elsa.AI.Core.Capabilities;
using Elsa.AI.Workflows.Drafts;
using Elsa.AI.Workflows.Library;
using Elsa.AI.Workflows.Versions;

namespace Elsa.AI.Workflows;

internal sealed class WorkflowAssistantCapabilityProvider : IAssistantCapabilityProvider
{
    public ValueTask<IReadOnlyCollection<AssistantCapability>> GetCapabilitiesAsync(CancellationToken cancellationToken = default)
        => ValueTask.FromResult<IReadOnlyCollection<AssistantCapability>>([
            new("workflow.explain", WorkflowAssistantSnapshot.ModuleId, "Explain open workflow", "Explains the open workflow's admitted working state at its revision: its graph, the designer's validation diagnostics and the selected activity's declared properties.",
                AssistantCapabilityKind.Answer, AssistantRisk.ReadOnly, ["/workflows"], ["workflows/design:read"], ["workflow.definition", "workflow.request"]) { Modes = ["explain"] },
            new("workflow.propose-change", WorkflowAssistantSnapshot.ModuleId, "Propose workflow change", "Reviews a change to the open workflow's unsaved working draft: the position of an existing activity, or one Operation Batch applied as one Undo step. Saving and publishing remain explicit.",
                AssistantCapabilityKind.Proposal, AssistantRisk.ReviewRequired, ["/workflows"], ["workflows/design:manage"], ["workflow.definition"]) { Modes = ["build"] },
            new("workflow.library-explain", WorkflowAssistantSnapshot.ModuleId, "Explain workflow library", "Explains the visible workflow library list, the open new-workflow dialog and the visible template list at their revisions.",
                AssistantCapabilityKind.Answer, AssistantRisk.ReadOnly, ["/workflows"], ["workflows/design:read"], [WorkflowLibraryContext.LibraryKind, WorkflowLibraryContext.TemplateListKind]) { Modes = ["explain"] },
            new("workflow.library-organize", WorkflowAssistantSnapshot.ModuleId, "Organize workflow library", "Reviews a change to the visible list, a tag, favorite, folder or view change through the library, or values for the open new-workflow dialog. Deleting and creating workflows remain the user's actions.",
                AssistantCapabilityKind.Proposal, AssistantRisk.ReviewRequired, ["/workflows"], ["workflows/design:read"], [WorkflowLibraryContext.LibraryKind, WorkflowLibraryContext.CreateDialogKind]) { Modes = ["build"] },
            new("workflow.version-explain", WorkflowAssistantSnapshot.ModuleId, "Explain workflow version", "Explains one exact, immutable workflow version and compares it with another version of the same workflow. Versions are never changed.",
                AssistantCapabilityKind.Answer, AssistantRisk.ReadOnly, ["/workflows"], ["workflows/design:read"], [WorkflowVersionContext.VersionKind]) { Modes = ["explain"] }
        ]);
}
