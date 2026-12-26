using Elsa.Weaver.Core;
using Elsa.Weaver.Core.Capabilities;
using Elsa.Weaver.Workflows.Drafts;
using Elsa.Weaver.Workflows.Library;
using Elsa.Weaver.Workflows.Versions;

namespace Elsa.Weaver.Workflows;

internal sealed class WorkflowWeaverCapabilityProvider : IWeaverCapabilityProvider
{
    public ValueTask<IReadOnlyCollection<WeaverCapability>> GetCapabilitiesAsync(CancellationToken cancellationToken = default)
        => ValueTask.FromResult<IReadOnlyCollection<WeaverCapability>>([
            new("workflow.explain", WorkflowWeaverSnapshot.ModuleId, "Explain open workflow", "Explains the open workflow's admitted working state at its revision: its graph, the designer's validation diagnostics and the selected activity's declared properties.",
                WeaverCapabilityKind.Answer, WeaverRisk.ReadOnly, ["/workflows"], ["workflows/design:read"], ["workflow.definition", "workflow.request"]) { Modes = ["explain"] },
            new("workflow.propose-change", WorkflowWeaverSnapshot.ModuleId, "Propose workflow change", "Reviews a change to the open workflow's unsaved working draft: the position of an existing activity, or one Operation Batch applied as one Undo step. Saving and publishing remain explicit.",
                WeaverCapabilityKind.Proposal, WeaverRisk.ReviewRequired, ["/workflows"], ["workflows/design:manage"], ["workflow.definition"]) { Modes = ["build"] },
            new("workflow.library-explain", WorkflowWeaverSnapshot.ModuleId, "Explain workflow library", "Explains the visible workflow library list, the open new-workflow dialog and the visible template list at their revisions.",
                WeaverCapabilityKind.Answer, WeaverRisk.ReadOnly, ["/workflows"], ["workflows/design:read"], [WorkflowLibraryContext.LibraryKind, WorkflowLibraryContext.TemplateListKind]) { Modes = ["explain"] },
            new("workflow.library-organize", WorkflowWeaverSnapshot.ModuleId, "Organize workflow library", "Reviews a change to the visible list, a tag, favorite, folder or view change through the library, or values for the open new-workflow dialog. Deleting and creating workflows remain the user's actions.",
                WeaverCapabilityKind.Proposal, WeaverRisk.ReviewRequired, ["/workflows"], ["workflows/design:read"], [WorkflowLibraryContext.LibraryKind, WorkflowLibraryContext.CreateDialogKind]) { Modes = ["build"] },
            new("workflow.version-explain", WorkflowWeaverSnapshot.ModuleId, "Explain workflow version", "Explains one exact, immutable workflow version and compares it with another version of the same workflow. Versions are never changed.",
                WeaverCapabilityKind.Answer, WeaverRisk.ReadOnly, ["/workflows"], ["workflows/design:read"], [WorkflowVersionContext.VersionKind]) { Modes = ["explain"] }
        ]);
}
