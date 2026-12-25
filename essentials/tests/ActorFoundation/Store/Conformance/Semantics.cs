using System.Diagnostics;

namespace Kernel.Store.Conformance;

/// <summary>
/// Required: the kernel depends on it. Reference: what <see cref="InMemoryStore"/> does where the contract is silent
/// and the kernel never relies on it; a provider that differs is reported, not failed.
/// </summary>
public enum Level { Required, Reference }

/// <param name="Partitions">How many partitions the case's fresh store has.</param>
public sealed record Case(string Name, Level Level, Func<Context, Task> Body, int Partitions = 2);

public sealed record Outcome(Case Case, bool Passed, bool Skipped, string Detail, TimeSpan Took);

public sealed class ConformanceException(string message) : Exception(message);

public sealed class SkipException(string message) : Exception(message);

/// <summary>A fresh store for one case, with helpers.</summary>
public sealed class Context(ProvidedStore provided)
{
    public ProvidedStore Provided => provided;
    public IKernelStore S => provided.Store;
    public List<string> Notes { get; } = [];

    /// <summary>The defects the run switched on, for a case whose mutation lives in the case's own steps (<see cref="Flaw.StableNodeName"/>).</summary>
    public Flaw Flaws { get; init; }

    public static readonly TimeSpan Long = TimeSpan.FromSeconds(30);

    private readonly Dictionary<(int, long), TimeSpan> _leases = [];

    /// <summary>The commit-step deadline defaults to the lease requested by the take.</summary>
    private TimeSpan LeaseOf(int partition, long epoch) => _leases.GetValueOrDefault((partition, epoch), Long);

    public async Task<Lease> Take(int partition, string node = "a", TimeSpan? lease = null)
    {
        var taken = await S.TakeAsync(partition, node, lease ?? Long);
        That(taken is not null, $"take of partition {partition} by {node} returned null");
        _leases[(partition, taken!.Epoch)] = lease ?? Long;
        return taken!;
    }

    /// <summary>A take as the kernel's host does it: a failure is tried again.</summary>
    public async Task<Lease> TakeRetrying(int partition, string node)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                if (await S.TakeAsync(partition, node, Long) is { } lease) return lease;
                That(attempt < 100, $"{node} could not take partition {partition} in 100 attempts");
            }
            catch (Exception e) when (attempt < 100) { Notes.Add("take retried: " + (e is StoreException s ? s.Failure.ToString() : e.GetType().Name)); }
            await Task.Delay(20);
        }
    }

    /// <summary>The store's time, read with a poll that can return nothing.</summary>
    public async Task<long> Now(int partition = 0) => (await S.PollAsync(partition, 0, TimeSpan.Zero, 1)).Now;

    /// <summary>Every row of the partition that is not done, whatever its mark, due or not.</summary>
    public async Task<IReadOnlyList<Stored>> All(int partition) => (await S.PollAsync(partition, long.MaxValue, TimeSpan.FromDays(3650), 100_000)).Messages;

    public async Task<Stored?> Row(int partition, string id) => (await All(partition)).FirstOrDefault(m => m.Message.Id == id);

    public Task<Committed> Commit(Lease lease, int partition, IReadOnlyList<TurnCommit> turns, IReadOnlyList<InboxKey>? seen = null, IReadOnlyList<InboxKey>? trial = null, bool handOver = false, TimeSpan? leaseFor = null, long handOverDue = long.MaxValue) =>
        S.CommitAsync(new CommitBatch(partition, lease.Epoch, lease.Position, leaseFor ?? LeaseOf(partition, lease.Epoch), handOver, turns, seen ?? [], trial ?? []) { HandOverDue = handOverDue }).AsTask();

    public Task<Committed> Commit(int partition, long epoch, long position, IReadOnlyList<TurnCommit> turns, IReadOnlyList<InboxKey>? seen = null, IReadOnlyList<InboxKey>? trial = null) =>
        S.CommitAsync(new CommitBatch(partition, epoch, position, LeaseOf(partition, epoch), false, turns, seen ?? [], trial ?? [])).AsTask();

    /// <summary>A commit that must land. Transient failures are tried again, as the kernel does.</summary>
    public async Task<Committed> Lands(Func<Task<Committed>> commit, string what = "the commit")
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                var result = await commit();
                That(result.Landed, $"{what} did not land");
                return result;
            }
            catch (StoreException e) when (e.Failure == Failure.Transient && attempt < 20) { await Task.Delay(20); }
        }
    }

    /// <summary>
    /// A commit that must not land: the fence matched nothing, or the store refused it. Returns how it was refused
    /// ("fence", "unknown", "definite"), since the contract does not say which a count that does not match is.
    /// </summary>
    public async Task<string> Refused(Func<Task<Committed>> commit, string what = "the commit")
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                var result = await commit();
                That(!result.Landed, $"{what} landed");
                return "not landed";
            }
            catch (StoreException e) when (e.Failure == Failure.Transient && attempt < 20) { await Task.Delay(20); }
            catch (StoreException e) { return e.Failure.ToString().ToLowerInvariant(); }
        }
    }

    public static void That(bool condition, string message)
    {
        if (!condition) throw new ConformanceException(message);
    }

    public static void Equal<T>(T expected, T actual, string what)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual)) throw new ConformanceException($"{what}: expected {expected}, got {actual}");
    }
}

/// <summary>Builders for the records of a commit.</summary>
public static class Make
{
    public static Message M(string id, int partition, string kind = "k", string? payload = null, long? due = null, long? keep = null, string target = "x") =>
        new(id, InstanceRef.In(partition, target), kind, payload, Due: due, KeepUntil: keep);

    public static InstanceRow Row(string id, long revision, string state = "{}", InstanceStatus status = InstanceStatus.Running) =>
        new(id, "m", "d", status, state, revision, null);

    public static TurnCommit Turn(string instance, InstanceRow? row = null, long? expected = null, IReadOnlyList<InboxKey>? consumed = null, IReadOnlyList<InboxKey>? done = null,
        IReadOnlyList<Message>? sent = null, IReadOnlyList<SubscriptionRow>? subscribed = null, IReadOnlyList<SubscriptionRow>? unsubscribed = null, string? journal = "[]",
        bool unsubscribe = false, IReadOnlyList<InboxKey>? held = null) =>
        new(instance, row, expected, consumed ?? [], done ?? [], sent ?? [], subscribed ?? [], unsubscribed ?? [], journal, unsubscribe, held);

    /// <summary>A delete of an ended instance at its revision, as the kernel writes it: its waits go too, and its own journal row says so.</summary>
    public static TurnCommit Delete(string instance, long expected, IReadOnlyList<InboxKey>? consumed = null) =>
        new(instance, null, expected, consumed ?? [], [], [], [], [], "[\"deleted\"]", Unsubscribe: true, Delete: true);

    /// <summary>A new instance, created with a journal row: the commonest turn.</summary>
    public static TurnCommit New(string instance, IReadOnlyList<Message>? sent = null) => Turn(instance, Row(instance, 1), sent: sent);
}

/// <summary>The semantic tests of each <see cref="IKernelStore"/> operation, as the contract and the in-memory store define them.</summary>
public static class Semantics
{
    private static readonly TimeSpan Short = TimeSpan.FromMilliseconds(300);
    private static readonly TimeSpan PastShort = TimeSpan.FromMilliseconds(700);

