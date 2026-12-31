using Elsa.AI.Core.Capabilities;
using Elsa.AI.Core.Context;
using Elsa.AI.Core.Tools;
using Elsa.AI.Workflows.Runtime.Executables;
using Elsa.AI.Workflows.Runtime.Runs;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Elsa.AI.Workflows.Runtime;

public static class WorkflowRuntimeAssistantServiceCollectionExtensions
{
    /// <summary>
    /// Registers the Runtime-side assistant workflow contributions (spec 1193 slices F and G): the Executable and Run context
    /// sources, their capabilities and the read-only Executable and Run tools. They read Workflows Runtime Core
    /// (<c>IWorkflowExecutableInspection</c>, <c>IWorkflowRunInspection</c>) only and register no fallback for either; a missing
    /// owner is reported as unavailable. No mutating run tool is registered: retry, cancel, delete and dispatch stay with the run page.
    /// </summary>
    public static IServiceCollection AddAssistantWorkflowsRuntime(this IServiceCollection services)
    {
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IAssistantCapabilityProvider, WorkflowRuntimeAssistantCapabilityProvider>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IAssistantContextProvider, WorkflowExecutableContextProvider>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IAssistantTool, WorkflowReadExecutableTool>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IAssistantContextProvider, WorkflowRunContextProvider>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IAssistantTool, WorkflowReadRunTool>());
        return services;
    }
}
