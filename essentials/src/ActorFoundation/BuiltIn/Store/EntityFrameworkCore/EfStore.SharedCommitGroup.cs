namespace Kernel.EntityFramework;

// Group commit of the shared first-turn steps of the local owners of one database (#6350 item 3, CommitGroup.cs). The
// first-turn writer already takes each start's epoch, position and lease as its own row, so the steps of several owners
// merge into one set of statements under one Runtime protection of the publications their starts name.
public sealed partial class EfStore
{
    private ValueTask<Committed?> CommitSharedInlineGroupedAsync(CommitGroup group, CommitBatch batch, RootCheckpoints checkpoints,
        long sentAt, CancellationToken token)
    {
        var step = new SharedStep(this, batch, checkpoints, sentAt, token);
        return group.CommitAsync(new(step.Key, step.Starts.Length, token,
            () => CommitSharedInlineAloneAsync(batch, checkpoints, sentAt, token),
            steps => CommitMergedSharedInlineAsync([.. steps.Select(member => (SharedStep)member.Payload)]), step));
    }

    private sealed class SharedStep(EfStore store, CommitBatch batch, RootCheckpoints checkpoints, long sentAt, CancellationToken token)
    {
        internal EfStore Store { get; } = store;
        internal CommitBatch Batch { get; } = batch;
        internal RootCheckpoints Checkpoints { get; } = checkpoints;
        internal long SentAt { get; } = sentAt;
        internal CancellationToken Token { get; } = token;
        internal InlineRootCheckpoint[] Starts { get; } = [.. checkpoints.Commands.Cast<InlineRootCheckpoint>()];

        // Steps of one group share the hand-over mode of the fences. Their starts may name different publications: the
        // Runtime protection then locks each publication's rows in the one transaction.
        internal bool Key => Batch.HandOver;
    }

    // The steps of one group as one write: the union of their fences, their turns and their starts in group order, under
    // one Runtime protection of the publications they start. The result is each step's own share of what landed; null
    // when the group did not land.
    private async ValueTask<IReadOnlyList<Committed>?> CommitMergedSharedInlineAsync(List<SharedStep> group)
    {
        if (_inlineStarts?.AtomicPrimary is not { } protect) throw RootShape();
        if (!Mergeable(group)) return null;
        var first = group[0].Batch;
        var backlog = group.Any(step => step.Batch.DueBacklog is not null)
            ? group.SelectMany(step => step.Batch.DueBacklog ?? new Dictionary<int, int>()).ToDictionary(pair => pair.Key, pair => pair.Value)
            : null;
        var batch = CommitBatch.Owned([.. group.SelectMany(step => step.Batch.Fenced)], first.Lease, first.HandOver,
            [.. group.SelectMany(step => step.Batch.Turns)], [], []) with { DueBacklog = backlog, HandOverDue = group.Min(step => step.Batch.HandOverDue) };
        var checkpoints = group[0].Checkpoints with
        {
            Commands = [.. group.SelectMany(step => step.Checkpoints.Commands)],
            Revisions = group.SelectMany(step => step.Checkpoints.Revisions).ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal),
            DeferredJournal = group.SelectMany(step => step.Checkpoints.DeferredJournal).ToHashSet(StringComparer.Ordinal)
        };
        StoreBatchRules.Validate(batch, deferUpdateAliases: true, deferInsertAliases: HasActorAliases, ownedSets: OwnedSetsAvailable,
            supportsJobTrialClear: SupportsJobTrialClear, supportsDueBacklog: SupportsDueBacklog);
        var sentAt = group.Min(step => step.SentAt);
        var waits = Waits(batch);
        var offers = group.SelectMany(step => step.Starts).Select(start => start.SharedStart!).ToArray();
        using var cancel = new GroupCancellation(group);
        Committed staged = new(false, 0, []);
        // The protection may retry after a storage failure, the COMMIT's included, and each attempt calls the write again.
        var attempts = 0;
        var writing = false;
        try
        {
            var accepted = await protect(offers, async (transaction, ct) =>
            {
                attempts++;
                writing = true;
                staged = await CommitOwnedAsync(batch, waits, sentAt, checkpoints, ct, transaction);
                writing = false;
                return staged.Landed;
            }, () => group.All(step => !step.Store.PastCommitStep(step.SentAt, step.Batch) &&
                step.Starts.All(start => start.LeaseRemaining?.Invoke() > TimeSpan.Zero)), cancel.Token);
            if (!accepted || !staged.Landed) return null;
        }
        catch (OperationCanceledException) when (!cancel.Token.IsCancellationRequested)
        {
            // The protection's budget ran out, which it observes only before COMMIT (the COMMIT observes the members'
            // own tokens), and no earlier attempt left an unknown outcome (that is reported as one): nothing of the
            // group landed, and each member commits alone.
            return null;
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            // A statement of the merged write failed in the first attempt: that transaction never reached COMMIT, so
            // nothing of the group landed and each member commits alone. In a later attempt an earlier COMMIT may have
            // landed. That failure, and one at or after COMMIT, keep their own classification.
            if (writing && attempts == 1)
                throw new StoreException(Failure.Definite, "the merged write of a group commit failed: " + error.Message, error);
            throw Classify(error);
        }

