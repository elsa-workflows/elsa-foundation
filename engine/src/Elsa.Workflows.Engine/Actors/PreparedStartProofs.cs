using ActorCore = Elsa.Actors.Core;
using Contract = Elsa.Workflows.Engine.Contracts;

namespace Elsa.Workflows.Engine.Actors;

/// <summary>
/// What a store can prove about a prepared start from the issuance its host kept. An issuance that this store did not sign for this
/// scope and root proves nothing. When the store cannot answer in time, the result says that it does not know.
/// </summary>
internal sealed class PreparedStartProofs(IProtectedStartStore store, Contract.BoundScope scope)
{
    /// <summary>Whether the root retired, or can never start. A preparation past its deadline is removed first.</summary>
    internal Task<RootStartProof> ConfirmAsync(ActorCore.ActorRef actor, string issuance, CancellationToken token) =>
        OrUnknownAsync(() => store.ProveAsync(async (transaction, ct) =>
        {
            if (await VerifyAsync(transaction, actor, issuance, ct) is not { } prepared) return RootStartProof.Unresolved;
            if (await transaction.ReadClockAsync(ct) >= prepared.Deadline) await transaction.TryRemovePreparationAsync(prepared, ct);
            return await transaction.ReadProofAsync(prepared, ct);
        }, writing: true, token), RootStartProof.Unresolved, token);

    /// <summary>Whether the root was born. Unlike <see cref="ConfirmAsync"/> it says nothing about releasing an executable.</summary>
    internal Task<bool> HasStartedAsync(ActorCore.ActorRef actor, string issuance, CancellationToken token) =>
        OrUnknownAsync(() => store.ProveAsync(async (transaction, ct) =>
            await VerifyAsync(transaction, actor, issuance, ct) is { } prepared && await transaction.IsBornAsync(prepared, ct),
            writing: false, token), false, token);

    /// <summary>
    /// Whether a root that has not retired, or a preparation, still selects the executable. Null when the store cannot tell.
    /// </summary>
    internal Task<bool?> HasLiveExecutableAsync(string executable, CancellationToken token) =>
        OrUnknownAsync<bool?>(() => store.ProveAsync<bool?>(async (transaction, ct) =>
            await transaction.HasLiveExecutableAsync(scope.Tenant, executable, ct), writing: false, token), null, token);

    /// <summary>The first response the root committed under the key. Null while there is none, or when the store cannot tell.</summary>
    internal Task<PreparedRootResponse?> ReadResponseAsync(ActorCore.ActorRef actor, string issuance, string key, CancellationToken token) =>
        OrUnknownAsync(() => store.ProveAsync(async (transaction, ct) => await VerifyAsync(transaction, actor, issuance, ct) is { } prepared
            ? await transaction.ReadResponseAsync(prepared, key, ct) : null, writing: false, token), null, token);

    /// <summary>
    /// Removes some of the preparations whose deadline has passed and returns how many. It proves nothing, so it needs no snapshot:
    /// a start that removes the same preparation meanwhile must not make it fail.
    /// </summary>
    internal Task<int> PruneAsync(CancellationToken token) => store.WriteAsync(async (transaction, ct) =>
        await transaction.RemoveExpiredPreparationsAsync(scope.Tenant, await transaction.ReadClockAsync(ct), ct), token, token);

    private async Task<PreparedRootStart?> VerifyAsync(IProtectedStartTransaction transaction, ActorCore.ActorRef actor, string issuance,
        CancellationToken token) => PreparedStartRules.Verify((await transaction.ReadIssuerAsync(token)).Key, scope, actor, issuance);

    private static async Task<T> OrUnknownAsync<T>(Func<Task<T>> prove, T unknown, CancellationToken token)
    {
        try { return await prove(); }
        catch (TimeoutException) when (!token.IsCancellationRequested) { return unknown; }
    }
}