    public static IReadOnlyList<Case> Cases { get; } =
    [
        RetirementJournalChecks.Case,
        PhysicalRetirementChecks.Case,
        .. JobTrialClearChecks.Cases,
        MarkerInsertChecks.Case,
        BatchIntegrityChecks.Atomic,
        DeleteShapeChecks.Case,
        AliasMutationChecks.Case,
        AliasInsertChecks.Case,
        BatchIntegrityChecks.Capability,
        IdentityMetadataChecks.Case,
        IdentityClockChecks.Case,
        IdentityTerminalJobsChecks.Case,
        StoredStateChecks.Case,
        StoredStateChecks.AbsentState,
        .. OwnedSetChecks.Cases,
        .. NodeLeaseChecks.Cases,
        new("actor addressing: an unwritten workflow retains its identity, state and owed job on alias delivery", Level.Required, VirtualActorAliases.Run),
        new("actor addressing: requested spellings resolve under the provider actor collation in one snapshot", Level.Required, async c =>
        {
            var ids = new[] { "0/First", "0/first", "0/New", "0/new" };
            var lease = await c.Take(0);
            await c.Lands(() => c.Commit(lease, 0, [Make.New(ids[0])]));
            var routes = (await c.S.LoadActorsAsync(ids)).ToDictionary(r => r.Requested, StringComparer.Ordinal);
            Context.That(routes.Count == 4 && routes[ids[0]].Row?.Id == ids[0] && routes[ids[2]].Row is null && routes[ids[3]].Row is null,
                "load lost a requested spelling, known row or missing candidate");
            Context.Equal(c.Provided.CaseEquivalentTopic ? ids[0] : ids[1], routes[ids[1]].Canonical, "existing alias");
            Context.Equal(c.Provided.CaseEquivalentTopic ? ids[0] : null, routes[ids[1]].Row?.Id, "stored actor spelling");
            Context.Equal(c.Provided.CaseEquivalentTopic ? ids[2] : ids[3], routes[ids[3]].Canonical, "first missing candidate");
        }),
        new("child issuance: the parent pins both exact targets through provider takeover", Level.Required, IssuedChildren.AcrossTakeover),
        new("inbox identity: cold termination consumes all original UTF-16 job tickets and the checkpoint registry", Level.Required, OpaqueTickets.ColdTerminate),
        new("inbox identity: one workflow drives exact UTF-16 ticket twins through takeover and selective recall", Level.Required, OpaqueTickets.ThroughWorker),
        new("inbox identity: ticket tuple, ordinary wire ID and actor send are independently consumable", Level.Required, async c =>
        {
            var lease = await c.Take(0);
            var one = InboxKey.Ticket("0/a!b", "c");
            var two = InboxKey.Ticket("0/a", "b!c");
            Context.That(one.Id == two.Id && one != two, "fixture requires two tickets with one logical wire ID");
            var ordinary = Make.M(one.Id, 0) with { KeepUntil = long.MaxValue };
            var issued = ordinary.AsIssued() with { KeepUntil = null };
            Context.That(await c.S.AddAsync(issued), "outside add must accept a copied message under ordinary origin");
            var first = ordinary.WithInboxScope(one.Scope) with { KeepUntil = null };
            var second = ordinary.WithInboxScope(two.Scope) with { KeepUntil = null };
            await c.Lands(() => c.Commit(lease, 0, [Make.New("0/a", [first, second, issued])]));
            var keys = (await c.All(0)).Select(m => m.Message.InboxKey).ToHashSet();
            Context.That(keys.SetEquals([ordinary.InboxKey, one, two, issued.InboxKey]), "poll lost an origin or its ticket tuple");
            await c.Lands(() => c.Commit(0, lease.Epoch, 1, [Make.Turn("0/a", consumed: [one, issued.InboxKey], done: [ordinary.InboxKey])]));
            Context.That(!await c.S.AddAsync(issued) && (await c.All(0)).Select(m => m.Message.InboxKey).SequenceEqual([two]),
                "consumption lost ordinary replay or removed another ticket");
            if (c.Provided.LargestInboxId is { } id)
            {
                var outside = Make.M(id, 0);
                var ticket = outside.WithInboxScope(InboxKey.Ticket("0/a", id[4..]).Scope);
                Context.That(await c.S.AddAsync(outside) && !await c.S.AddAsync(outside), "maximum ordinary wire ID did not deduplicate");
                await c.Lands(() => c.Commit(0, lease.Epoch, 2, [Make.Turn("0/a", sent: [ticket])]));
                var matching = (await c.All(0)).Where(m => m.Message.Id == id).Select(m => m.Message.InboxKey).ToHashSet();
                Context.That(matching.SetEquals([outside.InboxKey, ticket.InboxKey]), "maximum wire ID did not survive round trip in both scopes");
                await c.Lands(() => c.Commit(0, lease.Epoch, 3, [Make.Turn("0/a", consumed: [outside.InboxKey, ticket.InboxKey])]));
                Context.That(await c.S.AddAsync(outside), "maximum wire ID was not recalled");
            }
        }),
        new("inbox identity: opaque issued handles use ordinal comparison", Level.Required, async c =>
        {
            var lease = await c.Take(0);
            var variants = new[] { "Render", "render", "rénder", "render ", "x\ud800", "x\ufffd", "x\ud801", "x\0", "QQBC" }.Select(k => InboxKey.Ticket("0/job", k)).ToArray();
            // A representable issued ID may equal the exact base64 text of an escaped wire ID.
            variants = [.. variants, new InboxKey(Convert.ToBase64String(DurableKeyJson.CodeUnits(variants[4].Id)), variants[4].Scope)];
            var tickets = variants.Select(k => Make.M(k.Id, 0).WithInboxScope(k.Scope)).ToArray();
            await c.Lands(() => c.Commit(lease, 0, [Make.New("0/job", tickets)]));
            Context.That((await c.All(0)).Select(r => r.Message.InboxKey).ToHashSet().SetEquals(variants), "cold poll changed or conflated issued wire values");
            var missing = InboxKey.Ticket("0/job", "absent");
            await c.Refused(() => c.Commit(0, lease.Epoch, 1, [Make.Turn("0/job", consumed: [variants[4], missing])]), "required delete of a missing issued key");
            Context.That((await c.All(0)).Select(r => r.Message.InboxKey).ToHashSet().SetEquals(variants), "mixed refusal removed an issued UTF-16 twin");
            await c.Lands(() => c.Commit(0, lease.Epoch, 1, [Make.Turn("0/job", consumed: [variants[1]])]));
            Context.That((await c.All(0)).Select(r => r.Message.InboxKey).ToHashSet().SetEquals(variants.Where(k => k != variants[1])), "consume matched a case, accent or trailing-space twin");
        }),
        // ---- take and release ----------------------------------------------------------------------------------------
        new("take: a free partition", Level.Required, async c =>
        {
            var lease = await c.Take(0);
            try { await c.S.AddAsync(new Message("supplied", new("0/a"), Kinds.Job)); throw new ConformanceException("Outside ticket accepted."); }
            catch (ArgumentException) { }
            Context.That(await c.Row(0, "supplied") is null, "rejected outside ticket wrote a row");
            IKernelStore wrapped = new RecordingStore(new FaultyStore(c.S, 0, 1));
            Context.Equal(c.S.SupportsCommitWindow, wrapped.SupportsCommitWindow, "decorators must forward conditional commit support");
            if (!wrapped.SupportsCommitWindow)
            {
                var guarded = new CommitBatch(0, lease.Epoch, lease.Position, TimeSpan.FromSeconds(10), false, [], [], [])
                    { Window = new(lease.Now, lease.Now + 10_000) };
                try { await c.S.CommitAsync(guarded); throw new ConformanceException("Unsupported conditional commit executed."); }
                catch (NotSupportedException) { }
                await c.Lands(() => c.Commit(lease, 0, []), "same fence after refusing the conditional commit");
            }
            Context.That(lease.Epoch > 0, $"epoch {lease.Epoch} after the first take");
            Context.Equal(0L, lease.Position, "position of a new partition");
            var now = await c.Now();
            Context.That(Math.Abs(now - lease.Now) < 5_000, $"the take's time {lease.Now} and a poll's time {now} are far apart");
        }),
        new("take: by its owner again bumps the epoch", Level.Required, async c =>
        {
            var first = await c.Take(0);
            var second = await c.Take(0);
            Context.Equal(first.Epoch + 1, second.Epoch, "epoch after a second take by the owner");
        }),
        new("take: refused while another owner's lease is live", Level.Required, async c =>
        {
            await c.Take(0, "a");
            Context.That(await c.S.TakeAsync(0, "b", Context.Long) is null, "b took a partition whose lease is live");
            Context.That(await c.S.TakeAsync(1, "b", Context.Long) is not null, "another partition is not free");
        }),
        new("take: allowed once the lease expired; position carries over", Level.Required, async c =>
        {
            var a = await c.Take(0, "a", Short);
            await c.Lands(() => c.Commit(a, 0, [Make.New("0/i")]));
            await Task.Delay(PastShort);
            var b = await c.Take(0, "b");
            Context.Equal(a.Epoch + 1, b.Epoch, "epoch after the takeover");
            Context.Equal(1L, b.Position, "position after the takeover");
        }),
        new("take: a death adds one attempt to exactly what the lost owner had on trial", Level.Required, async c =>
        {
            foreach (var id in new[] { "t1", "t2", "s1", "n1" }) await c.S.AddAsync(Make.M(id, 0));
            await c.S.AddAsync(Make.M("o1", 1));
            var a = await c.Take(0, "a", Short);
            await c.Lands(() => c.Commit(a, 0, [], seen: ["s1"], trial: ["t1", "t2"]));
            // Partition 1 has an epoch with the same number, and its row is on trial there: it must not be counted.
            var other = await c.Take(1, "c");
            Context.Equal(a.Epoch, other.Epoch, "partition 1's first epoch (this case needs it equal to partition 0's)");
            await c.Lands(() => c.Commit(other, 1, [], trial: ["o1"]));
            await Task.Delay(PastShort);
            await c.Take(0, "b");
            var rows = (await c.All(0)).ToDictionary(r => r.Message.Id);
            Context.Equal(1, rows["t1"].Attempts, "attempts of t1, on trial");
            Context.Equal(1, rows["t2"].Attempts, "attempts of t2, on trial");
            Context.Equal(0, rows["s1"].Attempts, "attempts of s1, only seen");
            Context.Equal(0, rows["n1"].Attempts, "attempts of n1, never held");
            Context.Equal(0, (await c.Row(1, "o1"))!.Attempts, "attempts of o1, on trial in another partition");
        }),
        new("take: only rows on trial at the lost owner's last epoch are counted", Level.Required, async c =>
        {
            await c.S.AddAsync(Make.M("old", 0));
            await c.S.AddAsync(Make.M("new", 0));
            var first = await c.Take(0, "a");
            await c.Lands(() => c.Commit(first, 0, [], trial: ["old"]));
            var second = await c.Take(0, "a", Short);
            await c.Lands(() => c.Commit(second, 0, [], trial: ["new"]));
            await Task.Delay(PastShort);
            await c.Take(0, "b");
            Context.Equal(0, (await c.Row(0, "old"))!.Attempts, "attempts of a row on trial at an earlier epoch of the lost owner");
            Context.Equal(1, (await c.Row(0, "new"))!.Attempts, "attempts of the row on trial at its last epoch");
        }),
        new("take: by the same node after its lease expired is not a death", Level.Required, async c =>
        {
            await c.S.AddAsync(Make.M("t", 0));
            var a = await c.Take(0, "a", Short);
            await c.Lands(() => c.Commit(a, 0, [], trial: ["t"]));
            await Task.Delay(PastShort);
            await c.Take(0, "a");
            Context.Equal(0, (await c.Row(0, "t"))!.Attempts, "attempts after the same node took again");
        }),
        new("release: frees the partition at once and is not a death", Level.Required, async c =>
        {
            await c.S.AddAsync(Make.M("t", 0));
            var a = await c.Take(0, "a");
            await c.Lands(() => c.Commit(a, 0, [], trial: ["t"]));
            await c.S.ReleaseAsync(0, a.Epoch);
            var b = await c.S.TakeAsync(0, "b", Context.Long);
            Context.That(b is not null, "b could not take a released partition");
            Context.Equal(0, (await c.Row(0, "t"))!.Attempts, "attempts after a release");
        }),
        new("release: with an old epoch changes nothing", Level.Required, async c =>
        {
            var first = await c.Take(0, "a");
            await c.Take(0, "a");
            await c.S.ReleaseAsync(0, first.Epoch);
            Context.That(await c.S.TakeAsync(0, "b", Context.Long) is null, "a release with an old epoch freed the partition");
        }),

        // ---- the fenced commit --------------------------------------------------------------------------------------
        new("commit: lands and writes every record kind", Level.Required, async c =>
        {
            await c.S.AddAsync(Make.M("in", 0));
            await c.S.AddAsync(Make.M("cmd", 0, keep: await c.Now() + 60_000));
            await c.S.AddAsync(Make.M("held", 0));
            await c.S.AddAsync(Make.M("tried", 0));
            var lease = await c.Take(0);
            var sent = new[] { Make.M("0/i#1.0000", 0, target: "j"), Make.M("0/i#1.0001", 1, target: "k") };
            var sub = new SubscriptionRow("key", "0/i", "w");
            var result = await c.Lands(() => c.Commit(lease, 0, [Make.Turn("0/i", Make.Row("0/i", 1, "{\"n\":1}"), consumed: ["in"], done: ["cmd"], sent: sent, subscribed: [sub], journal: "[\"j\"]")],
                seen: ["held"], trial: ["tried"]));
            Context.Equal(2, result.Seqs.Count, "seqs returned");
            Context.That(result.Seqs[0] < result.Seqs[1], "seqs are not increasing in the order sent");
            var row = (await c.S.LoadAsync(["0/i"])).Single();
            Context.Equal(Make.Row("0/i", 1, "{\"n\":1}"), row, "the instance row");
            var rows = (await c.All(0)).ToDictionary(r => r.Message.Id);
            Context.That(!rows.ContainsKey("in"), "the consumed message is still there");
            Context.That(!rows.ContainsKey("cmd"), "the done command is still polled");
            Context.Equal(lease.Epoch, rows["held"].Seen, "seen of the held message");
            Context.Equal((lease.Epoch, lease.Epoch), (rows["tried"].Seen, rows["tried"].Trial), "seen and trial of the tried message");
            Context.Equal(result.Seqs[0], rows["0/i#1.0000"].Seq, "seq of the sent message as stored");
            Context.Equal(sent[1], (await c.Row(1, "0/i#1.0001"))!.Message, "the message sent to partition 1");
            Context.Equal(sub, (await c.S.FindSubscriptionsAsync("key")).Single(), "the subscription");
            var journal = (await c.S.ReadJournalAsync(0, 0, 10)).Single();
            Context.Equal(new JournalRow(0, 1, "0/i", 1, "[\"j\"]"), journal, "the journal row");
            await c.Lands(() => c.Commit(0, lease.Epoch, 1, [Make.New("0/next")]), "a commit at the moved position");
        }),
        new("commit: journaled creations survive large batches and roll back together on refusal", Level.Required, async c =>
        {
            var lease = await c.Take(0);
            var outside = c.Provided.NewClient();
            var from = 0;
            // Oracle 10.0.12 acknowledged the 125 creations without their journal, and threw at 420 (#4358).
            foreach (var count in new[] { 125, 420 })
            {
                var ids = Enumerable.Range(from, count).Select(i => $"0/v{i:D3}").ToArray();
                var turns = ids.Select(id => Make.New(id)).ToArray();
                await c.Lands(() => c.Commit(0, lease.Epoch, from, turns));
                Context.Equal((long)(from + count), (await outside.ProjectedAsync(0)).Written, "partition position");
                var rows = await outside.LoadAsync(ids);
                Context.That(rows.OrderBy(r => r.Id, StringComparer.Ordinal).SequenceEqual(ids.Select(id => Make.Row(id, 1))), "durable instances");
                var journal = await outside.ReadJournalAsync(0, from, count + 1);
                var expected = ids.Select((id, i) => new JournalRow(0, from + i + 1, id, 1, "[]"));
                Context.That(journal.SequenceEqual(expected), $"durable journal rows after {count} creations (read {journal.Count})");
                from += count;
            }

            // With a missing message, EF's late delete count rolls back the earlier instance and journal inserts.
            var idsToCreate = Enumerable.Range(0, 125).Select(i => $"0/mixed{i:D3}").ToArray();
            var mixed = idsToCreate.Select(id => Make.New(id)).ToArray();
            mixed[^1] = mixed[^1] with { Consumed = ["input"] };
            var outcome = await c.Refused(() => c.Commit(0, lease.Epoch, from, mixed));
            if (c.Provided.MissingConsumeOutcome is { } expectedOutcome)
                Context.Equal(expectedOutcome, outcome, "missing consume outcome");
            c.Notes.Add(outcome);
            Context.Equal((long)from, (await outside.ProjectedAsync(0)).Written, "position after refusal");
            Context.Equal(0, (await outside.LoadAsync(idsToCreate)).Count, "instances after refusal");
            Context.Equal(0, (await outside.ReadJournalAsync(0, from, mixed.Length + 1)).Count, "journal rows after refusal");

            // Supply only the missing input, then repeat the identical mixed commit with the original fence.
            Context.That(await outside.AddAsync(Make.M("input", 0)), "the control input already exists");
            await c.Lands(() => c.Commit(0, lease.Epoch, from, mixed));
            Context.Equal((long)(from + mixed.Length), (await outside.ProjectedAsync(0)).Written, "position after retry");
            var created = await outside.LoadAsync(idsToCreate);
            Context.That(created.OrderBy(r => r.Id, StringComparer.Ordinal).SequenceEqual(idsToCreate.Select(id => Make.Row(id, 1))), "instances after retry");
            var durable = await outside.ReadJournalAsync(0, from, mixed.Length + 1);
            Context.That(durable.SequenceEqual(idsToCreate.Select((id, i) => new JournalRow(0, from + i + 1, id, 1, "[]"))), "journal rows after retry");
            Context.That(await outside.AddAsync(Make.M("input", 0)), "the successful mixed commit did not remove its input");
        }),
        new("commit: refused for an old epoch, and writes nothing", Level.Required, async c =>
        {
            await c.S.AddAsync(Make.M("in", 0));
            await c.S.AddAsync(Make.M("held", 0));
            var old = await c.Take(0);
            await c.Take(0);
            await c.Refused(() => c.Commit(old, 0, [Make.Turn("0/i", Make.Row("0/i", 1), consumed: ["in"], sent: [Make.M("0/i#1.0000", 1)], subscribed: [new("key", "0/i", "w")])], seen: ["held"]));
            await NothingWritten(c);
        }),
        new("commit: refused for a wrong position, and writes nothing", Level.Required, async c =>
        {
            await c.S.AddAsync(Make.M("in", 0));
            await c.S.AddAsync(Make.M("held", 0));
            var lease = await c.Take(0);
            await c.Refused(() => c.Commit(0, lease.Epoch, lease.Position + 5, [Make.Turn("0/i", Make.Row("0/i", 1), consumed: ["in"], sent: [Make.M("0/i#1.0000", 1)], subscribed: [new("key", "0/i", "w")])], seen: ["held"]));
            await NothingWritten(c);
        }),
        Atomic("an update at the wrong revision", async (c, _) =>
        {
            var taken = await c.Take(0);
            await c.Lands(() => c.Commit(0, taken.Epoch, 0, [Make.New("0/b")]));
            return Make.Turn("0/b", Make.Row("0/b", 3), expected: 2);
        }),
        Atomic("a create of a row that exists", async (c, _) =>
        {
            var taken = await c.Take(0);
            await c.Lands(() => c.Commit(0, taken.Epoch, 0, [Make.New("0/b")]));
            return Make.Turn("0/b", Make.Row("0/b", 1));
        }),
        Atomic("a consume of a message that is not there", (_, _) => Task.FromResult(Make.Turn("0/b", Make.Row("0/b", 1), consumed: ["ghost"]))),
        Atomic("a consume of a message that is done", async (c, now) =>
        {
            await c.S.AddAsync(Make.M("cmd", 0, keep: now + 60_000));
            var taken = await c.Take(0);
            await c.Lands(() => c.Commit(0, taken.Epoch, 0, [Make.Turn("0/b", Make.Row("0/b", 1), done: ["cmd"])]));
            return Make.Turn("0/c", Make.Row("0/c", 1), done: ["cmd"]);
        }),
        Atomic("a send of a message id that exists", async (c, _) =>
        {
            await c.S.AddAsync(Make.M("dup", 1));
            return Make.Turn("0/b", Make.Row("0/b", 1), sent: [Make.M("dup", 1)]);
        }),
        new("commit: revision checks", Level.Required, async c =>
        {
            var lease = await c.Take(0);
            await c.Lands(() => c.Commit(lease, 0, [Make.New("0/i")]));
            await c.Lands(() => c.Commit(0, lease.Epoch, 1, [Make.Turn("0/i", Make.Row("0/i", 2, "{\"v\":2}"), expected: 1)]), "an update at the right revision");
            await c.Refused(() => c.Commit(0, lease.Epoch, 2, [Make.Turn("0/i", Make.Row("0/i", 3), expected: 1)]), "an update at an old revision");
            Context.Equal(2L, (await c.S.LoadAsync(["0/i"])).Single().Revision, "revision after a refused update");
            // A turn may commit without a journal row (a history level that records nothing): the position stays.
            await c.Lands(() => c.Commit(0, lease.Epoch, 2, [Make.Turn("0/i", Make.Row("0/i", 3), expected: 2, journal: null)]), "an update without a journal row");
            await c.Lands(() => c.Commit(0, lease.Epoch, 2, []), "a commit at the unchanged position");
        }),
        new("commit: consumed is deleted, done stays as a marker that refuses a second add", Level.Required, async c =>
        {
            var keep = await c.Now() + 60_000;
            await c.S.AddAsync(Make.M("eat", 0));
            await c.S.AddAsync(Make.M("cmd", 0, keep: keep));
            var lease = await c.Take(0);
            await c.Lands(() => c.Commit(lease, 0, [Make.Turn("0/i", Make.Row("0/i", 1), consumed: ["eat"], done: ["cmd"])]));
            Context.Equal(0, (await c.All(0)).Count, "rows polled after consuming both");
            Context.That(await c.S.AddAsync(Make.M("eat", 0)), "a consumed message's id cannot be added again");
            Context.That(!await c.S.AddAsync(Make.M("cmd", 0, keep: keep)), "a done command was added again inside its window");
            await c.Refused(() => c.Commit(0, lease.Epoch, 1, [Make.Turn("0/j", Make.Row("0/j", 1), done: ["cmd"])]), "marking a done command done again");
            await c.Lands(() => c.Commit(0, lease.Epoch, 1, [Make.Turn("0/j", Make.Row("0/j", 1), consumed: ["eat"])]), "consuming the re-added message");
            await c.Refused(() => c.Commit(0, lease.Epoch, 2, [Make.Turn("0/k", Make.Row("0/k", 1), consumed: ["eat"])]), "consuming a message twice");
        }),
        new("commit: seen and trial marks", Level.Required, async c =>
        {
            foreach (var id in new[] { "m1", "m2", "m3" }) await c.S.AddAsync(Make.M(id, 0));
            var lease = await c.Take(0);
            await c.Lands(() => c.Commit(lease, 0, [], seen: ["m1"], trial: ["m2"]));
            var now = (await c.S.PollAsync(0, lease.Epoch, TimeSpan.Zero, 10)).Messages;
            Context.Equal("m3", string.Join(",", now.Select(m => m.Message.Id)), "a poll at the marking epoch");
            var later = (await c.S.PollAsync(0, lease.Epoch + 1, TimeSpan.Zero, 10)).Messages.ToDictionary(m => m.Message.Id);
            Context.Equal((lease.Epoch, 0L), (later["m1"].Seen, later["m1"].Trial), "m1 seen, trial");
            Context.Equal((lease.Epoch, lease.Epoch), (later["m2"].Seen, later["m2"].Trial), "m2 seen, trial");
            Context.Equal((0L, 0L), (later["m3"].Seen, later["m3"].Trial), "m3 seen, trial");
        }),
        new("commit: a hand-over writes the partition's own messages as seen", Level.Required, async c =>
        {
            var lease = await c.Take(0);
            await c.Lands(() => c.Commit(lease, 0, [Make.New("0/i", [Make.M("0/i#1.0000", 0), Make.M("0/i#1.0001", 1)])], handOver: true));
            await c.Lands(() => c.Commit(0, lease.Epoch, 1, [Make.New("0/j", [Make.M("0/j#1.0000", 0)])]));
            Context.Equal(lease.Epoch, (await c.Row(0, "0/i#1.0000"))!.Seen, "seen of a message handed over in its own partition");
            Context.Equal(0L, (await c.Row(1, "0/i#1.0001"))!.Seen, "seen of a message to another partition");
            Context.Equal(0L, (await c.Row(0, "0/j#1.0000"))!.Seen, "seen of an own message without hand-over");
        }),
        new("commit: a hand-over writes an own message due after its bound unseen", Level.Required, async c =>
        {
            // #6485: the owner does not hold a send due after the bound, so the store must leave it for the poll.
            var lease = await c.Take(0);
            var bound = await c.Now() + 60_000;
            await c.Lands(() => c.Commit(lease, 0, [Make.New("0/i", [Make.M("0/i#1.0000", 0, due: bound),
                Make.M("0/i#1.0001", 0, due: bound + 1), Make.M("0/i#1.0002", 0)])], handOver: true, handOverDue: bound));
            Context.Equal(lease.Epoch, (await c.Row(0, "0/i#1.0000"))!.Seen, "seen of an own message due at the bound");
            Context.Equal(0L, (await c.Row(0, "0/i#1.0001"))!.Seen, "seen of an own message due after the bound");
            Context.Equal(lease.Epoch, (await c.Row(0, "0/i#1.0002"))!.Seen, "seen of an own message without a delay");
        }),
        new("commit: an empty commit leaves the node lease deadline alone", Level.Required, async c =>
        {
            var lease = await c.Take(0, "a", TimeSpan.FromMilliseconds(600));
            await c.Lands(() => c.Commit(lease, 0, [], leaseFor: Context.Long), "the empty fence");
            await Task.Delay(800);
            Context.That(await c.S.TakeAsync(0, "b", Context.Long) is not null, "the empty fence extended the node lease");
        }),
        new("commit: an empty commit tells a stale owner", Level.Required, async c =>
        {
            var old = await c.Take(0);
            await c.Take(0);
            await c.Refused(() => c.Commit(old, 0, []), "a beat at an old epoch");
        }),
        new("commit: seqs of one commit follow the order sent (the kernel's fixed-width ids)", Level.Required, async c =>
        {
            var lease = await c.Take(0);
            var sent = Enumerable.Range(0, 12).Select(i => Make.M($"0/a#1.{i:D4}", 1, target: "b")).ToList();
            var result = await c.Lands(() => c.Commit(lease, 0, [Make.New("0/a", sent)]));
            await SentInOrder(c, sent, result);
        }),
        new("commit: promotion sends an older timer before a newer one across revision 9 to 10", Level.Required, async c =>
        {
            var lease = await c.Take(0);
            var target = InstanceRef.In(1, "b");
            var due = lease.Now;
            Message[] sent = [new("0/a#9.0001", target, "A", Sender: "0/a", Due: due), new("0/a#10.0000", target, "B", Sender: "0/a", Due: due)];
            var promotion = Make.Turn("0/a", Make.Row("0/a", 10), sent: sent);
            var result = await c.Lands(() => c.Commit(lease, 0, [promotion]));
            await SentInOrder(c, sent, result);
        }),
        new("commit: seqs of one commit follow the order sent, whatever the ids", Level.Reference, async c =>
        {
            var lease = await c.Take(0);
            var sent = new[] { "z", "b", "y", "a", "x", "c", "w", "d", "v", "e", "u", "f" }.Select(id => Make.M(id, 1, target: "b")).ToList();
            var result = await c.Lands(() => c.Commit(lease, 0, [Make.New("0/a", sent)]));
            await SentInOrder(c, sent, result);
        }),
        new("order: a later send from the same sender has a larger key, across a takeover by another node", Level.Required, async c =>
        {
            var a = await c.Take(0, "a", Short);
            await c.Lands(() => c.Commit(a, 0, [Make.New("0/s", [Make.M("0/s#1.0000", 1)])]));
            await Task.Delay(PastShort);
            var b = await c.Take(0, "b");
            await c.Lands(() => c.Commit(b, 0, [Make.Turn("0/s", Make.Row("0/s", 2), expected: 1, sent: [Make.M("0/s#2.0000", 1)])]));
            var rows = (await c.All(1)).ToDictionary(r => r.Message.Id);
            Context.That(rows["0/s#1.0000"].Seq < rows["0/s#2.0000"].Seq, $"the later send has key {rows["0/s#2.0000"].Seq}, the earlier {rows["0/s#1.0000"].Seq}");
        }),
        new("order: outside adds one after another, from different clients, get increasing keys", Level.Required, async c =>
        {
            var clients = new[] { c.S, c.Provided.NewClient(), c.Provided.NewClient() };
            for (var i = 0; i < 12; i++) await clients[i % 3].AddAsync(Make.M($"o{i:D2}", 0));
            var seqs = (await c.All(0)).OrderBy(r => r.Message.Id, StringComparer.Ordinal).Select(r => r.Seq).ToList();
            Context.That(seqs.Zip(seqs.Skip(1)).All(p => p.First < p.Second), $"keys in the order added: {string.Join(" ", seqs)}");
        }),
        new("order: an add after a commit that sent to the same partition, from another client, gets a larger key", Level.Reference, async c =>
        {
            var lease = await c.Take(0);
            await c.Lands(() => c.Commit(lease, 0, [Make.New("0/s", [Make.M("0/s#1.0000", 1)])]));
            await c.Provided.NewClient().AddAsync(Make.M("after", 1));
            var rows = (await c.All(1)).ToDictionary(r => r.Message.Id);
            Context.That(rows["0/s#1.0000"].Seq < rows["after"].Seq, $"the add has key {rows["after"].Seq}, the commit's send {rows["0/s#1.0000"].Seq}");
        }),

        // ---- concurrency of the fence --------------------------------------------------------------------------------
        new("fence: of many concurrent commits at one position, exactly one lands", Level.Required, async c =>
        {
            for (var round = 0; round < 5; round++)
            {
                var lease = await c.Take(0);
                var outcomes = await Task.WhenAll(Enumerable.Range(0, 12).Select(i => Task.Run(async () =>
                {
                    for (var attempt = 0; ; attempt++)
                        try { return (await c.Commit(lease, 0, [Make.New($"0/r{round}-{i}")])).Landed; }
                        catch (StoreException e) when (e.Failure == Failure.Transient && attempt < 50) { await Task.Delay(Random.Shared.Next(5)); }
                })));
                Context.Equal(1, outcomes.Count(o => o), $"commits that landed at position {lease.Position}");
                var journal = await c.S.ReadJournalAsync(0, lease.Position, 100);
                Context.Equal(1, journal.Count, $"journal rows after position {lease.Position}");
                var rows = await c.S.LoadAsync(Enumerable.Range(0, 12).Select(i => $"0/r{round}-{i}").ToArray());
                Context.Equal(journal[0].Instance, rows.Single().Id, "the one instance written");
            }
        }),
        new("fence: a take beside a commit in flight reads the true position", Level.Required, async c =>
        {
            var lease = await c.Take(0);
            for (var round = 0; round < 20; round++)
            {
                var commit = Task.Run(async () =>
                {
                    try { return (await c.Commit(lease, 0, [Make.New($"0/r{round}")])).Landed; }
                    catch (StoreException e) when (e.Failure == Failure.Transient) { return false; }
                });
                var taken = await c.TakeRetrying(0, "a");
                var landed = await commit;
                var journal = await c.S.ReadJournalAsync(0, 0, 1000);
                Context.Equal((long)journal.Count, taken.Position, $"round {round}: the commit {(landed ? "landed" : "did not land")}; position read by the take against journal rows");
                c.Notes.Add(landed ? "commit first" : "take first");
                lease = taken;
            }
        }),

        // ---- poll ------------------------------------------------------------------------------------------------------
        new("poll: seq order and the limit", Level.Required, async c =>
        {
            for (var i = 0; i < 5; i++) await c.S.AddAsync(Make.M($"p{4 - i}", 0));
            var three = (await c.S.PollAsync(0, 1, TimeSpan.Zero, 3)).Messages;
            Context.Equal("p4,p3,p2", string.Join(",", three.Select(m => m.Message.Id)), "a poll with limit 3");
            var all = (await c.S.PollAsync(0, 1, TimeSpan.Zero, 10)).Messages;
            Context.Equal(5, all.Count, "a poll with limit 10");
            Context.That(all.Zip(all.Skip(1)).All(p => p.First.Seq < p.Second.Seq), "rows are not in seq order");
        }),
        new("poll: due within the horizon", Level.Required, async c =>
        {
            var now = await c.Now();
            await c.S.AddAsync(Make.M("past", 0, due: now - 1_000));
            await c.S.AddAsync(Make.M("soon", 0, due: now + 5_000));
            await c.S.AddAsync(Make.M("far", 0, due: now + 600_000));
            await c.S.AddAsync(Make.M("none", 0));
            string Ids(Polled p) => string.Join(",", p.Messages.Select(m => m.Message.Id).Order(StringComparer.Ordinal));
            Context.Equal("none,past", Ids(await c.S.PollAsync(0, 1, TimeSpan.Zero, 10)), "horizon 0");
            Context.Equal("none,past,soon", Ids(await c.S.PollAsync(0, 1, TimeSpan.FromSeconds(60), 10)), "horizon 60 s");
            Context.Equal("far,none,past,soon", Ids(await c.S.PollAsync(0, 1, TimeSpan.FromHours(1), 10)), "horizon 1 h");
            Context.Equal(now + 5_000, (await c.Row(0, "soon"))!.Message.Due, "due as stored");
            Context.Equal((long?)null, (await c.Row(0, "none"))!.Message.Due, "due of a message due at once");
        }),
        new("poll: only seen < epoch, never done, only its partition, and the store's time when empty", Level.Required, async c =>
        {
            await c.S.AddAsync(Make.M("mine", 0));
            await c.S.AddAsync(Make.M("other", 1));
            var lease = await c.Take(0);
            await c.Lands(() => c.Commit(lease, 0, [], seen: ["mine"]));
            var polled = await c.S.PollAsync(0, lease.Epoch, TimeSpan.Zero, 10);
            Context.Equal(0, polled.Messages.Count, "rows polled at the epoch they were seen at");
            Context.That(Math.Abs(polled.Now - lease.Now) < 5_000, $"an empty poll's time {polled.Now} is far from the take's {lease.Now}");
            Context.Equal("mine", (await c.S.PollAsync(0, lease.Epoch + 1, TimeSpan.Zero, 10)).Messages.Single().Message.Id, "a poll at the next epoch");
            Context.Equal("other", (await c.S.PollAsync(1, 1, TimeSpan.Zero, 10)).Messages.Single().Message.Id, "partition 1");
        }),
        new("poll: the store's time moves on", Level.Required, async c =>
        {
            var first = await c.Now();
            await Task.Delay(250);
            var second = await c.Now();
            Context.That(second - first is >= 150 and < 5_000, $"250 ms of waiting moved the store's time by {second - first} ms");
        }),

        // ---- add, load ---------------------------------------------------------------------------------------------
        new("add: create-only, and every field comes back", Level.Required, async c =>
        {
            var now = await c.Now();
            var message = new Message("full", InstanceRef.In(0, "t"), "kind", "{\"a\":1}", "1/sender", new StartSpec("model", "def", "{\"in\":2}", "0/parent", true, History.State), now + 1_000, now + 60_000, "node-b|request-7");
            Context.That(await c.S.AddAsync(message), "the first add");
            Context.That(!await c.S.AddAsync(message with { Payload = "changed" }), "a second add with the same id");
            var row = (await c.Row(0, "full"))!;
            Context.Equal(message, row.Message, "the message as polled");
            Context.Equal((0L, 0, 0L), (row.Seen, row.Attempts, row.Trial), "seen, attempts, trial of a new row");
        }),
        new("load: rows by id, every field, missing ids skipped", Level.Required, async c =>
        {
            var lease = await c.Take(0);
            var faulted = new InstanceRow("0/f", "model", "def", InstanceStatus.Faulted, "{\"s\":[1,2]}", 1, "0/p", "it broke", "[\"k1\"]");
            await c.Lands(() => c.Commit(lease, 0, [Make.Turn("0/f", faulted), Make.New("0/g")]));
            var rows = (await c.S.LoadAsync(["0/f", "0/g", "0/missing"])).OrderBy(r => r.Id, StringComparer.Ordinal).ToList();
            Context.Equal(2, rows.Count, "rows loaded");
            Context.Equal(faulted, rows[0], "the faulted row");
            Context.Equal(Make.Row("0/g", 1), rows[1], "the plain row");
            Context.Equal(0, (await c.S.LoadAsync([])).Count, "rows loaded for no ids");
        }),

        // ---- events and subscriptions --------------------------------------------------------------------------------
        new("subscriptions: added and removed by commits, found by key", Level.Required, async c =>
        {
            var lease = await c.Take(0);
            SubscriptionRow s1 = new("k1", "0/a", "w"), s2 = new("k1", "0/b", "w"), s3 = new("k2", "0/a", "w");
            await c.Lands(() => c.Commit(lease, 0, [Make.Turn("0/a", Make.Row("0/a", 1), subscribed: [s1, s3]), Make.Turn("0/b", Make.Row("0/b", 1), subscribed: [s2])]));
            Context.Equal("0/a,0/b", string.Join(",", (await c.S.FindSubscriptionsAsync("k1")).Select(s => s.Instance).Order(StringComparer.Ordinal)), "subscriptions of k1");
            await c.Lands(() => c.Commit(0, lease.Epoch, 2, [Make.Turn("0/a", Make.Row("0/a", 2), expected: 1, unsubscribed: [s1])]));
            Context.Equal(s2, (await c.S.FindSubscriptionsAsync("k1")).Single(), "k1 after unsubscribing 0/a");
            Context.Equal(s3, (await c.S.FindSubscriptionsAsync("k2")).Single(), "k2");
            Context.Equal(0, (await c.S.FindSubscriptionsAsync("k3")).Count, "a key nobody waits for");
        }),
        // FINDINGS 25.2 (M6): required since round 4; they were reference cases where the contract was silent.
        new("subscriptions: subscribing twice keeps one", Level.Required, async c =>
        {
            var lease = await c.Take(0);
            SubscriptionRow s = new("k", "0/a", "w");
            await c.Lands(() => c.Commit(lease, 0, [Make.Turn("0/a", Make.Row("0/a", 1), subscribed: [s])]));
            await c.Lands(() => c.Commit(0, lease.Epoch, 1, [Make.Turn("0/a", Make.Row("0/a", 2), expected: 1, subscribed: [s])]));
            Context.Equal(1, (await c.S.FindSubscriptionsAsync("k")).Count, "subscriptions after subscribing twice");
        }),
        new("subscriptions: unsubscribing what is not there changes nothing", Level.Required, async c =>
        {
            var lease = await c.Take(0);
            await c.Lands(() => c.Commit(lease, 0, [Make.Turn("0/a", Make.Row("0/a", 1), unsubscribed: [new("k", "0/a", "w")])]));
        }),
        new("subscriptions: a commit that names a wait twice, or subscribes and unsubscribes it, lands once", Level.Required, async c =>
        {
            var lease = await c.Take(0);
            SubscriptionRow s = new("k", "0/a", "w"), t = new("k", "0/a", "v");
            await c.Lands(() => c.Commit(lease, 0, [Make.Turn("0/a", Make.Row("0/a", 1), subscribed: [s, s, t], unsubscribed: [t])]));
            Context.Equal(s, (await c.S.FindSubscriptionsAsync("k")).Single(), "the wait named twice, once; the one also unsubscribed, gone");
            await c.Lands(() => c.Commit(0, lease.Epoch, 1, [Make.Turn("0/a", Make.Row("0/a", 2), expected: 1, subscribed: [s], unsubscribed: [t, t])]));
            Context.Equal(s, (await c.S.FindSubscriptionsAsync("k")).Single(), "after subscribing it again and unsubscribing what is gone");
        }),
        new("events: publish is create-only, find honours keep_until", Level.Required, async c =>
        {
            var now = await c.Now();
            await c.S.PublishAsync(new EventRow("k1", "e1", "{\"p\":1}", now + 60_000));
            await c.S.PublishAsync(new EventRow("k1", "e1", "changed", now + 60_000));
            await c.S.PublishAsync(new EventRow("k1", "e2", null, now + 60_000));
            await c.S.PublishAsync(new EventRow("k2", "e3", null, now - 1));
            var found = (await c.S.FindEventsAsync(["k1", "k2", "k3"])).OrderBy(e => e.Id, StringComparer.Ordinal).ToList();
            Context.Equal("e1,e2", string.Join(",", found.Select(e => e.Id)), "events found");
            Context.Equal(new EventRow("k1", "e1", "{\"p\":1}", now + 60_000), found[0], "the first event as published");
            Context.Equal(0, (await c.S.FindEventsAsync([])).Count, "events for no keys");
        }),
        new("events: the publisher's delivery and the subscriber's are one message", Level.Required, async c =>
        {
            var lease = await c.Take(0);
            var wait = new SubscriptionRow("k", "0/w", "w");
            await c.Lands(() => c.Commit(lease, 0, [Make.Turn("0/w", Make.Row("0/w", 1), subscribed: [wait])]));
            var e = new EventRow("k", "e1", "p", await c.Now() + 60_000);
            await Events.PublishAsync(c.S, e);
            var match = Events.Route(e, wait);
            Context.That(!await c.S.AddEventAsync(match), "the subscriber's delivery was added beside the publisher's");
            var stored = (await c.Row(0, match.Message.Id))!.Message;
            Context.Equal(match.Message, stored.WithInboxScope(-2, stored.EventMatch), "the delivered message and exact match");
            Context.That(await c.S.AddAsync(match.Message), "ordinary ingress must retain its own wire ID domain");
            Context.That(!await c.S.AddAsync(match.Message), "ordinary replay must still deduplicate");
            Context.Equal(2, (await c.All(0)).Count(m => m.Message.Id == match.Message.Id), "exactly one event match and one outside envelope");
        }),

        new("events: concurrent distinct matches retain the exact event and wait under an aliased wire ID", Level.Required, async c =>
        {
            var lease = await c.Take(0);
            var now = await c.Now();
            var pairs = new[]
            {
                ("ka", "e", "0/a", "b:c"),
                ("ka", "e", "0/a:b", "c"),
                ("kb", "e", "0/a", "b:c"),
                ("kc", "e", "0/a", "b:c"),
                ("ka", "e:0/a", "0/x", "w:0/x:q"),
            };
            var routes = pairs.Select(p => Events.Route(new(p.Item1, p.Item2, "p", now + 60_000), new(p.Item1, p.Item3, p.Item4))).ToArray();
            var last = Events.Route(new("ka", "e:0/a:0/x:w", "p", now + 60_000), new("ka", "0/x", "q"));
            routes = [..routes, last];
            var added = await Task.WhenAll(routes.Concat(routes).Select(match => c.S.AddEventAsync(match).AsTask()));
            Context.Equal(routes.Length, added.Count(x => x), "one insert per full tuple, including concurrent replays");
            var rows = (await c.All(0)).Select(r => r.Message).ToList();
            Context.Equal(routes.Length, rows.Count, "all event matches are present");
            foreach (var match in routes)
            {
                var wanted = EventMatch.Decode(match.Message.EventMatch!);
                var actual = rows.Single(r => r.EventMatch == match.Message.EventMatch);
                Context.Equal((wanted.Event, wanted.Wait), Events.Delivered(actual)!.Value, "an ambiguous wire is decoded by its persisted match");
                Context.Equal(match.Message.Id, actual.Id, "unchanged wire representation");
            }
            var identities = rows.Select(row => row.InboxKey).ToArray();
            await c.Lands(() => c.Commit(lease, 0, [], seen: identities));
            Context.That((await c.All(0)).All(row => row.Seen == lease.Epoch), "every exact match is marked even when its physical slot overlaps a private namespace");
            await c.Lands(() => c.Commit(0, lease.Epoch, 0, [Make.Turn("0/a", consumed: [rows[0].InboxKey])]));
            Context.Equal(routes.Length - 1, (await c.All(0)).Count, "consume only the selected tuple");
            var deleted = rows[0];
            Context.That(await c.S.AddEventAsync(routes.Single(r => r.Message.EventMatch == deleted.EventMatch)), "consumed delivery can be rematched");
            if (c.Provided.LargeEventKey)
            {
                var random = new Random(4229);
                string Wide(int bytes) => Convert.ToBase64String(Enumerable.Range(0, bytes).Select(_ => (byte)random.Next(256)).ToArray());
                var key = Wide(950);
                var e = new EventRow(key, Wide(800), null, now + 60_000);
                var wait = new SubscriptionRow(key, "0/w", Wide(800));
                await c.Lands(() => c.Commit(0, lease.Epoch, 1, [Make.Turn("0/w", Make.Row("0/w", 1), subscribed: [wait])]));
                await Events.PublishAsync(c.S, e);
                var routed = Events.Route(e, wait);
                Context.That((await c.All(0)).Any(m => m.Message.EventMatch == routed.Message.EventMatch) && !await c.S.AddEventAsync(routed),
                    "admissible event, subscription and wire inputs exceed a combined B-tree key and still route once");
            }
            if (c.Provided.LargestInboxId is { } max)
            {
                // Use full Unicode characters; the existing input limits are measured in UTF-16 units on SQL Server
                // and Unicode scalar values on MySQL. The wire prefix and subscription consume nine ASCII characters.
                var units = max.EnumerateRunes().Count();
                var suffix = string.Concat(Enumerable.Repeat(max.EndsWith("🌐", StringComparison.Ordinal) ? "🌐" : "界", units - 9));
                var key = string.Concat(Enumerable.Repeat("k", 60));
                var large = Events.Route(new(key, suffix, null, now + 60_000), new(key, "0/a", "w"));
                Context.Equal(units, large.Message.Id.EnumerateRunes().Count(), "full wire ID test setup");
                Context.That(await c.S.AddEventAsync(large) && !await c.S.AddEventAsync(large), "maximum wire ID event did not deduplicate");
                var got = (await c.All(0)).Single(m => m.Message.EventMatch == large.Message.EventMatch);
                Context.Equal(large.Message.Id, got.Message.Id, "maximum event ID round trip");
                var before = (await c.All(0)).Count;
                var longer = Events.Route(new(key, suffix + "x", null, now + 60_000), new(key, "0/a", "w"));
                foreach (var add in new Func<Task>[] { async () => await c.S.AddEventAsync(longer), async () => await c.S.AddAsync(new Message(max + "x", new("0/a"), "k")) })
                {
                    var refused = false;
                    try { await add(); } catch (Exception) { refused = true; }
                    Context.That(refused && (await c.All(0)).Count == before, "a longer ID is refused, not cut");
                }
            }
        }),

        new("events: one match is stored once while another match of its wire is consumed", Level.Required, async c =>
        {
            var lease = await c.Take(0);
            var until = await c.Now() + 600_000;
            // A database server needs about two seconds for all rounds. SQLite has one writer at a time, and the waiting
            // ones sleep before they retry, which alone comes close to the runner's limit of a minute.
            var watch = Stopwatch.StartNew();
            for (var round = 0; round < 150 && watch.Elapsed < TimeSpan.FromSeconds(20); round++)
            {
                // Different matches with one wire ID, as in the test above.
                var other = Events.Route(new("a" + round, "e", "p", until), new("a" + round, "0/a", "b:c"));
                var same = Events.Route(new("b" + round, "e", "p", until), new("b" + round, "0/a", "b:c"));
                Context.Equal(other.Message.Id, same.Message.Id, "one wire ID");
                await c.S.AddEventAsync(same);
                var alone = (await c.All(0)).Single().Message.InboxKey;
                await c.Lands(() => round == 0 ? c.Commit(lease, 0, [Make.Turn("0/a", consumed: [alone], journal: null)])
                    : c.Commit(0, lease.Epoch, 0, [Make.Turn("0/a", consumed: [alone], journal: null)]));
                await c.S.AddEventAsync(other);
                var consumed = (await c.All(0)).Single().Message.InboxKey;
                var adds = Enumerable.Range(0, 4).Select(i => Task.Run(async () =>
                {
                    await Task.Delay(TimeSpan.FromMicroseconds(300 * i));
                    return (bool)await c.S.AddEventAsync(same);
                })).ToList();
                await c.Lands(() => c.Commit(0, lease.Epoch, 0, [Make.Turn("0/a", consumed: [consumed], journal: null)]));
                var added = await Task.WhenAll(adds);
                var rows = (await c.All(0)).Select(row => row.Message).ToList();
                Context.Equal("1 added, 1 stored", $"{added.Count(x => x)} added, {rows.Count} stored", "round " + round);
                // The key of a match may not depend on its neighbours, or two inserts could store it under two keys.
                // The in-memory store numbers them under its one lock instead.
                if (c.S is not InMemoryStore) Context.Equal(alone, rows[0].InboxKey, "the key of a match");
                Context.That(!await c.S.AddEventAsync(same), "a replay finds the stored match");
                await c.Lands(() => c.Commit(0, lease.Epoch, 0, [Make.Turn("0/a", consumed: [rows[0].InboxKey], journal: null)]));
            }
        }),

        new("events: a stale exact match cannot mutate a replacement even under case-insensitive storage", Level.Required, async c =>
        {
            var lease = await c.Take(0);
            var until = await c.Now() + 60_000;
            EventDelivery For(string key) => Events.Route(new(key, "e", null, until), new(key, "0/a", "w"));
            await c.S.AddEventAsync(For("one"));
            var stale = (await c.All(0)).Single().Message.InboxKey;
            await c.Lands(() => c.Commit(lease, 0, [Make.Turn("0/a", consumed: [stale], journal: null)]));
            await c.S.AddEventAsync(For("ONE"));
            var replacement = (await c.All(0)).Single();
            var mixed = Make.Turn("0/sibling", Make.Row("0/sibling", 1), sent: [Make.M("other-send", 0)]);
            foreach (var staleTurn in new[] { Make.Turn("0/a", consumed: [stale]), Make.Turn("0/a", done: [stale]), Make.Turn("0/a", held: [stale]) })
            {
                await c.Refused(() => c.Commit(lease, 0, [mixed, staleTurn]));
                var cold = c.Provided.NewClient();
                var inbox = (await cold.PollAsync(0, long.MaxValue, TimeSpan.FromDays(1), 100)).Messages;
                Context.Equal(replacement, inbox.Single(), "cold client loaded the exact replacement and no sibling send");
                Context.Equal(0, (await cold.LoadAsync(["0/sibling"])).Count, "failed mixed batch rolled back sibling row");
                Context.Equal(0, (await cold.ReadJournalAsync(0, 0, 100)).Count, "failed mixed batch rolled back sibling journal");
            }
            // Providers may ignore a mark of a missing row. Neither a no-op nor a count failure may mark its replacement.
            foreach (var trial in new[] { false, true })
            {
                try { await c.Commit(lease, 0, [], seen: trial ? [] : [stale], trial: trial ? [stale] : []); }
                catch (StoreException) { }
                Context.Equal(replacement, (await c.All(0)).Single(), "stale mark did not alter a replacement");
            }
            Context.Equal(replacement, (await c.All(0)).Single(), "all five stale operations left the replacement untouched");
        }),

        new("events: published and caught-up matches use the provider's canonical stored rows", Level.Required, async c =>
        {
            var now = await c.Now();
            var spec = new StartSpec("probe", "initial");
            var start = new SubscriptionRow("CaseKey", "", "Wait", spec);
            if (!c.S.CreationIdentityAvailable)
            {
                var unsupported = start with { Start = spec with { Parent = "0/parent", ParentCreation = 2 } };
                try { await Events.SubscribeAsync(c.S, unsupported, 1); throw new ConformanceException("Start registration accepted an unsupported parent creation."); }
                catch (StoreException e) when (e.Failure == Failure.Definite) { }
                var lease = await c.Take(0);
                await c.Refused(() => c.Commit(lease, 0, [Make.Turn("0/guard", Make.Row("0/guard", 1), subscribed: [unsupported])]), "batch with unsupported parent creation");
                Context.That((await c.S.FindSubscriptionsAsync(start.Key)).Count == 0 && (await c.S.LoadAsync(["0/guard"])).Count == 0,
                    "refusing an unsupported registration left a wait or partial row");
            }
            var upperWait = c.Provided.CaseEquivalentTopic ? "WAIT" : start.Wait;
            var alternate = c.Provided.CaseEquivalentTopic ? "casekey" : start.Key;
            var first = new EventRow(alternate, "FirstId", "original", now + 60_000);
            await Events.SubscribeAsync(c.S, start, 1);
            await Events.PublishAsync(c.S, first);
            var alternateId = c.Provided.CaseEquivalentTopic ? "FIRSTID" : first.Id;
            await Events.PublishAsync(c.S, first with { Key = start.Key, Id = alternateId, Payload = "supplied-on-retry" });
            var wanted = start with { Key = alternate, Wait = upperWait };
            var many = Enumerable.Range(0, 1000).Select(i => new SubscriptionRow("absent", "", "w" + i)).Append(wanted).ToArray();
            var stale = wanted with { Creation = 1 };
            Context.Equal(0, (await c.S.KeptMatchesAsync([stale])).Count, "qualified stale ticket retargeted a generation-zero subscription");
            var recovered = (await c.S.KeptMatchesAsync([.. many, stale])).Single();
            var published = (await c.S.PublishedMatchesAsync(first with { Key = start.Key, Id = alternateId })).Single();
            Context.Equal(first, published.Event, "publish uses the exact stored event after a caller retries with another spelling");
            Context.Equal(start, published.Wait, "publish uses the exact registered wait");
            Context.Equal(published.Delivery().Message, recovered.Delivery().Message, "publish and catch-up build the same complete delivery");
            if (published.Event.Key != published.Wait.Key)
            {
                RefusesCopiedPair(published with { Event = published.Event with { } });
                RefusesCopiedPair(published with { Wait = published.Wait with { } });
                RefusesCopiedPair(new EventRoute(published.Event, published.Wait));

                static void RefusesCopiedPair(EventRoute route)
                {
                    try { _ = route.Delivery(); }
                    catch (ArgumentException) { return; }
                    throw new ConformanceException("The store's key comparison applies only to the exact rows returned by its join.");
                }
            }
            Context.Equal(start, recovered.Wait, "the originally registered spelling, wait, and spec");
            Context.Equal(first, recovered.Event, "the originally published event and payload");
            await Events.CatchUpAsync(c.S, wanted, 1);
            var routed = (await c.All(0)).Single().Message;
            Context.Equal(first.Payload, routed.Payload, "retry did not replace the original payload");
            Context.Equal(recovered.Delivery().Message.EventMatch, routed.EventMatch, "both sides used the stored tuple");
            if (c.Provided.ProbeUnpairedTopicUnits)
            {
                var opaque = new SubscriptionRow("opaque-\ud801", "0/kept", "w-\ud800");
                await c.S.SubscribeAsync(opaque);
                await c.S.PublishAsync(new(opaque.Key, "kept", null, now + 60_000));
                var canonical = (await c.S.PublishedMatchesAsync(new(opaque.Key, "kept", null, now + 60_000))).Single();
                var recoveredOpaque = (await c.S.KeptMatchesAsync([opaque])).Single();
                Context.Equal(canonical, recoveredOpaque, "kept lookup must match the ordinary publisher's exact canonical row");
                if (c.S is InMemoryStore) Context.Equal(opaque, canonical.Wait, "memory preserves isolated UTF-16 units");
            }
        }),

        new("events: a retained start receipt pins its generated actor across deletion and replay", Level.Required, async c =>
        {
            var lease = await c.Take(0);
            var until = await c.Now() + 60_000;
            var e = new EventRow("alpha", "same", "payload", until);
            var a = Events.Route(e, new("alpha", "", "wait", new("probe", "alpha")));
            var b = Events.Route(e with { Key = "beta" }, new("beta", "", "wait", new("probe", "beta")));
            var receiptA = await c.S.AddEventAsync(a);
            var receiptB = await c.S.AddEventAsync(b);
            Context.That(receiptA.Added && receiptB.Added && receiptA.Target != receiptB.Target &&
                receiptA.Target.EventStartAddress && receiptB.Target.EventStartAddress, "distinct starts with the same logical wire");
            Context.That(CreationProtocol.IsPhysicalAddress(receiptA.Target.Id) && CreationProtocol.IsPhysicalAddress(receiptB.Target.Id), "generated addresses");
            var inbox = (await c.All(0)).Select(m => m.Message).ToList();
            var first = inbox.Single(m => m.Target == receiptA.Target);
            var second = inbox.Single(m => m.Target == receiptB.Target);
            await c.Lands(() => c.Commit(lease, 0, [Make.Turn(first.Target.Id, Make.Row(first.Target.Id, 1), done: [first.InboxKey]),
                Make.Turn(second.Target.Id, Make.Row(second.Target.Id, 1), done: [second.InboxKey])]));
            await c.Lands(() => c.Commit(0, lease.Epoch, 2, [new(first.Target.Id, null, 1, [], [], [], [], [], "[]", Delete:true)]));
            var cold = c.Provided.NewClient();
            var replay = await cold.AddEventAsync(a);
            Context.That(!replay.Added && replay.Target == receiptA.Target && (await cold.LoadAsync([first.Target.Id])).Count == 0,
                "within the window a replay returns the original deleted address without restarting it");
            var another = await cold.AddEventAsync(Events.Route(e with { Id = "next" }, new("alpha", "", "wait", new("probe", "next"))));
            Context.That(another.Added && another.Target != first.Target && another.Target != second.Target, "a new match minted a new address");
            var ordinary = new Message("supplied", new("0/on:same:wait"), "start", Start: new("probe","named"));
            Context.That(await cold.AddAsync(ordinary) && !await cold.AddAsync(ordinary), "the original numeric address is still admissible");
        }),

        // ---- journal and sweep ---------------------------------------------------------------------------------------
        new("journal: rows at positions n+1..n+k, read after a position", Level.Required, async c =>
        {
            var lease = await c.Take(0);
            await c.Lands(() => c.Commit(lease, 0, [Make.New("0/a"), Make.Turn("0/b", Make.Row("0/b", 1), journal: null), Make.Turn("0/c", null, journal: "[\"dropped\"]"), Make.New("0/d")]));
            var rows = await c.S.ReadJournalAsync(0, 0, 10);
            Context.Equal("1:0/a:1,2:0/c:0,3:0/d:1", string.Join(",", rows.Select(r => $"{r.Position}:{r.Instance}:{r.Revision}")), "journal rows");
            Context.Equal("2", string.Join(",", (await c.S.ReadJournalAsync(0, 1, 1)).Select(r => r.Position)), "one row after position 1");
            Context.Equal(0, (await c.S.ReadJournalAsync(1, 0, 10)).Count, "journal rows of partition 1");
            await c.Lands(() => c.Commit(0, lease.Epoch, 3, []), "a commit at position 3");
        }),
        new("sweep: deletes done commands and events whose window passed, nothing else", Level.Required, async c =>
        {
            var now = await c.Now();
            await c.S.AddAsync(Make.M("old-done", 0, keep: now + 300));
            await c.S.AddAsync(Make.M("old-open", 0, keep: now + 300));
            await c.S.AddAsync(Make.M("new-done", 0, keep: now + 600_000));
            await c.S.AddAsync(Make.M("plain", 0));
            await c.S.PublishAsync(new EventRow("k", "old", null, now + 300));
            await c.S.PublishAsync(new EventRow("k", "new", null, now + 600_000));
            var lease = await c.Take(0);
            await c.Lands(() => c.Commit(lease, 0, [Make.Turn("0/a", Make.Row("0/a", 1), done: ["old-done", "new-done"])]));
            await Task.Delay(PastShort);
            Context.Equal(2, await c.S.SweepAsync(), "rows swept");
            Context.Equal("old-open,plain", string.Join(",", (await c.All(0)).Select(m => m.Message.Id).Order(StringComparer.Ordinal)), "rows left");
            Context.That(await c.S.AddAsync(Make.M("old-done", 0)), "a swept command's id could not be added again");
            Context.That(!await c.S.AddAsync(Make.M("new-done", 0)), "a command inside its window was swept");
            Context.Equal("new", (await c.S.FindEventsAsync(["k"])).Single().Id, "events left");
        }),

        // ---- the three failure kinds ---------------------------------------------------------------------------------
        new("failure: a row the store refuses is definite, and the partition goes on", Level.Required, async c =>
        {
            var lease = await c.Take(0);
            if (c.Provided.Refused(Make.Row("0/bad", 1)) is not { } bad) throw new SkipException("the provider cannot make a row its store refuses");
            try
            {
                await c.Commit(lease, 0, [Make.Turn("0/bad", bad)]);
                throw new ConformanceException("the refused row was not refused");
            }
            catch (StoreException e) { Context.Equal(Failure.Definite, e.Failure, "failure of a refused row"); }
            await c.Lands(() => c.Commit(lease, 0, [Make.New("0/good")]), "the next commit at the same position");
        }),
        new("failure: a commit beside another writer of the partition record waits or is transient, never anything else", Level.Required, async c =>
        {
            var lease = await c.Take(0);
            var hold = await c.Provided.HoldPartitionAsync(0);
            if (hold is null) throw new SkipException("the provider cannot hold the partition record");
            var turn = new CommitBatch(0, lease.Epoch, lease.Position, Context.Long, false, [Make.New("0/a")], [], []);
            var attempt = ClassifyAttemptAsync();
            var observation = ObserveAndReleaseAsync();
            await Task.WhenAll(attempt, observation);
            var (waited, completedWhileHeld) = await observation;
            if (await attempt is { } result)
            {
                Context.That(!completedWhileHeld, $"beside a held partition record the commit completed before release, landed: {result.Landed}");
                Context.That(result.Landed, "the commit did not land after release");
                c.Notes.Add(waited ? "engine observed a lock wait" : "in flight at release");
            }
            else
            {
                if (waited) c.Notes.Add("engine observed a lock wait");
                c.Notes.Add(completedWhileHeld ? "transient while held" : "transient in flight at release");
                await c.Lands(() => c.Commit(lease, 0, [Make.New("0/a")]), "the commit tried again after the other writer let go");
            }

            async Task<Committed?> ClassifyAttemptAsync()
            {
                try { return await c.Provided.StartPartitionContenderAsync(turn); }
                catch (StoreException error) when (error.Failure == Failure.Transient) { return null; }
            }

            async Task<(bool Waited, bool CompletedWhileHeld)> ObserveAndReleaseAsync()
            {
                try
                {
                    var blocked = await c.Provided.ObservePartitionContentionAsync(attempt);
                    return (blocked, attempt.IsCompleted);
                }
                finally
                {
                    await hold.DisposeAsync();
                }
            }
            Context.Equal(1, (await c.S.ReadJournalAsync(0, 0, 10)).Count, "journal rows");
        }),
        new("failure: after an unknown outcome a take by the owner reads the true position", Level.Required, async c =>
        {
            var lease = await c.Take(0);
            for (var round = 0; round < 10; round++)
            {
                using var cancel = new CancellationTokenSource();
                var commit = c.S.CommitAsync(new CommitBatch(0, lease.Epoch, lease.Position, Context.Long, false, [Make.New($"0/u{round}")], [], []), cancel.Token).AsTask();
                cancel.CancelAfter(round);
                string how;
                try { how = (await commit).Landed ? "landed" : "not landed"; }
                catch (Exception e) { how = e is StoreException s ? s.Failure.ToString() : "unknown"; }
                lease = await c.TakeRetrying(0, "a");
                var journal = await c.S.ReadJournalAsync(0, 0, 100);
                Context.Equal((long)journal.Count, lease.Position, $"round {round} ({how}): journal rows against the position");
                Context.Equal(journal.Count, (await c.S.LoadAsync(Enumerable.Range(0, round + 1).Select(i => $"0/u{i}").ToArray())).Count, $"round {round}: rows against journal rows");
                c.Notes.Add(how);
            }
        }),

        // ---- round 3's operations (merge) ------------------------------------------------------------------------------
        new("load: the kernel's columns of round 3 come back (history, suspended, children, state version)", Level.Required, async c =>
        {
            var lease = await c.Take(0);
            var row = new InstanceRow("0/r", "model", "def", InstanceStatus.Running, "{}", 1, "0/p", null, "[\"k\"]", History.State, Suspended: true, Children: "[\"0/c\",\"1/d\"]", StateVersion: 3);
            var minimal = new InstanceRow("0/m", "model", "def", InstanceStatus.Running, "{}", 1, null, History: History.Minimal);
            await c.Lands(() => c.Commit(lease, 0, [Make.Turn("0/r", row), Make.Turn("0/m", minimal, journal: null)]));
            var rows = (await c.S.LoadAsync(["0/r", "0/m"])).ToDictionary(r => r.Id);
            Context.Equal(row, rows["0/r"], "the row with every column set");
            Context.Equal(minimal, rows["0/m"], "a row at history Minimal");
        }),
        new("heartbeat: the nodes heard from within the window, and the partitions nobody holds", Level.Required, async c =>
        {
            var first = await c.S.HeartbeatAsync("a", Context.Long);
            Context.Equal(1, first.Nodes, "nodes after the first beat");
            Context.Equal("0,1", string.Join(",", first.Free.Order()), "free partitions of a new store");
            Context.That(Math.Abs(first.Now - await c.Now()) < 5_000, $"the beat's time {first.Now} is far from a poll's");
            Context.Equal(2, (await c.S.HeartbeatAsync("b", Context.Long)).Nodes, "nodes after a second node beat");
            Context.Equal(2, (await c.S.HeartbeatAsync("a", Context.Long)).Nodes, "nodes after a node beat again");
            await c.Take(0, "a");
            await c.Take(1, "b", Short);
            Context.Equal("", string.Join(",", (await c.S.HeartbeatAsync("a", Context.Long)).Free), "free partitions while both leases live");
            await Task.Delay(PastShort);
            var late = await c.S.HeartbeatAsync("c", Short);
            Context.Equal(1, late.Nodes, "nodes heard from within a short window, after the others went quiet");
            Context.Equal("1", string.Join(",", late.Free), "free partitions once a lease expired");
            Context.Equal(3, (await c.S.HeartbeatAsync("a", Context.Long)).Nodes, "nodes within a long window");
        }),
        new("subscribe: a start subscription is kept once, and found by key with its spec, beside the waits", Level.Required, async c =>
        {
            var start = new SubscriptionRow("k", "", "on-k", new StartSpec("model", "def", "{\"i\":1}", null, true, History.State));
            await c.S.SubscribeAsync(start);
            await c.S.SubscribeAsync(start);
            Context.Equal(start, (await c.S.FindSubscriptionsAsync("k")).Single(), "the start subscription after two registrations");
            var lease = await c.Take(0);
            var wait = new SubscriptionRow("k", "0/w", "w");
            await c.Lands(() => c.Commit(lease, 0, [Make.Turn("0/w", Make.Row("0/w", 1), subscribed: [wait])]));
            var found = (await c.S.FindSubscriptionsAsync("k")).OrderBy(x => x.Instance, StringComparer.Ordinal).ToList();
            Context.Equal(2, found.Count, "subscriptions of the key");
            Context.Equal(start, found[0], "the start subscription");
            Context.Equal(wait, found[1], "the wait, which has no spec");
        }),
        new("commit: a delete removes the row at its revision and its instance's journal rows, and writes its own", Level.Required, async c =>
        {
            var lease = await c.Take(0);
            await c.Lands(() => c.Commit(lease, 0, [Make.New("0/d"), Make.New("0/o")]));
            await c.Lands(() => c.Commit(0, lease.Epoch, 2, [Make.Turn("0/d", Make.Row("0/d", 2, status: InstanceStatus.Finished), expected: 1)]));
            await c.Lands(() => c.Commit(0, lease.Epoch, 3, [Make.Delete("0/d", 2)]), "the delete");
            Context.Equal(0, (await c.S.LoadAsync(["0/d"])).Count, "rows of the deleted instance");
            Context.Equal(1, (await c.S.LoadAsync(["0/o"])).Count, "rows of the other instance");
            var journal = await c.S.ReadJournalAsync(0, 0, 10);
            Context.Equal("2:0/o:1,4:0/d:-1", string.Join(",", journal.Select(r => $"{r.Position}:{r.Instance}:{r.Revision}")), "journal rows after the delete");
            await c.Lands(() => c.Commit(0, lease.Epoch, 4, [Make.New("0/d")]), "a new instance of the same id at the moved position");
        }),
        Atomic("a delete at the wrong revision", async (c, _) =>
        {
            var taken = await c.Take(0);
            await c.Lands(() => c.Commit(0, taken.Epoch, 0, [Make.New("0/b")]));
            return Make.Delete("0/b", 2);
        }),
        Atomic("a hold of a message that is not there", (_, _) => Task.FromResult(Make.Turn("0/b", Make.Row("0/b", 1), held: ["ghost"]))),
        new("commit: unsubscribing all removes every wait of the instance, and only its", Level.Required, async c =>
        {
            var lease = await c.Take(0);
            SubscriptionRow a1 = new("k1", "0/a", "w1"), a2 = new("k2", "0/a", "w2"), b1 = new("k1", "0/b", "w1");
            await c.Lands(() => c.Commit(lease, 0, [Make.Turn("0/a", Make.Row("0/a", 1), subscribed: [a1, a2]), Make.Turn("0/b", Make.Row("0/b", 1), subscribed: [b1])]));
            await c.Lands(() => c.Commit(0, lease.Epoch, 2, [Make.Turn("0/a", Make.Row("0/a", 2, status: InstanceStatus.Cancelled), expected: 1, unsubscribe: true)]));
            Context.Equal(b1, (await c.S.FindSubscriptionsAsync("k1")).Single(), "k1 after 0/a was ended");
            Context.Equal(0, (await c.S.FindSubscriptionsAsync("k2")).Count, "k2 after 0/a was ended");
        }),
        new("commit: a held message stays, keeps its mark, is no longer on trial, and a death does not count it", Level.Required, async c =>
        {
            await c.S.AddAsync(Make.M("h", 0));
            await c.S.AddAsync(Make.M("t", 0));
            var a = await c.Take(0, "a", Short);
            await c.Lands(() => c.Commit(a, 0, [], trial: ["h", "t"]));
            await c.Lands(() => c.Commit(a, 0, [Make.Turn("0/i", Make.Row("0/i", 1), held: ["h"])]), "the turn that held it");
            var held = (await c.Row(0, "h"))!;
            Context.Equal((a.Epoch, 0L), (held.Seen, held.Trial), "seen and trial of the held message");
            await Task.Delay(PastShort);
            await c.Take(0, "b");
            Context.Equal(0, (await c.Row(0, "h"))!.Attempts, "attempts of the held message after the owner died");
            Context.Equal(1, (await c.Row(0, "t"))!.Attempts, "attempts of the message still on trial");
        }),
        new("projection: both positions, a write that moves only from where it read, and the view rows", Level.Required, async c =>
        {
            var lease = await c.Take(0);
            await c.Lands(() => c.Commit(lease, 0, [Make.New("0/a"), Make.New("0/b")]));
            await c.Lands(() => c.Commit(0, lease.Epoch, 2, [Make.Turn("0/a", Make.Row("0/a", 2), expected: 1)]));
            Context.Equal(new Projection(0, 3), await c.S.ProjectedAsync(0), "projection of partition 0 before a round");
            Context.Equal(new Projection(0, 0), await c.S.ProjectedAsync(1), "projection of partition 1");
            var rows = await c.S.ReadJournalAsync(0, 0, 10);
            Context.That(await c.S.ProjectAsync(0, 0, 3, rows), "the first projection did not move");
            Context.That(!await c.S.ProjectAsync(0, 0, 3, rows), "a second projection from the same position moved");
            Context.Equal(new Projection(3, 3), await c.S.ProjectedAsync(0), "projection after the round");
            var views = (await c.S.ReadViewsAsync(["0/a", "0/b", "0/none"])).OrderBy(v => v.Instance, StringComparer.Ordinal).ToList();
            Context.Equal("0/a:2:2,0/b:1:1", string.Join(",", views.Select(v => $"{v.Instance}:{v.Revision}:{v.Commits}")), "view rows");
            await c.Lands(() => c.Commit(0, lease.Epoch, 3, [Make.Turn("0/a", Make.Row("0/a", 3), expected: 2), Make.Delete("0/b", 1)]));
            var next = await c.S.ReadJournalAsync(0, 3, 10);
            Context.That(await c.S.ProjectAsync(0, 3, 5, next), "the second round did not move");
            views = (await c.S.ReadViewsAsync(["0/a", "0/b"])).ToList();
            Context.Equal("0/a:3:3", string.Join(",", views.Select(v => $"{v.Instance}:{v.Revision}:{v.Commits}")), "view rows after a delete");
            // Recreate at the same store key. The earlier projected revision/count must be replaced.
            await c.Lands(() => c.Commit(0, lease.Epoch, 5, [Make.Delete("0/a", 3)]));
            await c.Lands(() => c.Commit(0, lease.Epoch, 6, [Make.New("0/a")]));
            var fresh = new ViewRow("0/a", 1, 1);
            Context.Equal(fresh, await Viewer.ReadAsync(c.S, 0, "0/a"), "new generation in the unprojected tail");
            await new Projector(c.S, 0).CatchUpAsync();
            Context.Equal(fresh, await Viewer.ReadAsync(c.S, 0, "0/a"), "delete and recreate in one projection page");
            await c.Lands(() => c.Commit(0, lease.Epoch, 7, [Make.Delete("0/a", 1)]));
            await c.Lands(() => c.Commit(0, lease.Epoch, 8, [Make.New("0/a")]));
            var pages = new Projector(c.S, 0, take: 1);
            await pages.RoundAsync();
            Context.Equal(0, (await c.S.ReadViewsAsync(["0/a"])).Count, "delete at page boundary");
            Context.Equal(fresh, await Viewer.ReadAsync(c.S, 0, "0/a"), "new generation after a projected delete");
            await pages.CatchUpAsync();
            Context.Equal(fresh, (await c.S.ReadViewsAsync(["0/a"])).Single(), "recreation on the next page");
            await ProjectionIdentityChecks.RunAsync(c, lease);
        }),
        new("projection: rounds larger than a statement's chunk: 850 views in one, then 600 deletes alone", Level.Required, async c =>
        {
            var lease = await c.Take(0);
            var ids = Enumerable.Range(0, 850).Select(i => $"0/v{i:D3}").ToList();
            // Several creation and deletion commits feed a single large projection page.
            for (var at = 0; at < 850; at += 170)
            {
                var (from, chunk) = (at, ids.Skip(at).Take(170).Select(id => Make.New(id)).ToList());
                await c.Lands(() => c.Commit(0, lease.Epoch, from, chunk));
            }
            Context.That(await c.S.ProjectAsync(0, 0, 850, await c.S.ReadJournalAsync(0, 0, 1000)), "the first round did not move");
            Context.Equal(850, (await c.S.ReadViewsAsync(ids)).Count(v => v is { Revision: 1, Commits: 1 }), "views after a round of 850 new instances");
            for (var at = 0; at < 600; at += 200)
            {
                var (from, chunk) = (850 + at, ids.Skip(at).Take(200).Select(id => Make.Delete(id, 1)).ToList());
                await c.Lands(() => c.Commit(0, lease.Epoch, from, chunk));
            }
            Context.That(await c.S.ProjectAsync(0, 850, 1450, await c.S.ReadJournalAsync(0, 850, 1000)), "the round of deletes did not move");
            var left = await c.S.ReadViewsAsync(ids);
            Context.Equal("250 from 0/v600", $"{left.Count} from {left.Select(v => v.Instance).Order(StringComparer.Ordinal).FirstOrDefault()}", "views after a round of 600 deletes");

            // Delete and recreate all surviving keys within one projection page, across SQLite's upsert chunk.
            var survivors = ids.Skip(600).ToList();
            for (var at = 0; at < survivors.Count; at += 125)
            {
                var chunk = survivors.Skip(at).Take(125).Select(id => Make.Delete(id, 1)).ToList();
                await c.Lands(() => c.Commit(0, lease.Epoch, 1450 + at, chunk));
            }
            // Single-turn recreation commands isolate the projection page from the MySQL batch-write defect recorded in FINDINGS 25.7.
            for (var at = 0; at < survivors.Count; at++)
                await c.Lands(() => c.Commit(0, lease.Epoch, 1700 + at, [Make.New(survivors[at])]));
            var mixed = await c.S.ReadJournalAsync(0, 1450, 1000);
            Context.Equal(250, mixed.Count(r => r.Revision < 0), "durable delete markers in mixed page");
            Context.Equal(250, mixed.Count(r => r.Revision == 1), "durable creations in mixed page");
            Context.That(await c.S.ProjectAsync(0, 1450, 1950, mixed), "mixed delete and recreate round did not move");
            left = await c.S.ReadViewsAsync(ids);
            Context.Equal(250, left.Count, "view count after mixed page");
            Context.Equal(250, left.Count(v => v is { Revision: 1, Commits: 1 }), "fresh view counts across projection chunks");
            Context.That(survivors.SequenceEqual(left.Select(v => v.Instance).Order(StringComparer.Ordinal)), "incorrect keys after mixed page");
        }),
        new("journal: one instance's rows past a position, in order", Level.Required, async c =>
        {
            var lease = await c.Take(0);
            await c.Lands(() => c.Commit(lease, 0, [Make.New("0/a"), Make.New("0/b")]));
            await c.Lands(() => c.Commit(0, lease.Epoch, 2, [Make.Turn("0/a", Make.Row("0/a", 2), expected: 1)]));
            await c.Lands(() => c.Commit(0, lease.Epoch, 3, [Make.Turn("0/a", Make.Row("0/a", 3), expected: 2), Make.Turn("0/b", Make.Row("0/b", 2), expected: 1)]));
            var rows = await c.S.ReadJournalOfAsync(0, "0/a", 1);
            Context.Equal("3:2,4:3", string.Join(",", rows.Select(r => $"{r.Position}:{r.Revision}")), "0/a's rows past position 1");
            Context.Equal(0, (await c.S.ReadJournalOfAsync(0, "0/none", 0)).Count, "rows of an instance that has none");
        }),
        new("viewer: the tail read is current when a round commits between its reads (decision 11)", Level.Required, async c =>
        {
            var lease = await c.Take(0);
            await c.Lands(() => c.Commit(lease, 0, [Make.New("0/a"), Make.New("0/b")]));
            Context.That(await c.S.ProjectAsync(0, 0, 2, await c.S.ReadJournalAsync(0, 0, 10)), "the first round did not move");
            await c.Lands(() => c.Commit(0, lease.Epoch, 2, [Make.Turn("0/a", Make.Row("0/a", 2), expected: 1), Make.Delete("0/b", 1)]));
            await c.Lands(() => c.Commit(0, lease.Epoch, 4, [Make.Turn("0/a", Make.Row("0/a", 3), expected: 2)]));
            var cursor = (await c.S.ProjectedAsync(0)).Position;       // the viewer reads the cursor first
            Context.That(await c.S.ProjectAsync(0, 2, 4, (await c.S.ReadJournalAsync(0, 2, 10)).Where(r => r.Position <= 4).ToList()), "the round between the reads did not move");
            string Show(ViewRow? v) => v is null ? "none" : $"{v.Revision}:{v.Commits}";
            foreach (var (id, expected) in new[] { ("0/a", "3:3"), ("0/b", "none") })
            {
                var view = Viewer.Merge(id, (await c.S.ReadViewsAsync([id])).SingleOrDefault(), await c.S.ReadJournalOfAsync(0, id, cursor));
                Context.Equal(expected, Show(view), $"the tail read of {id}");
            }
            Context.Equal("3:3", Show(await Viewer.ReadAsync(c.S, 0, "0/a")), "a tail read with nothing between its reads");
            await ViewerChecks.DeleteDuringReadAsync(c, lease);
            await ViewerChecks.PartitionAsync(c);
        }),
        new("projector: catch-up requests are coalesced and leave the projection current, past one page (decision 11)", Level.Required, async c =>
        {
            var lease = await c.Take(0);
            await c.Lands(() => c.Commit(lease, 0, Enumerable.Range(0, 250).Select(i => Make.New($"0/p{i:D3}")).ToList()));     // two pages past the round under way
            await ViewerChecks.CatchUpAsync(c);
        }),
        new("projector: a delete between bound and page reads cannot acknowledge a stale view", Level.Required,
            ViewerChecks.DeleteDuringCatchUpAsync),
        new("projection: of many concurrent writes from one position, exactly one moves it", Level.Required, async c =>
        {
            var lease = await c.Take(0);
            await c.Lands(() => c.Commit(lease, 0, [Make.New("0/a")]));
            var rows = await c.S.ReadJournalAsync(0, 0, 10);
            var moved = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(async () =>
            {
                for (var attempt = 0; ; attempt++)
                    try { return await c.S.ProjectAsync(0, 0, 1, rows); }
                    catch (StoreException e) when (e.Failure == Failure.Transient && attempt < 50) { await Task.Delay(Random.Shared.Next(5)); }
            })));
            Context.Equal(1, moved.Count(m => m), "writes that moved the projection");
            Context.Equal(1, (await c.S.ReadViewsAsync(["0/a"])).Single().Commits, "commits counted in the view");
        }),
        new("fence: a stale owner's delete, unsubscribe and hold after its successor's commit answer 'not landed' and write nothing", Level.Required, async c =>
        {
            // ENGINES.md E1, MONGO.md M5, for the writes round 3 added: with the fence in the batch the stale journal row
            // meets the successor's first, and the store must still answer as the fence, not with a key violation.
            await c.S.AddAsync(Make.M("m", 0));
            var old = await c.Take(0);
            var wait = new SubscriptionRow("k", "0/d", "w");
            await c.Lands(() => c.Commit(old, 0, [Make.Turn("0/d", Make.Row("0/d", 1, status: InstanceStatus.Finished), subscribed: [wait])], trial: ["m"]));
            var now = await c.Take(0);
            await c.Lands(() => c.Commit(now, 0, [Make.New("0/x")]), "the successor's commit");
            for (var attempt = 0; ; attempt++)
            {
                try
                {
                    var result = await c.Commit(0, old.Epoch, 1, [Make.Delete("0/d", 1), Make.Turn("0/h", Make.Row("0/h", 1), held: ["m"])]);
                    Context.That(!result.Landed, "the stale owner's commit landed");
                    break;
                }
                catch (StoreException e) when (e.Failure == Failure.Transient && attempt < 20) { await Task.Delay(20); }
                catch (StoreException e) { throw new ConformanceException($"the stale owner's commit answered {e.Failure.ToString().ToLowerInvariant()}, not 'not landed' ({e.Message.Split('\n')[0]})"); }
            }
            Context.Equal(1, (await c.S.LoadAsync(["0/d"])).Count, "the instance the stale owner deleted");
            Context.Equal(wait, (await c.S.FindSubscriptionsAsync("k")).Single(), "the wait the stale owner removed");
            Context.Equal(old.Epoch, (await c.Row(0, "m"))!.Trial, "trial of the message the stale owner held");
            Context.Equal("1:0/d,2:0/x", string.Join(",", (await c.S.ReadJournalAsync(0, 0, 10)).Select(r => $"{r.Position}:{r.Instance}")), "journal rows");
        }),
    ];

