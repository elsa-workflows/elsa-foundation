using Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;
using Elsa.Workflows.Engine.Actors;
using ActorCore = Elsa.Actors.Core;
using Contract = Elsa.Workflows.Engine.Contracts;

namespace Elsa.Workflows.Engine.Persistence.Server;

public static partial class ServerHosting
{
    /// <summary>Binds the private source-owned handoff to the same store and tenant as protected admission.</summary>
    public static IPreparedRootStartHandoff BindPreparedRootStartQualification(Func<EngineDb> open, ServerDirectRequests requests,
        Contract.BoundScope scope)
    {
        ArgumentNullException.ThrowIfNull(open);
        ArgumentNullException.ThrowIfNull(requests);
        requests.RequireSharedStore(open);
        _ = requests.BindProtectedRootStarts(scope);
        var proofs = Proofs(open, scope);
        // What comes through this handoff was stored by the runtime before: a timer, a schedule, an event, or a request to a standalone trigger.
        return new BoundPreparedRootStartHandoff(protect => requests.BindProtectedRootStarts(scope, protect, triggered: true),
            proofs.HasStartedAsync, proofs.ConfirmAsync, proofs.ReadResponseAsync,
            (operation, sourceDigest, deliveries, allowNew, token) => requests.DeliverPreparedWaitsAsync(scope, operation, sourceDigest, deliveries, allowNew, token),
            proofs.HasLiveExecutableAsync);
    }

    /// <summary>Confirms the exact protected held start against the stored births.</summary>
    public static Task<RootStartProof> ConfirmPreparedStartAsync(Func<EngineDb> open, Contract.BoundScope scope,
        ActorCore.ActorRef actor, string issuance, CancellationToken cancellationToken = default) =>
        Proofs(open, scope).ConfirmAsync(actor, issuance, cancellationToken);

    /// <summary>Removes one bounded page of expired held-root preparations for this scope.</summary>
    public static Task<int> PrunePreparedStartsAsync(Func<EngineDb> open, Contract.BoundScope scope,
        CancellationToken cancellationToken = default) => Proofs(open, scope).PruneAsync(cancellationToken);

    internal static PreparedStartProofs Proofs(Func<EngineDb> open, Contract.BoundScope scope)
    {
        ArgumentNullException.ThrowIfNull(open);
        ArgumentNullException.ThrowIfNull(scope);
        return new(new AdmissionStore(open), scope);
    }
}
