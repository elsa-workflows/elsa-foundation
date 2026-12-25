using Elsa.Weaver.Core.Policy;
using Elsa.Weaver.Core.Proposals;
using Elsa.Weaver.Core.Sessions;
using Elsa.Weaver.Core.Tools;
using Elsa.Weaver.Core.Turns;
using Elsa.Weaver.Proposals;
using Elsa.Weaver.Sessions;
using Microsoft.Extensions.DependencyInjection;

namespace Elsa.Weaver.Policy;

/// <summary>
/// Preview policy readback and conditional autonomy update. Supported only when the resolved session
/// service, orchestrator, invoker and proposal service are default participants of one owner instance.
/// </summary>
internal sealed class DefaultWeaverSessionPolicyService(IServiceProvider services) : IWeaverSessionPolicyService
{
    private static readonly WeaverSessionPolicyResult Unsupported = new(WeaverSessionPolicyOutcome.Unsupported, null);

    public Task<WeaverSessionPolicyResult> GetAsync(string sessionId, string actorId, string tenantId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Owner() is { } owner ? owner.GetPolicyAsync(sessionId, actorId, tenantId, cancellationToken) : Task.FromResult(Unsupported);
    }

    public async Task<WeaverSessionPolicyResult> ChangeAutonomyAsync(WeaverSessionAutonomyChangeRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();
        if (Owner() is not { } owner) return Unsupported;
        // An operation whose outcome could not be recorded still holds its dispatched claim; it is settled from its record
        // first (proposal gate before session gate), so the busy check sees what the record says. Only for a defined mode
        // and the session's own actor and tenant, so the #3440 refusal order is unchanged and a foreign caller settles nothing.
        if (Enum.IsDefined(request.RequestedMode)
            && services.GetRequiredService<IWeaverProposalService>() is InMemoryWeaverProposalService proposals
            && await owner.FindOwnerAsync(request.SessionId, cancellationToken) is { } sessionOwner
            && sessionOwner.ActorId == request.ActorId && sessionOwner.TenantId == request.TenantId)
            await proposals.ReconcileSessionAsync(request.SessionId, cancellationToken);
        return await owner.ChangeAutonomyAsync(request, cancellationToken);
    }

    // Participants are resolved lazily so that an unrelated provider conflict surfaces from its own consumer.
    private InMemoryWeaverSessionService? Owner()
    {
        var sessions = services.GetRequiredService<IWeaverSessionService>();
        var owner = sessions as InMemoryWeaverSessionService;
        return WeaverSessionPolicyParticipation.SameOwner(owner, sessions,
            services.GetRequiredService<IWeaverStreamingService>(),
            services.GetRequiredService<IWeaverToolInvoker>(),
            services.GetRequiredService<IWeaverProposalService>());
    }
}
