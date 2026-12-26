using Elsa.AI.Core.Capabilities;
using Elsa.AI.Core.Context;
using Elsa.AI.Core.Tools;
using Elsa.AI.Workflows.Drafts;
using Elsa.AI.Workflows.Editing;
using Elsa.AI.Workflows.Library;
using Elsa.AI.Workflows.Versions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Elsa.AI.Workflows;

public static class WorkflowAssistantServiceCollectionExtensions
{
    public static IServiceCollection AddAssistantWorkflows(this IServiceCollection services)
    {
        // The assistant harness/provider is a single-implementation contract: a concrete harness feature
        // (e.g. GitHub Copilot) registers the one IAssistantProvider. The workflow feature only contributes
        // capabilities and context. DeterministicWorkflowAssistantProvider stays a test-only seam.
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IAssistantCapabilityProvider, WorkflowAssistantCapabilityProvider>());
        // The context source reads the owning domains through their Core contracts only: the workflow definition
        // authorizer (Workflows Design) and the activity authoring catalog (Activities Design). It registers no
        // fallback for either; a missing owner is reported, never substituted.
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IAssistantContextProvider, DefaultWorkflowAssistantContextProvider>());

        // Workflow authoring tools the assistant can call once the provider surfaces tool calls. They are policy-gated
        // by the tool invoker (read-only runs inline; mutating becomes a proposal).
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IAssistantTool, WorkflowReadGraphTool>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IAssistantTool, WorkflowSetDesignerPositionTool>());
        // The reviewed Operation Batch for the open working draft (spec 1193 slice C). Applied only by the originating editor.
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IAssistantTool, WorkflowApplyOperationBatchTool>());

        // The workflow library, create dialog and template list (spec 1193 slice E). The context source reads the library's
        // authority through Workflows Design Core (IWorkflowLibraryCommands) and registers no fallback for it.
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IAssistantContextProvider, WorkflowLibraryContextProvider>());
        // Reviewed library writes through the library itself, per-target outcomes, review in every mode.
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IAssistantTool, WorkflowLibraryAssignTagsTool>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IAssistantTool, WorkflowLibrarySetFavoriteTool>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IAssistantTool, WorkflowLibraryMoveToFolderTool>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IAssistantTool, WorkflowLibrarySaveViewTool>());
        // Reviewed, revertible changes to a page's own working state: the visible list and the open create dialog.
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IAssistantTool, WorkflowLibrarySetListStateTool>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IAssistantTool, WorkflowCreateDialogPrefillTool>());

        // One exact persisted version, read-only (spec 1193 slice F): the context source reads it through Workflows Design Core
        // (IWorkflowVersionReader) under the owning definition authorizer, and registers no fallback for either.
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IAssistantContextProvider, WorkflowVersionContextProvider>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IAssistantTool, WorkflowReadVersionTool>());

        return services;
    }
}
