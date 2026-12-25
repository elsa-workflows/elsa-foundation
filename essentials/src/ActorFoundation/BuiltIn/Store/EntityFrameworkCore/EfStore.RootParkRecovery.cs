using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;

namespace Kernel.EntityFramework;

public sealed partial class EfStore
{
    internal static string ParkInputScopes() => $"{InboxKey.FoundationOccurrenceScope}, {RootSelfScope}";

    private static string WithParkInputScopes(string sql) =>
        sql.Replace("/*park-input-scopes*/", ParkInputScopes(), StringComparison.Ordinal);

    // While released rows of the current generation are pending, the poll offers only them, in Seq order.
    private const string NoEarlierReleasedCohort = """
        NOT EXISTS (SELECT 1 FROM "elsa_engine_message" c WHERE c."Partition" = m."Partition" AND c."Target" = m."Target"
            AND c."InboxScope" IN (/*park-input-scopes*/) AND c."EventMatch" IS NULL AND NOT c."Done" AND c."ReleasedBy" = i."ParkGeneration"
            AND m."ReleasedBy" IS DISTINCT FROM i."ParkGeneration")
        """;

    private bool SamplesAuthoredCohortWithholding(KernelDb db) => db.HoldsRoots &&
        _ordinaryRoots is { Discover: true, AuthoredWithholds: not null };

    internal string RootPollCohortFilter(KernelDb db)
    {
        var withheld = SamplesAuthoredCohortWithholding(db) ? $$"""
            OR (m."InboxScope" = {{InboxKey.FoundationOccurrenceScope}} AND m."Id" >= 'operator/' AND m."Id" < 'operator0'
                AND EXISTS (SELECT 1 FROM unnest({4}::text[], {5}::bigint[]) AS withheld("Actor", "Revision")
                    WHERE withheld."Actor" = i."Id" AND withheld."Revision" = i."Revision"))
            """ : "";
        return $"""
            AND (i."ParkAt" IS NOT NULL
                OR (i."Suspended" AND m."InboxScope" = {InboxKey.FoundationOccurrenceScope} AND m."Id" >= 'operator/' AND m."Id" < 'operator0')
                {withheld} OR {WithParkInputScopes(NoEarlierReleasedCohort)})
            """;
    }

    private sealed record CohortSample(long Epoch, long Through = -1, long ReadyThrough = 0, long Seen = 0,
        long Due = long.MinValue, long Seq = 0, long ScanSeq = 0, bool ScanFirst = false);
    internal sealed record CohortFence(int Partition, long Epoch, long Through, long ReadyThrough, long Seen, long Due, long Seq, long ScanSeq,
        bool ScanFirst);
    private sealed record CohortCandidate(int Partition, long Through, long ReadyThrough, long? SeenGroup, long? DueGroup,
        long? Seq, bool More, int Spare, long? ScanTail, string? Actor, long? Revision, string? Tenant, string? Reference, string? Header);
    private readonly ConcurrentDictionary<int, CohortSample> _cohortSamples = new();
    private int _cohortPartitionWindow;

    internal static readonly string CohortWaitingWork = $"""
        "EventMatch" IS NULL AND NOT "Done" AND "InboxScope" = {InboxKey.FoundationOccurrenceScope} AND "Id" >= 'operator/' AND "Id" < 'operator0'
        """;
    private static readonly string CohortEligibleRoots = $"""
        SELECT i."Partition", i."Id" AS "Actor", i."Revision", i."Tenant", i."Reference",
            i."Header"
        FROM (SELECT DISTINCT "Partition", "Target" FROM candidates) w
        JOIN "elsa_engine_actor" i ON i."Id" = w."Target" AND i."Partition" = w."Partition"
        WHERE i."Status" = {(int)InstanceStatus.Running} AND NOT i."Retired"
            AND i."Reference" IS NOT NULL AND i."ParkGeneration" > 0
            AND EXISTS (SELECT 1 FROM "elsa_engine_message" c
                WHERE c."Partition" = i."Partition" AND c."Target" = i."Id" AND c."EventMatch" IS NULL AND NOT c."Done"
                    AND c."InboxScope" IN (/*park-input-scopes*/) AND c."ReleasedBy" = i."ParkGeneration")
        """;

