using Microsoft.EntityFrameworkCore;

namespace Kernel.EntityFramework;

public sealed partial class EfStore
{
    internal sealed record LiveRootJob(string Proof, string[] Ids);
    internal sealed record LiveRootJobRow(string Id, string Kind, long Seq, long Due, bool Valid = true);

    /// <summary>
    /// What a Park holds of a root's jobs: the result that it consumed, and the jobs that go on with their registry.
    /// </summary>
    internal readonly record struct RecoverableRootJob(string? ConsumedId = null, LiveRootJob? Live = null, string? LiveRegistry = null);

    internal static async Task<RecoverableRootJob?> ReadRecoverableRootJobAsync(KernelDb db, string actor, int partition,
        string? registry, string? pinnedResult, string? pinnedLive, CancellationToken token)
    {
        if (registry is null) return pinnedResult is null && pinnedLive is null ? new RecoverableRootJob() : null;
        if (pinnedResult is not null && !await KeepsConsumedRootJobAsync(db, actor, partition, registry, pinnedResult, token)) return null;
        var liveRegistry = WithoutConsumedJob(registry, actor, pinnedResult);
        if (liveRegistry is null) return pinnedLive is null ? new(pinnedResult) : null;
        if (pinnedLive is null) return null;
        if (db.UsesRootParkedTimedJobs)
            return await ReadParkedTimedJobsAsync(db, actor, partition, liveRegistry, pinnedLive, token) is { } protectedJobs
                ? new(pinnedResult, protectedJobs, liveRegistry) : null;
        if (JobRegistry.Read(liveRegistry) is not [var job]) return null;

        // Opening already authenticated the bodies. The reference rows protect them until timed settlement.
        var rows = await RootLiveJobStatements.For(db).ReadLiveMetadataAsync(db, actor, partition, job.Generation, token);
        var live = DescribeLiveRootJob(rows);
        return live?.Proof == pinnedLive ? new(pinnedResult, live, liveRegistry) : null;
    }

    internal static async Task<LiveRootJob?> ReadLiveRootJobAsync(KernelDb db, string actor, int partition, string model,
        string? registry, CancellationToken token)
    {
        if (!RecordsConsumedRootJob(db)) return null;
        if (db.UsesRootParkedTimedJobs) return await PrepareParkedTimedJobsAsync(db, actor, partition, model, registry, token);
        if (JobRegistry.Read(registry) is not [{ Key.Length: > 0, Generation: >= 0 and < long.MaxValue } job])
            return null;
        var rows = await RootLiveJobStatements.For(db).ReadLiveAsync(db, actor, partition, job.Generation, token);
        var live = DescribeLiveRootJob(rows.Select(row => new LiveRootJobRow(row.Id, row.Kind, row.Seq, row.Due)).ToArray());
        if (live is null) return null;
        try
        {
            if (rows is [var result])
                return DecodeRootTimedRow(result).Read<JobFinished>().Key == job.Key ? live : null;
            var deadline = rows.Single(row => row.Kind == Kinds.JobDeadline);
            var ticket = rows.Single(row => row.Kind == Kinds.Job);
            var original = DecodeRootTimedRow(ticket);
            if (RootJobTicket.Read(original, actor, model, timed: true) is not { } issued || issued.Key != job.Key ||
                DecodeRootTimedRow(deadline) != RootJobTicket.Deadline(actor, issued))
                return null;
            return live;
        }
        catch (Exception error) when (error is System.Text.Json.JsonException or NotSupportedException or InvalidOperationException or ArgumentException)
        {
            return null;
        }
    }

    private static LiveRootJob? DescribeLiveRootJob(LiveRootJobRow[] rows)
    {
        if (rows is [{ Kind: Kinds.JobFinished, Due: 0, Valid: true } result]) return new(Proof(result), [result.Id]);
        if (rows.Length == 2 && rows.FirstOrDefault(row => row is { Kind: Kinds.Job, Due: 0, Valid: true }) is { } ticket &&
            rows.FirstOrDefault(row => row is { Kind: Kinds.JobDeadline, Due: > 0, Valid: true }) is { } deadline && deadline.Seq < ticket.Seq)
            return new(Proof(ticket) + ":" + Proof(deadline), [ticket.Id, deadline.Id]);
        return null;

        static string Proof(LiveRootJobRow row) => FormattableString.Invariant($"{row.Id}/{row.Seq}/{row.Due}");
    }

