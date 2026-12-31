using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using Elsa.AI.Core.Audit;
using Elsa.AI.Core.Contributions;
using Elsa.AI.Core.Proposals;
using Elsa.AI.Core.Storage;
using Elsa.AI.Core.Turns;
using static Elsa.AI.Core.AssistantIds;

namespace Elsa.AI.Core.Sessions;

/// <summary>
/// The sessions this process owns. It loads each session once from the record store, orders every change of it behind one
/// write gate, keeps its lease alive while work runs and gives the leases back on a graceful shutdown.
/// </summary>
internal sealed class LoadedAssistantSessions(IAssistantSessionRecordStore store, TimeProvider clock, IAssistantAuditSink auditSink,
    InMemoryAssistantProposalStore? proposalStore, IAssistantTurnRegistry? turns) : IDisposable
{
    /// <summary>How often leases of sessions with a running turn or a running executor are renewed in the background.</summary>
    private static readonly TimeSpan RenewalInterval = TimeSpan.FromSeconds(10);
    /// <summary>How long disposal waits for the record store to release this process's leases.</summary>
    private static readonly TimeSpan ReleaseTimeout = TimeSpan.FromSeconds(5);
    private readonly string _ownerToken = NewId();
    private readonly ConcurrentDictionary<string, LoadedAssistantSession> _rows = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _gates = new(StringComparer.Ordinal);
    private ITimer? _renewal;
    private int _disposed;

    /// <summary>The record store every change is written through.</summary>
    public IAssistantSessionRecordStore Store => store;

    /// <summary>The row of a session that is loaded already. Nothing is hydrated.</summary>
    public bool TryGet(string sessionId, [NotNullWhen(true)] out LoadedAssistantSession? row) => _rows.TryGetValue(sessionId, out row);

    /// <summary>Records a new session and loads it; this process owns it from the start.</summary>
    public async Task CreateAsync(AssistantSession session, CancellationToken cancellationToken)
    {
        var created = await store.CreateAsync(new AssistantSessionRecord(session), _ownerToken, cancellationToken);
        if (!created.Succeeded || created.Fence is null)
            throw new AssistantContributionException("The new session identity is already recorded.");
        _rows[session.Id] = new LoadedAssistantSession(session, created.Fence);
        await ReleaseIfShutDownAsync(session.Id, created.Fence);
    }

    /// <summary>The loaded row, hydrating it once under the session write gate; null when the session is not recorded.</summary>
    public async ValueTask<LoadedAssistantSession?> FindAsync(string sessionId, CancellationToken cancellationToken)
        => _rows.TryGetValue(sessionId, out var row) ? row : await RunAsync(sessionId, Task.FromResult, cancellationToken);

    /// <summary>Under the session write gate: hydrate, plan under the row monitor, await the write, apply under the monitor.</summary>
    public Task<T> CommitAsync<T>(string sessionId, Func<T> missing, Func<LoadedAssistantSession, AssistantSessionTransition<T>> plan, CancellationToken cancellationToken)
        => RunAsync(sessionId, async row =>
        {
            if (row is null)
                return missing();
            AssistantSessionTransition<T> planned;
            lock (row) planned = plan(row);
            if (planned.Write is { } write) await WriteThroughAsync(sessionId, row, write);
            if (planned.Apply is { } apply)
                lock (row) apply();
            return planned.Result;
        }, cancellationToken);

    /// <summary>Runs one operation under the session write gate, on the hydrated row or on null when the session is not recorded.</summary>
    public async Task<T> RunAsync<T>(string sessionId, Func<LoadedAssistantSession?, Task<T>> operation, CancellationToken cancellationToken)
    {
        var gate = Gate(sessionId);
        await gate.WaitAsync(cancellationToken);
        var notRecorded = false;
        try
        {
            var row = await HydrateAsync(sessionId, cancellationToken);
            notRecorded = row is null;
            return await operation(row);
        }
        finally
        {
            gate.Release();
            if (notRecorded) ForgetGate(sessionId, gate);
        }
    }

    /// <summary>Awaits one record write; an owner or fence that is no longer current evicts the row and applies nothing.</summary>
    public async Task WriteThroughAsync(string sessionId, LoadedAssistantSession? row, AssistantSessionRecordWrite write)
    {
        // A planned write always completes, so the store and the applied change never diverge on cancellation.
        var written = await store.WriteAsync(write, CancellationToken.None);
        if (written.Succeeded)
        {
            // A write extends the lease; one that completes after shutdown released it must not leave a full-length lease.
            await ReleaseIfShutDownAsync(sessionId, write.Fence);
            return;
        }
        if (written.Outcome is AssistantSessionRecordOutcome.OwnershipLost or AssistantSessionRecordOutcome.NotFound)
        {
            if (row is not null) LoseOwnership(sessionId, row);
            throw new AssistantSessionOwnershipException(sessionId, AssistantSessionOwnershipException.OwnershipLost,
                "This host process lost the session's ownership to another process; nothing was applied.");
        }
        // A proposal decided on a version that moved meanwhile; its caller refuses the decision with a conflict.
        if (written.Outcome == AssistantSessionRecordOutcome.VersionConflict)
            throw new AssistantProposalConflictException(write.SessionId);
        throw new AssistantContributionException($"Assistant session '{write.SessionId}' could not record the transition ({written.Outcome}); nothing was applied.");
    }

    /// <summary>Under the session write gate: single-flight hydration. It never takes a proposal gate.</summary>
    private async Task<LoadedAssistantSession?> HydrateAsync(string sessionId, CancellationToken cancellationToken)
    {
        if (_rows.TryGetValue(sessionId, out var loaded))
            return loaded;
        // A process that began shutting down takes no new ownership: its sessions go to the next process at once.
        ThrowIfShutDown(sessionId);
        var ownership = await store.AcquireOwnershipAsync(sessionId, _ownerToken, cancellationToken);
        if (ownership.Outcome == AssistantSessionRecordOutcome.NotFound)
            return null;
        if (!ownership.Succeeded || ownership.Fence is null)
            throw new AssistantSessionOwnershipException(sessionId, AssistantSessionOwnershipException.OwnedElsewhere,
                "Another host process currently owns this session's work. Retry after its lease lapses.", ownership.LeaseExpiresAt);
        if (await ReleaseIfShutDownAsync(sessionId, ownership.Fence))
            ThrowIfShutDown(sessionId);
        AssistantSessionRecord? record;
        AssistantRecordedHistory history;
        try
        {
            if ((record = await store.LoadAsync(sessionId, cancellationToken)) is null)
                return null;
            // Every snapshot, history and fingerprint is verified before anything is settled or acts on the row (FR-018).
            history = AssistantRecordedHistory.Rebuild(record);
        }
        // An ownership refusal, a disposed store or a cancellation keeps its own outcome and its lease handling.
        catch (Exception failure) when (failure is not (OperationCanceledException or ObjectDisposedException or AssistantSessionOwnershipException))
        {
            // Nothing was settled; the lease this hydration took is given back so the failure leaves no trace.
            try { await store.ReleaseOwnershipAsync(sessionId, ownership.Fence, CancellationToken.None); }
            catch (Exception) { }
            // Only verification or a decode failure shows the recorded state itself to be unreadable (FR-018). A store
            // that cannot answer right now (a pool timeout, exhausted retries, a read that kept changing, which the EF
            // store reports as AssistantContributionException) keeps its own, retryable outcome.
            if (IsUnreadable(failure))
                throw failure as AssistantSessionUnavailableException ?? new AssistantSessionUnavailableException(sessionId, "unreadable", failure);
            throw;
        }

        // Recovery settles what the recorded facts already decide, in one write, before anything acts on the row. The audit
        // records a settlement owes are written with it (with any an earlier hydration recorded but did not get to emit),
        // and cleared only once emitted, so a process that stops in between never loses them.
        var recovery = AssistantSessionRecovery.Settle(record, history.Messages, ownership.Fence, clock.GetUtcNow());
        var audits = record.PendingAudits.Concat(recovery.Audits).ToArray();
        try
        {
            if (recovery.Write is { } write)
                await WriteThroughAsync(sessionId, null, write with { PendingAudits = audits });
            // Owed records are emitted and cleared before the row is published: if either fails, nothing is loaded, so the
            // session's next access (in this process or another) hydrates again and emits them then.
            if (audits.Length > 0)
            {
                foreach (var settled in audits)
                    await auditSink.EmitAsync(settled, CancellationToken.None);
                await WriteThroughAsync(sessionId, null, new AssistantSessionRecordWrite(sessionId, ownership.Fence) { PendingAudits = [] });
            }
        }
        // A lost ownership is no longer this process's lease to give back; any other refusal or failure leaves the recorded
        // facts as they are, so the lease this hydration took is released, as a failed load releases it.
        catch (Exception failure) when (failure is not AssistantSessionOwnershipException)
        {
            try { await store.ReleaseOwnershipAsync(sessionId, ownership.Fence, CancellationToken.None); }
            catch (Exception) { }
            throw;
        }
        var row = new LoadedAssistantSession(recovery.Record.Session, ownership.Fence, recovery.Messages, recovery.Record.Context, history.PausedTurn, history.Snapshots);
        lock (row) AssistantSessionRecovery.RebuildClaims(row, recovery.Messages, history.PausedTurn, recovery.Record.Proposals);
        proposalStore?.Load(recovery.Record);
        row = _rows.GetOrAdd(sessionId, row);
        bool renew;
        lock (row) renew = row.NeedsRenewal;
        if (renew) EnsureRenewal();
        return row;
    }

    /// <summary>
    /// The decode failures a record store reports for recorded state it cannot read, and hydration's own verification
    /// refusals. A store that maps its decode failures itself (as the EF store does) already throws
    /// <see cref="AssistantSessionUnavailableException"/>; an infrastructure failure is never in this set.
    /// </summary>
    private static bool IsUnreadable(Exception failure)
        => failure is AssistantSessionUnavailableException or JsonException or NotSupportedException or ArgumentException
            or InvalidDataException or FormatException or InvalidCastException or OverflowException;

    /// <summary>
    /// Renews the lease of every loaded session that has a running turn or a running executor, as the background
    /// timer does. A session whose ownership moved is lost: its row is evicted and its running turn cancelled. After a
    /// graceful shutdown began, nothing is renewed, and a renewal that was already in flight releases the lease it
    /// extended again, so it can never undo the shutdown's release.
    /// </summary>
    public async Task RenewLeasesAsync(CancellationToken cancellationToken = default)
    {
        foreach (var (sessionId, row) in _rows.ToArray())
        {
            if (Volatile.Read(ref _disposed) == 1) return;
            AssistantSessionFence fence;
            lock (row)
            {
                if (!row.NeedsRenewal) continue;
                fence = row.Fence;
            }
            AssistantSessionRecordResult renewed;
            // One session's failing read must not stop the renewal of the others; the next guarded write detects a lost lease.
            try { renewed = await store.AcquireOwnershipAsync(sessionId, _ownerToken, cancellationToken); }
            catch (Exception) when (!cancellationToken.IsCancellationRequested) { continue; }
            if (!renewed.Succeeded || renewed.Fence != fence)
                LoseOwnership(sessionId, row);
            // Shutdown marks itself disposed before it releases, so a renewal landing after that release sees the mark here.
            else if (Volatile.Read(ref _disposed) == 1)
            {
                try { await store.ReleaseOwnershipAsync(sessionId, renewed.Fence!, CancellationToken.None); }
                catch (Exception) { }
            }
        }
    }

    /// <summary>Whether the background lease renewal is running.</summary>
    public bool RenewalActive => Volatile.Read(ref _renewal) is not null;

    /// <summary>
    /// A graceful shutdown stops lease renewal and releases the lease of every loaded session, so a restarted process
    /// takes its sessions over at once instead of waiting for the leases to lapse. Release is best effort: a release that
    /// fails or does not finish in time leaves its lease to lapse, and fences still refuse any later write from here.
    /// </summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1) return;
        Interlocked.Exchange(ref _renewal, null)?.Dispose();
        try { ReleaseLeasesAsync().Wait(ReleaseTimeout); }
        catch (Exception) { }
    }

    /// <summary>
    /// The graceful shutdown of <see cref="Dispose"/>, run by <see cref="AssistantLifecycle"/> while the
    /// service container is still usable: a store that opens a scope per operation (the EF store) can no longer do so once
    /// the container is being disposed. Idempotent; the container's later disposal finds the work already done.
    /// </summary>
    public async Task ShutDownAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1) return;
        Interlocked.Exchange(ref _renewal, null)?.Dispose();
        try { await ReleaseLeasesAsync().WaitAsync(ReleaseTimeout); }
        catch (Exception) { }
    }

    private void ThrowIfShutDown(string sessionId)
    {
        if (Volatile.Read(ref _disposed) == 1)
            throw new ObjectDisposedException(nameof(InMemoryAssistantSessionService), $"This host process is shutting down; assistant session '{sessionId}' was not loaded.");
    }

    /// <summary>After shutdown began, gives back the lease a completed store operation just took or extended; true when it did.</summary>
    private async Task<bool> ReleaseIfShutDownAsync(string sessionId, AssistantSessionFence fence)
    {
        if (Volatile.Read(ref _disposed) == 0) return false;
        try { await store.ReleaseOwnershipAsync(sessionId, fence, CancellationToken.None); }
        catch (Exception) { }
        return true;
    }

    private Task ReleaseLeasesAsync() => Task.WhenAll(_rows.ToArray().Select(async loaded =>
    {
        AssistantSessionFence fence;
        lock (loaded.Value) fence = loaded.Value.Fence;
        try { await store.ReleaseOwnershipAsync(loaded.Key, fence, CancellationToken.None); }
        catch (Exception) { }
    }));

    /// <summary>Starts the background lease renewal, unless it runs already or shutdown began.</summary>
    public void EnsureRenewal()
    {
        if (Volatile.Read(ref _renewal) is not null || Volatile.Read(ref _disposed) == 1) return;
        var timer = clock.CreateTimer(_ => _ = RenewInBackgroundAsync(), null, RenewalInterval, RenewalInterval);
        if (Interlocked.CompareExchange(ref _renewal, timer, null) is not null) timer.Dispose();
        // A shutdown that began meanwhile already stopped renewal; this late timer must not outlive it.
        else if (Volatile.Read(ref _disposed) == 1) Interlocked.Exchange(ref _renewal, null)?.Dispose();
    }

    private async Task RenewInBackgroundAsync()
    {
        // Renewal is best effort: a lease it fails to extend is detected by the next guarded write instead.
        try { await RenewLeasesAsync(); }
        catch (Exception) { }
    }

    /// <summary>
    /// Evicts a row whose ownership moved: its claims become no-ops, everything loaded for its proposals is forgotten,
    /// and the session's running turn is cancelled. Only the current row is lost: a stale row read before an eviction and
    /// a newer hydration never ends the newer row's work.
    /// </summary>
    private void LoseOwnership(string sessionId, LoadedAssistantSession row)
    {
        if (!_rows.TryRemove(new KeyValuePair<string, LoadedAssistantSession>(sessionId, row))) return;
        if (proposalStore is not null)
            lock (proposalStore.Mutation) proposalStore.Forget(sessionId);
        // Only the default registry can cancel by session; a replaced registry's turn fails at its next guarded write.
        if (turns is AssistantTurnRegistry registry) registry.CancelSession(sessionId);
    }

    private SemaphoreSlim Gate(string sessionId) => _gates.GetOrAdd(sessionId, _ => new(1, 1));

    // Probes for sessions that are not recorded must not accumulate gates. Only a hydration that completed and found no
    // record forgets the gate; after a failure or cancellation other callers may still be queued on it.
    private void ForgetGate(string sessionId, SemaphoreSlim gate)
    {
        if (!_rows.ContainsKey(sessionId))
            _gates.TryRemove(new KeyValuePair<string, SemaphoreSlim>(sessionId, gate));
    }
}