        // Each step's share: its own insert sequences, in the order the merged writer wrote the turns.
        var all = staged.Seqs as long[] ?? [.. staged.Seqs];
        if (all.Length != batch.Turns.Sum(turn => turn.Sent.Count))
            throw new StoreException(Failure.Unknown, "a group commit returned other insert sequences than its turns sent");
        var shares = new Committed[group.Count];
        var at = 0;
        for (var i = 0; i < group.Count; i++)
        {
            var sent = group[i].Batch.Turns.Sum(turn => turn.Sent.Count);
            shares[i] = new Committed(true, staged.Now, new ArraySegment<long>(all, at, sent).ToArray())
            {
                // A start writes no retirement; whatever the writer reports stays with the step that led.
                RetiredReplies = i == 0 ? staged.RetiredReplies : [],
                InboxWrites = i == 0 ? staged.InboxWrites : []
            };
            at += sent;
        }
        return shares;
    }

    // Owners hold disjoint partitions, and a member's sends (the timer of a start that waits) stay inside its own fenced
    // partitions: the merged writer takes a hand-over epoch from the fences of the whole group. Two attempts of one
    // operation (an idempotency key sent twice) cannot share the statement that writes their receipt. A group that is
    // not so is committed member by member, and the receipt then answers the later attempt.
    private static bool Mergeable(List<SharedStep> group)
    {
        var owners = new Dictionary<int, SharedStep>();
        foreach (var step in group)
            foreach (var fence in step.Batch.Fenced)
                if (!owners.TryAdd(fence.Partition, step)) return false;
        var operations = new HashSet<(string, string)>();
        foreach (var start in group.SelectMany(step => step.Starts))
            if (!operations.Add((start.Scope.Tenant, start.Stage.Operation))) return false;
        return group.All(step => step.Batch.Window is null && step.Batch.Lease == group[0].Batch.Lease &&
            step.Batch.Turns.All(turn => turn.Sent.All(message =>
                owners.TryGetValue(message.Target.Partition, out var owner) && ReferenceEquals(owner, step))));
    }

    // The group's work stops only when every member has stopped waiting for it.
    private sealed class GroupCancellation : IDisposable
    {
        private readonly CancellationTokenSource _source = new();
        private readonly List<CancellationTokenRegistration> _registrations = [];
        private int _remaining;

        internal GroupCancellation(List<SharedStep> group)
        {
            _remaining = group.Count;
            foreach (var step in group)
                _registrations.Add(step.Token.Register(() =>
                {
                    if (Interlocked.Decrement(ref _remaining) == 0) _source.Cancel();
                }));
        }

        internal CancellationToken Token => _source.Token;

        public void Dispose()
        {
            foreach (var registration in _registrations) registration.Dispose();
            _source.Dispose();
        }
    }
}