    internal static string IsLiveRootJob(string prefix = "") =>
        $"""{prefix}"InboxScope" = {RootTimedJobScope} AND NOT {prefix}"Done" AND {prefix}"FoundationKeptBy" IS NULL""";

    internal static string ValidLiveRootJob(string prefix = "") => $"""
        {prefix}"EventMatch" IS NULL AND {prefix}"Start" IS NULL AND {prefix}"Payload" IS NOT NULL
        AND {prefix}"Sender" = {prefix}"Target" AND {prefix}"ReplyTo" IS NULL AND {prefix}"KeepUntil" IS NULL
        """;

    private static readonly string LiveRootJobIndex = $"""
        ("Partition", "Target", "JobGeneration", "Seq", "Id") WHERE {IsLiveRootJob()}
        """;

    private static string LiveJobReferencesColumns(string scopeType) => $"""
        "Id" text NOT NULL, "InboxScope" {scopeType} NOT NULL, "Actor" text NOT NULL,
        PRIMARY KEY ("Id", "InboxScope"),
        FOREIGN KEY ("Id", "InboxScope") REFERENCES "Messages" ("Id", "InboxScope")
        """;

    // The protected membership survives Recover. A later running job transition may remove
    // the timed rows, but committing an isolated deletion leaves an outstanding reference.
    internal static string ReferencesLiveJob(string row, bool sameActor = false) => $"""
        EXISTS (SELECT 1 FROM "FoundationProtectedTimedJobs" p
            WHERE p."Id" = {row}."Id" AND p."InboxScope" = {row}."InboxScope"
                {(sameActor ? $"""AND p."Actor" = {row}."Target" """ : "")})
        """;

    // The opener establishes membership only after validating and locking the timed envelopes.
    internal static async Task ProtectLiveJobAsync(KernelDb db, string actor, int partition, LiveRootJob job, CancellationToken token)
    {
        foreach (var ids in job.Ids.Chunk(2))
            await RootLiveJobStatements.For(db).ProtectAsync(db, actor, partition, ids, token);
    }

    private static string PostgresProtectedTimedJobs => $"""
        CREATE TABLE IF NOT EXISTS "FoundationProtectedTimedJobs" ({LiveJobReferencesColumns("bigint")});
        CREATE INDEX IF NOT EXISTS "IX_FoundationProtectedTimedJobs_Actor" ON "FoundationProtectedTimedJobs" ("Actor");
        """;

    private static IEnumerable<SqliteDefinition> SqliteProtectedTimedJobs()
    {
        yield return Table("FoundationProtectedTimedJobs", LiveJobReferencesColumns("INTEGER"));
        yield return Index("IX_FoundationProtectedTimedJobs_Actor", "FoundationProtectedTimedJobs", """("Actor")""");
    }

    // Fenced timed settlement releases the exact rows it verified. A fault applying a result instead
    // transfers its envelope from this live reference to the consumed result pin.
    internal static Task ReleaseProtectedTimedJobsAsync(KernelDb db, string actor, string[] ids, CancellationToken token)
    {
        if (!RecordsConsumedRootJob(db) || ids.Length == 0) return Task.CompletedTask;
        return RootLiveJobStatements.For(db).ReleaseAsync(db, actor, ids, token);
    }

    internal static async Task<bool> BindRecoverableRootJobAsync(KernelDb db, string actor, int partition, RecoverableRootJob job,
        CancellationToken token)
    {
        if (!await ClearConsumedRootJobAsync(db, actor, partition, job.ConsumedId, token)) return false;
        if (job.Live is not { Ids: var ids }) return true;

        // The existing ticket and deadline or published result keep their sequence, due time and generation.
        // Offer them again to the owner following the recovered cohort.
        return await db.Messages.Where(row => row.Target == actor && row.Partition == partition &&
                row.InboxScope == RootTimedJobScope && row.EventMatch == null && !row.Done && ids.Contains(row.Id))
            .ExecuteUpdateAsync(update => update.SetProperty(row => row.Seen, 0L), token) == ids.Length;
    }
}
