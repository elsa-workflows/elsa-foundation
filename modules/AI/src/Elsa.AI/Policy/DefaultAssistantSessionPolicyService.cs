using Elsa.AI.Core.Policy;
using Elsa.AI.Core.Proposals;
using Elsa.AI.Core.Sessions;
using Elsa.AI.Core.Tools;
using Elsa.AI.Core.Turns;
using Elsa.AI.Proposals;
using Elsa.AI.Sessions;
using Microsoft.Extensions.DependencyInjection;

namespace Elsa.AI.Policy;

/// <summary>
/// Preview policy readback and conditional autonomy update. Supported only when the resolved session
/// service, orchestrator, invoker and proposal service are default participants of one owner instance.
/// </summary>
internal sealed class DefaultAssistantSessionPolicyService(IServiceProvider services) : IAssistantSessionPolicyService
{
    private static readonly AssistantSessionPolicyResult Unsupported = new(AssistantSessionPolicyOutcome.Unsupported, null);

    public Task<AssistantSessionPolicyResult> GetAsync(string sessionId, string actorId, string tenantId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Owner() is { } owner ? owner.GetPolicyAsync(sessionId, actorId, tenantId, cancellationToken) : Task.FromResult(Unsupported);
    }

    public async Task<AssistantSessionPolicyResult> ChangeAutonomyAsync(AssistantSessionAutonomyChangeRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();
        if (Owner() is not { } owner) return Unsupported;
        // An operation whose outcome could not be recorded still holds its dispatched claim; it is settled from its record
        // first (proposal gate before session gate), so the busy check sees what the record says. Only for a defined mode
        // and the session's own actor and tenant, so the #3440 refusal order is unchanged and a foreign caller settles nothing.
        if (Enum.IsDefined(request.RequestedMode)
            && services.GetRequiredService<IAssistantProposalService>() is InMemoryAssistantProposalService proposals
            && await owner.FindOwnerAsync(request.SessionId, cancellationToken) is { } sessionOwner
            && sessionOwner.ActorId == request.ActorId && sessionOwner.TenantId == request.TenantId)
            await proposals.ReconcileSessionAsync(request.SessionId, cancellationToken);
        return await owner.ChangeAutonomyAsync(request, cancellationToken);
    }

    // Participants are resolved lazily so that an unrelated provider conflict surfaces from its own consumer.
    private InMemoryAssistantSessionService? Owner()
    {
        var sessions = services.GetRequiredService<IAssistantSessionService>();
        var owner = sessions as InMemoryAssistantSessionService;
        return AssistantSessionPolicyParticipation.SameOwner(owner, sessions,
            services.GetRequiredService<IAssistantStreamingService>(),
            services.GetRequiredService<IAssistantToolInvoker>(),
            services.GetRequiredService<IAssistantProposalService>());
    }
}