    private static Case Atomic(string bad, Func<Context, long, Task<TurnCommit>> arrange) =>
        new($"commit: atomic, refused whole for {bad}", Level.Required, async c =>
        {
            var now = await c.Now();
            await c.S.AddAsync(Make.M("in", 0));
            await c.S.AddAsync(Make.M("cmd", 0, keep: now + 60_000));
            await c.S.AddAsync(Make.M("held", 0));
            await c.S.AddAsync(Make.M("tried", 0));
            var badTurn = await arrange(c, now);
            var lease = await c.Take(0);
            var before = await c.S.ReadJournalAsync(0, 0, 100);
            var good = Make.Turn("0/a", Make.Row("0/a", 1), consumed: ["in"], done: ["cmd"], sent: [Make.M("0/a#1.0000", 1)], subscribed: [new("key", "0/a", "w")]);
            c.Notes.Add(await c.Refused(() => c.Commit(lease, 0, [good, badTurn], seen: ["held"], trial: ["tried"])));
            Context.Equal(0, (await c.S.LoadAsync(["0/a"])).Count, "the good turn's instance row");
            var rows = (await c.All(0)).ToDictionary(r => r.Message.Id);
            Context.That(rows.ContainsKey("in"), "the good turn's consumed message is gone");
            Context.That(rows.ContainsKey("cmd") || badTurn.Done.Contains("cmd"), "the good turn's command is done");
            Context.Equal((0L, 0L), (rows["held"].Seen, rows["held"].Trial), "the seen mark");
            Context.Equal((0L, 0L), (rows["tried"].Seen, rows["tried"].Trial), "the trial mark");
            Context.That(await c.Row(1, "0/a#1.0000") is null, "the good turn's sent message");
            Context.Equal(0, (await c.S.FindSubscriptionsAsync("key")).Count, "the good turn's subscription");
            Context.Equal(before.Count, (await c.S.ReadJournalAsync(0, 0, 100)).Count, "journal rows");
            await c.Lands(() => c.Commit(0, lease.Epoch, before.Count, [Make.New("0/z")]), "a commit at the unchanged position");
        });