    // Only roots with pending released inputs and waiting controls need an authored decision. The main poll accepts
    // each decision at the same revision. Select an unseen epoch and ready due group with separate index seeks.
    // Inside that group, the sequence ceiling keeps later admissions outside the bounded page.
    private async Task<(string[] Actors, long[] Revisions)> ReadWithheldCohortsAsync(KernelDb db, IReadOnlyCollection<PartitionFence> fences,
        int limit, CancellationToken token)
    {
        // Bound the whole owner's sample. Rotate the included partitions when there are fewer slots than fences.
        var ordered = fences.OrderBy(fence => fence.Partition).ToArray();
        var width = Math.Min(limit, ordered.Length);
        if (width == 0) return ([], []);
        var offset = width == ordered.Length ? 0 :
            (int)((uint)(Interlocked.Add(ref _cohortPartitionWindow, width) - width) % ordered.Length);
        var windows = new List<CohortFence>(width);
        var sampled = new Dictionary<int, (long Epoch, CohortSample Previous)>(width);
        for (var index = 0; index < width; index++)
        {
            var fence = ordered[(offset + index) % ordered.Length];
            var sample = _cohortSamples.GetOrAdd(fence.Partition, _ => new(fence.Epoch));
            if (sample.Epoch > fence.Epoch) continue;
            var cursor = sample.Epoch == fence.Epoch ? sample : new(fence.Epoch);
            windows.Add(new(fence.Partition, fence.Epoch, cursor.Through, cursor.ReadyThrough, cursor.Seen, cursor.Due, cursor.Seq,
                cursor.ScanSeq, cursor.ScanFirst));
            sampled.Add(fence.Partition, (fence.Epoch, sample));
        }
        if (windows.Count == 0) return ([], []);
        var template = RootCohortStatements.For(db).Candidates(windows, limit / width);
        var sql = FormattableStringFactory.Create(WithParkInputScopes(template.Format), template.GetArguments());
        var candidates = await db.Database.SqlQuery<CohortCandidate>(sql).ToArrayAsync(token);
        foreach (var page in candidates.GroupBy(candidate => candidate.Partition))
        {
            var (epoch, previous) = sampled[page.Key];
            var row = page.First();
            var cursor = previous.Epoch == epoch ? previous : new(epoch);
            var scanned = row is { DueGroup: not null, Spare: > 0 };
            var scan = scanned ? row.ScanTail ?? 0 : cursor.ScanSeq;
            // SQLite can reuse a swept high sequence. A full grouped page yields its next turn to the
            // sequence scan, where newer admissions cannot overtake a still-pending lower sequence.
            var useScanNext = row.Spare == 0;
            // The sequence scan can finish even while later admissions keep creating empty due groups.
            // Refresh the ceiling and clock once either scan has covered the old range.
            var next = row switch
            {
                _ when row.SeenGroup is null || scanned && row.ScanTail is null => new CohortSample(epoch),
                { SeenGroup: { } seen, DueGroup: null } => new(epoch, row.Through, row.ReadyThrough, checked(seen + 1), ScanSeq: scan),
                _ when cursor.ScanFirst => cursor with { ScanSeq = scan, ScanFirst = false },
                { SeenGroup: { } seen, DueGroup: { } due, Seq: { } last, More: true } =>
                    new(epoch, row.Through, row.ReadyThrough, seen, due, last, scan, useScanNext),
                _ => new(epoch, row.Through, row.ReadyThrough, row.SeenGroup!.Value, checked(row.DueGroup!.Value + 1),
                    ScanSeq: scan, ScanFirst: useScanNext)
            };
            _cohortSamples.AddOrUpdate(page.Key, next, (_, current) => current.Epoch < epoch || ReferenceEquals(current, previous) ? next : current);
        }
        var actors = new List<string>();
        var revisions = new List<long>();
        foreach (var candidate in candidates)
        {
            if (candidate is not { Actor: { } actor, Revision: { } revision, Header: { } encoded,
                    Reference: { } reference, Tenant: { } tenant }) continue;
            var header = DurableKeyJson.Read<RootHeader>(encoded);
            if (!AuthoredWithholding(new(new(reference), header.Model, tenant, Foundation.Contracts.ActorStatus.Running,
                    null, null, null, header.TypeData, header.Labels.ToDictionary(StringComparer.Ordinal)))) continue;
            actors.Add(actor);
            revisions.Add(revision);
        }
        return (actors.ToArray(), revisions.ToArray());
    }

