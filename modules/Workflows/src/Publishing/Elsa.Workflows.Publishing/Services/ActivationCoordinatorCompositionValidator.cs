using CShells.Lifecycle;
using Elsa.Workflows.Runtime.Core.Contracts;
using Microsoft.Extensions.DependencyInjection;

namespace Elsa.Workflows.Publishing.Services;

/// <summary>
/// Fails shell activation when the shell includes Publishing and no feature registers the
/// <see cref="IWorkflowActivationCoordinator"/> that publications are activated through. Publishing keeps what is
/// published and serves nothing by itself. Without this check the shell would fail later, on a service that cannot be
/// resolved, with a message that names no feature.
/// </summary>
internal sealed class ActivationCoordinatorCompositionValidator(IServiceProviderIsService services) : IShellInitializer
{
    /// <summary>With the other composition checks of the Prepare phase, ahead of the EF module migrators at 0.</summary>
    internal const int PrepareOrder = -50;

    public Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        if (!services.IsService(typeof(IWorkflowActivationCoordinator)))
            throw new InvalidOperationException(
                "Workflow publishing cannot start: this shell includes WorkflowsPublishing and no feature that activates what it publishes. " +
                "Select WorkflowsEngineHosting for an in-process shell, or WorkflowsRuntimeHosting for a web shell: they run the engine that serves publications.");
        return Task.CompletedTask;
    }
}