    private static async Task NothingWritten(Context c)
    {
        Context.Equal(0, (await c.S.LoadAsync(["0/i"])).Count, "instance rows");
        Context.That(await c.Row(0, "in") is not null, "the consumed message is gone");
        Context.Equal(0L, (await c.Row(0, "held"))!.Seen, "the seen mark");
        Context.That(await c.Row(1, "0/i#1.0000") is null, "the sent message is there");
        Context.Equal(0, (await c.S.FindSubscriptionsAsync("key")).Count, "subscriptions");
        Context.Equal(0, (await c.S.ReadJournalAsync(0, 0, 10)).Count, "journal rows");
    }

    private static async Task SentInOrder(Context c, IReadOnlyList<Message> sent, Committed result)
    {
        Context.Equal(sent.Count, result.Seqs.Count, "seqs returned");
        Context.That(result.Seqs.Zip(result.Seqs.Skip(1)).All(p => p.First < p.Second), "seqs returned are not increasing");
        var polled = (await c.S.PollAsync(1, 1, TimeSpan.Zero, 100)).Messages;
        Context.Equal(string.Join(" ", sent.Select(m => m.Id)), string.Join(" ", polled.Select(m => m.Message.Id)), "polled in seq order");
        Context.Equal(string.Join(" ", result.Seqs), string.Join(" ", polled.Select(m => m.Seq)), "seqs as stored");
    }

