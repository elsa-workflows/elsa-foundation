using Elsa.Actors.Addressing;
using Elsa.Actors.Durable;
using ActorCore = Elsa.Actors.Core;

namespace Elsa.Actors.Admissions;

/// <summary>A start that needs no protection from its host.</summary>
/// <param name="Operation">The caller's id for this start. A repeat is answered with the same workflow while the receipt lives.</param>
[System.Diagnostics.CodeAnalysis.Experimental("ELSAEXP001")]
public sealed record RootStart(string Tenant, string Operation, StartSpec Spec)
{
    public long? Due { get; init; }

    /// <summary>How long the receipt answers a repeat, when shorter than the store's window.</summary>
    public TimeSpan? KeepFor { get; init; }

    /// <summary>
    /// Set when a caller waits for the workflow's answer. A repeat returns the workflow but does not add its caller to that answer.
    /// </summary>
    public HeldReply? Reply { get; init; }

    public static RootStart FromRequest(HeldRootRequest request, StartSpec spec)
    {
        if (!request.IsOpen || !ReplyTo.IsNode(request.Node))
            throw new ArgumentException("A held root start needs an open request of its tenant and an issued reply node.", nameof(request));
        return new(request.Tenant, request.Caller.Id, spec) { KeepFor = request.KeepFor, Reply = new(request.Address, request.Caller.Deadline) };
    }
}

/// <summary>The rules that admit a start.</summary>
[System.Diagnostics.CodeAnalysis.Experimental("ELSAEXP001")]
public sealed class RootStartAdmission(IDeliveryStore<IRootStartTransaction> store, TimeSpan deduplicationWindow, RootAdmissionPressure? pressure)
{
    /// <summary>A repeat sends its whole input before the write finds the earlier start. With a longer input it is cheaper to look first.</summary>
    private const int LongInput = 8 * 1024;

    /// <summary>
    /// Admits the start. Null when its caller stopped waiting first; nothing is started then. <paramref name="reserved"/> is an attempt
    /// that the caller of this method already began.
    /// </summary>
    public async Task<ActorCore.Admission?> AdmitAsync(RootStart start, CancellationToken token, RootAdmissionPressure.Attempt? reserved = null)
    {
        FoundationRootCreator.RequireCreator(start.Operation, start.Spec);
        var window = RootAdmissionWire.ReceiptWindow(deduplicationWindow, start.KeepFor);
        using var begun = reserved is null ? pressure?.BeginStart(start.Tenant) : null;
        var attempt = reserved ?? begun;
        // A busy attempt can only find an earlier start, so it does not wait for the right to write.
        var admission = await store.RunAsync((transaction, ct) => AdmitAsync(transaction, start, window, attempt, ct), token,
            readOnly: attempt?.IsBusy == true);
        if (admission?.Outcome == ActorCore.AdmissionOutcome.Accepted) attempt?.Committed();
        return admission;
    }

    private static async Task<ActorCore.Admission?> AdmitAsync(IRootStartTransaction transaction, RootStart start, TimeSpan window,
        RootAdmissionPressure.Attempt? attempt, CancellationToken token)
    {
        attempt?.RolledBack(); // The store may run this again.
        if (start.Reply is { } reply && await transaction.ReadClockAsync(token) >= reply.Deadline) return null;
        var digest = FoundationRootCreator.OperationDigest(start.Operation);
        if (start.Spec.Input is { Length: > LongInput } && await FindStartedAsync(token) is { } earlier) return Duplicate(earlier);

        var issuer = await transaction.ReadIssuerAsync(token);
        var (started, root) = await PlaceAsync(start, issuer, attempt, FindStartedAsync, token);
        if (root is null) return Duplicate(started!);
        return await transaction.TryCreateRootAsync(start.Tenant, digest, root, window, token) is { } winner
            ? Duplicate(winner)
            : new(ActorCore.AdmissionOutcome.Accepted, new ActorCore.ActorRef(root.Reference));

        Task<string?> FindStartedAsync(CancellationToken ct) => transaction.FindStartedAsync(start.Tenant, digest, ct);

        static ActorCore.Admission Duplicate(string reference) => new(ActorCore.AdmissionOutcome.Duplicate, new ActorCore.ActorRef(reference));
    }

    /// <summary>
    /// Gives the start a new reference in a partition with room, and takes its place in the tenant's rate limit. When its partition has no
    /// room, an earlier start of the same operation still answers. A start that was refused on arrival does not come this far.
    /// </summary>
    public static async Task<(string? Started, RootCreation? Root)> PlaceAsync(RootStart start, ActorIssuer issuer,
        RootAdmissionPressure.Attempt? attempt, Func<CancellationToken, Task<string?>> findStarted, CancellationToken token)
    {
        var name = start.Tenant + "_" + Guid.NewGuid().ToString("N");
        var preferred = InstanceRef.Spread(name, issuer.PartitionCount);
        var actor = InstanceRef.In(attempt?.Place(preferred, issuer.PartitionCount) ?? preferred, name);
        try { attempt?.Require(actor.Partition); }
        catch (RootAdmissionRefused)
        {
            if (await findStarted(token) is not { } winner) throw;
            return (winner, null);
        }
        var root = RootCreation.ForStart(start.Tenant, actor, start.Operation, start.Spec, issuer, start.Reply?.Address, start.Due);
        _ = root.Encode(); // Refuses a start that is too large before anything is written.
        return (null, root);
    }
}
