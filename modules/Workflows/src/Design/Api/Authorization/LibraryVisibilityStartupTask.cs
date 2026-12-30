using Elsa.Foundation.Identity.Core.Authorization;
using Elsa.Tasks.Core;
using Elsa.Workflows.Design.Persistence.Core.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Elsa.Workflows.Design.Api.Authorization;

/// <summary>Rejects competing policies and identifies any handlers that would prevent browsing.</summary>
internal sealed class LibraryVisibilityStartupTask(
    IServiceCollection services,
    IServiceProvider provider,
    ILogger<LibraryVisibilityStartupTask> logger) : IStartupTask
{
    public Task ExecuteAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var policyCount = services.Count(descriptor =>
            !descriptor.IsKeyedService && descriptor.ServiceType == typeof(IWorkflowLibraryVisibilityPolicy));
        if (policyCount > 1)
            throw new InvalidOperationException("IWorkflowLibraryVisibilityPolicy has multiple registrations. Select one workflow library visibility policy.");
        if (policyCount == 1)
            return Task.CompletedTask;

        foreach (var handler in provider.GetServices<IPermissionResourceHandler>().Where(WorkflowDesignPermissions.MayRestrictDefinitions))
            logger.LogWarning(
                "Workflow library browsing is unavailable. {Handler} may restrict individual definitions. Register {Policy} to filter the query before paging.",
                handler.GetType().FullName, nameof(IWorkflowLibraryVisibilityPolicy));
        return Task.CompletedTask;
    }
}