    /// <summary>Run every case on a fresh store. Prints one line per case.</summary>
    public static async Task<IReadOnlyList<Outcome>> RunAsync(IStoreProvider provider, StoreSetup? setup = null, Func<Case, bool>? filter = null, TextWriter? output = null)
    {
        output ??= Console.Out;
        var outcomes = new List<Outcome>();
        foreach (var @case in Cases.Where(filter ?? (_ => true)))
        {
            var watch = Stopwatch.StartNew();
            Outcome outcome;
            await using (var provided = await provider.CreateAsync(@case.Partitions, setup ?? new StoreSetup()))
            {
                var context = new Context(provided) { Flaws = setup?.Flaws ?? Flaw.None };
                try
                {
                    await @case.Body(context).WaitAsync(TimeSpan.FromSeconds(60));
                    outcome = new(@case, true, false, string.Join(", ", context.Notes.Distinct()), watch.Elapsed);
                }
                catch (SkipException e) { outcome = new(@case, false, true, e.Message, watch.Elapsed); }
                catch (ConformanceException e) { outcome = new(@case, false, false, e.Message, watch.Elapsed); }
                catch (Exception e) { outcome = new(@case, false, false, $"{e.GetType().Name}: {e.Message}", watch.Elapsed); }
            }
            outcomes.Add(outcome);
            var mark = outcome.Skipped ? "SKIP" : outcome.Passed ? "pass" : @case.Level == Level.Reference ? "DIFF" : "FAIL";
            output.WriteLine($"{mark}  {@case.Name}{(outcome.Detail.Length > 0 ? "  [" + outcome.Detail + "]" : "")}  ({outcome.Took.TotalMilliseconds:0} ms)");
        }
        var failed = outcomes.Count(o => !o.Passed && !o.Skipped && o.Case.Level == Level.Required);
        var differs = outcomes.Count(o => !o.Passed && !o.Skipped && o.Case.Level == Level.Reference);
        output.WriteLine($"{provider.Name}: {outcomes.Count(o => o.Passed)} passed, {failed} required failed, {differs} reference differ, {outcomes.Count(o => o.Skipped)} skipped");
        return outcomes;
    }
}
