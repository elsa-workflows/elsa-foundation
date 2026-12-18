using CShells.Lifecycle;
using Elsa.Api.AspNetCore;
using Elsa.Workflows.Runtime.Core.StandaloneTriggers;
using Microsoft.Extensions.DependencyInjection;

namespace Elsa.Activities.Http.Kernel;

internal sealed class PrepareHttpWorkflowRoutes(IServiceProvider services) : IShellInitializer
{
    public Task InitializeAsync(CancellationToken cancellationToken)
    {
        if (services.GetService<RuntimeTriggerCapabilities>() is { ServedRequestStarts: true })
            _ = HttpWorkflowRequestHandler.BasePath(services.GetRequiredService<WorkflowHttpEndpointSettings>());
        return Task.CompletedTask;
    }
}
