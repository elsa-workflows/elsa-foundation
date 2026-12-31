using Elsa.AI.Core.Contributions;
using Elsa.AI.Core.Sessions;
using Microsoft.Extensions.Hosting;

namespace Elsa.AI.Core;

/// <summary>
/// Refuses an invalid composition before any work starts. A graceful stop gives back the lease of every session the
/// default owner holds while its record store can still be reached, so the next process takes those sessions over at once
/// instead of answering <c>assistant.session.owned_elsewhere</c> until the leases lapse. A replaced session service owns
/// its own shutdown.
/// </summary>
/// <remarks>The generic host runs this directly. A shell runs it through its own lifecycle.</remarks>
internal sealed class AssistantLifecycle(
    AssistantRegistrationValidator registrations,
    AssistantDurableRecoveryValidator recovery,
    IServiceProvider services) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        registrations.Validate();
        recovery.Validate();
        return Task.CompletedTask;
    }

    // Not a constructor dependency: a session service that cannot be constructed must not stop the startup checks from reporting.
    public Task StopAsync(CancellationToken cancellationToken) =>
        services.GetService(typeof(IAssistantSessionService)) is InMemoryAssistantSessionService owner ? owner.ShutDownAsync() : Task.CompletedTask;
}