    private async Task<PreparedRoot?> PrepareRootParkRecoverAsync(WorkerRoot root, TurnCommit turn, CancellationToken token)
    {
        var command = turn.FoundationRootOperator!;
        var rearms = turn.FoundationRootTimerRearms;
        if (turn.Row is not { FoundationDispatchHeader: { } header } row || turn.Expected is not { } expected || turn.Journal is null ||
            command.Operator is not { RootParkMark: { } mark, RootParkWindow: >= 0, RootParkFacts: { } facts } || turn.Done is not [var key] ||
            key != command.InboxKey || !root.Owns(key) || command.Target.Id != root.Actor || command.TargetCreation != 1 ||
            turn.Consumed.Count + turn.Sent.Count + turn.Unsubscribed.Count != 0 || turn.Held is { Count: > 0 } ||
            turn != new TurnCommit(root.Actor, row, expected, turn.Consumed, turn.Done, turn.Sent, turn.Subscribed, turn.Unsubscribed,
                turn.Journal, Held: turn.Held) { FoundationRootOperator = command, FoundationRootTimerRearms = rearms })
            throw RootShape();
        var recovered = !turn.Journal.StartsWith("""{"Outcome":"refused",""", StringComparison.Ordinal);
        if (!recovered && turn.Subscribed.Count != 0) throw RootShape();
        if (rearms is not null && !recovered) throw RootShape();
        var retriesFailed = facts.RestoresFailedDelivery(command.Operator);
        if (recovered && command.Operator.RecoverMode == ParkRecoveryMode.Retry && !retriesFailed) throw RootShape();
        if (recovered ? row.Status != InstanceStatus.Running || facts.Mark != mark || !facts.Page.Fits || turn.Journal != Json.Write(
                new { Outcome = "recovered", Operation = command.Id, Restored = facts.Page.Rows + (retriesFailed ? 1 : 0), Cleared = facts.Consumed - (retriesFailed ? 1 : 0), AlreadyRearmed = 0 })
            : !new[] { "target", "selection", "clearing", "plan", "page", "failed-delivery" }.Any(reason => turn.Journal == Json.Write(new { Outcome = "refused", Operation = command.Id, Reason = reason })))
            throw RootShape();

        var current = await ReadFirstRootAsync(root.Tenant, root.Reference, token);
        if (current?.Revision != expected || recovered && (current.Suspended || facts.Revision != expected) ||
            current.Status != (recovered ? InstanceStatus.Faulted : row.Status)) return null;
        var next = WorkerRow(root, current) with
        {
            Status = row.Status, Revision = checked(expected + 1), Fault = recovered ? null : current.Fault,
            Jobs = recovered ? facts.RemainingJobs : current.Jobs, FoundationDispatchHeader = header
        };
        if (row != next || header.Tenant != root.Tenant || header.Reference != root.Reference ||
            header.Header.TypeData != current.TypeData || header.Header.Labels.Count != current.Labels.Count ||
            current.Labels.Any(pair => !header.Header.Labels.TryGetValue(pair.Key, out var value) || pair.Value != value))
            throw RootShape();
        command = WithoutParkFacts(command);
        QualifiedRootCheckpoint checkpoint = recovered
            ? new RootParkRecover(root, expected, command, RootSelfIssuer, rearms ?? [],
                retriesFailed ? facts.FailedInput : null, retriesFailed ? null : facts.FailedInput)
            : current.Status == InstanceStatus.Running
                ? new RecoveredParkRefusal(root, expected, command, current.Suspended, AuthoredWithholding(root, current), RootSelfIssuer)
                : new RootParkedRefusal(root, expected, command, null, RootSelfIssuer);
        return new(new TurnCommit(root.Actor, null, null, [], [], [], [], [], turn.Journal), checkpoint);
    }

    /// <summary>
    /// Resumes a parked workflow. <paramref name="Retried"/> is the message on which it failed, when the operator asked to deliver it again, and
    /// otherwise <paramref name="Skipped"/> is.
    /// </summary>
    internal sealed record RootParkRecover(WorkerRoot Root, long Expected, Message Command, FoundationSelfIssuer? SelfIssuer,
        IReadOnlyList<ParkTimerRecipe> Rearms, FoundationFailedParkDelivery? Retried, FoundationFailedParkDelivery? Skipped)
        : QualifiedRootCheckpoint(checked(Expected + 1))
    {
        internal override Task<bool> BindCheckpointAsync(KernelDb db, CancellationToken token) => RecoveryWriter.TrySaveAsync(db, this, token);
    }
}
