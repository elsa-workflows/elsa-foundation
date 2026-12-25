using System.Runtime.CompilerServices;
using System.Text.Json;
using Kernel.Durable;
using Kernel.Foundation.Contracts;
using Microsoft.EntityFrameworkCore;
using History = Kernel.Durable.History;
using IActorType = Kernel.Foundation.Contracts.IActorType;

namespace Kernel.EntityFramework;

public sealed partial class EfStore
{
    // An ended run that still has any of these is not deleted yet.
    private const string NothingLeftToDo = """
        i."Jobs" IS NULL AND i."Children" IS NULL AND i."CustomHandles" IS NULL
            AND (i."Parent" IS NULL OR i."TerminalRevision" = i."Revision")
            AND NOT EXISTS (SELECT 1 FROM "elsa_engine_subscription" s WHERE s."Actor" = i."Id")
            AND NOT EXISTS (SELECT 1 FROM "elsa_engine_message" m
                WHERE m."Partition" = i."Partition" AND m."Target" = i."Id" AND NOT m."Done")
        """;

    // How long the row of a deleted run answers late questions, such as whether a start that nobody confirmed took place.
    // The Runtime database can be away that long without a second start.
    private static readonly TimeSpan RetiredRowWindow = TimeSpan.FromDays(7);

    /// <summary>
    /// The columns of a retired run <c>i</c>. Only its identity, status and end remain, for one <see cref="RetiredRowWindow"/>. The row of
    /// a run that a schedule started stays, because it keeps the same occurrence from starting again.
    /// </summary>
    internal static string RetiredColumns(KernelDb db) => $"""
        "State" = 'null', "Header" = NULL, "StateWire" = NULL, "Model" = '', "Definition" = '', "Fault" = NULL, "StateVersion" = 1,
            "History" = {(int)History.Minimal}, "NextJobGeneration" = NULL, "Suspended" = false, "Retired" = true, "Parent" = NULL,
            "Revision" = "Revision" + 1, "WriteRevision" = "Revision" + 1,
            "KeepUntil" = CASE WHEN EXISTS (SELECT 1 FROM "elsa_engine_schedule_lineage" l WHERE l."Reference" = i."Reference")
                THEN NULL ELSE {JournalStatements.For(db).Clock} + {(long)RetiredRowWindow.TotalMilliseconds} END
        """;

    internal sealed record RetiredRoot(string Tenant, string Reference, string Actor, int Partition);

    private sealed record ExpiredRoot(string Reference, long EndedAt, string Actor);

    /// <summary>
    /// Deletes one page of the tenant's ended runs whose window has passed, oldest first. An owner works on an ended run only
    /// when a message waits for it, and such a run is kept, so no owner is needed.
    /// </summary>
    internal async Task<ActorRetentionPage> DeleteExpiredRootsAsync(BoundScope scope, string actorType, IActorType actor, int limit,
        ActorRetentionCursor? from, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
        var type = EncodeRetentionActorType(actorType);
        await using var db = create();
        RequireRetentionPolicies(db);
        var statements = RetentionStatements.For(db);
        await using var transaction = await statements.BeginSweepAsync(db, token);
        var (windows, now) = await statements.ReadSweepPolicyAsync(db, scope.Tenant, type, token);
        var page = await ReadExpiredRootsAsync(db, scope.Tenant, windows, now, limit, from, token);
        var (free, unreadable) = await ReadUnprotectedAsync(db, scope.Tenant, actorType, actor, page, now, token);
        var deleted = free.Count == 0 ? 0 : await RetireExpiredAsync(db, free, token);
        await transaction.CommitAsync(token);
        return new(deleted, unreadable, page.Length == limit ? new(page[^1].EndedAt, page[^1].Reference) : null);
    }

    private static async Task<ExpiredRoot[]> ReadExpiredRootsAsync(KernelDb db, string tenant, RetentionMillis windows, long now, int limit,
        ActorRetentionCursor? from, CancellationToken token)
    {
        (InstanceStatus Status, long? Window)[] statuses =
            [(InstanceStatus.Finished, windows.Finished), (InstanceStatus.Cancelled, windows.Cancelled), (InstanceStatus.Faulted, windows.Faulted)];
        statuses = Array.FindAll(statuses, status => status.Window is not null);
        if (statuses.Length == 0) return [];
        // One index range for each status.
        var ranges = statuses.Select((_, i) => $$"""
            SELECT * FROM (SELECT "Reference", "SortAt" FROM "elsa_engine_actor_list"
                WHERE "Tenant" = {0} AND "Status" = {{{4 + 2 * i}}} AND "SortAt" <= {{{5 + 2 * i}}} AND ("SortAt", "Reference") > ({1}, {2})
                    AND "EndedAt" IS NOT NULL AND "ParkAt" IS NULL
                ORDER BY "SortAt", "Reference" LIMIT {3}) r{{i}}
            """);
        object[] arguments = [tenant, from?.EndedAt ?? 0, from?.Reference ?? "", limit,
            .. statuses.SelectMany(status => new object[] { (int)status.Status, now - status.Window!.Value })];
        return await db.Database.SqlQuery<ExpiredRoot>(FormattableStringFactory.Create($$"""
            SELECT l."Reference", l."SortAt" AS "EndedAt", b."Actor" FROM ({{string.Join(" UNION ALL ", ranges)}}) l
            JOIN "elsa_engine_root" b ON b."Reference" = l."Reference"
            ORDER BY l."SortAt", l."Reference" LIMIT {3}
            """, arguments)).ToArrayAsync(token);
    }

    /// <summary>The runs of <paramref name="page"/> that have nothing left to do and that <paramref name="actor"/> does not protect, as [id, revision].</summary>
    private static async Task<(List<object[]> Free, int Unreadable)> ReadUnprotectedAsync(KernelDb db, string tenant, string actorType, IActorType actor,
        ExpiredRoot[] page, long now, CancellationToken token)
    {
        var free = new List<object[]>(page.Length);
        var unreadable = 0;
        if (page.Length == 0) return (free, unreadable);
        var references = page.ToDictionary(root => root.Actor, root => root.Reference, StringComparer.Ordinal);
        var ids = JournalStatements.For(db).JsonRows("r", [("vActor", "text")]);
        var query = FormattableStringFactory.Create($"""
            {PhysicalRootSql} WHERE i."Id" IN (SELECT "vActor" FROM {ids}) AND NOT i."Retired" AND {NothingLeftToDo}
            """, JsonSerializer.Serialize(references.Keys.Select(id => new[] { id })));
        // A state can be large, so hold one at a time.
        await foreach (var physical in db.Database.SqlQuery<PhysicalRoot>(WithPhysicalRootColumns(db, query)).AsAsyncEnumerable().WithCancellation(token))
            if (await IsFreeAsync(physical)) free.Add([physical.Id, physical.Revision]);
        return (free, unreadable);

        async ValueTask<bool> IsFreeAsync(PhysicalRoot physical)
        {
            try
            {
                var root = DecodePhysicalRoot(physical);
                if (root.Model != actorType) return false;
                var header = new ActorHeader(new(references[physical.Id]), root.Model, tenant, (ActorStatus)root.Status, root.Fault, null,
                    root.TerminalAt, root.TypeData, root.Labels);
                var state = root.State ?? "null";
                return !await (actor is IActorTerminalDeletionGuard { HasExternalDeletionGuard: true } guard
                    ? guard.ProtectsTerminalDeletionAsync(header, state, now, token)
                    : new(actor.ProtectsDeletion(header, state, now)));
            }
            // A run whose protection cannot be read is kept, and does not stop the sweep.
            catch (Exception) when (!token.IsCancellationRequested)
            {
                unreadable++;
                return false;
            }
        }
    }

    private static async Task<int> RetireExpiredAsync(KernelDb db, List<object[]> free, CancellationToken token)
    {
        var rows = JournalStatements.For(db).JsonRows("r", [("vActor", "text"), ("vRevision", "bigint")]);
        // An admission shares the run's row until it commits its message. Lock first, so that the next statement sees that message.
        if (RetentionStatements.For(db).LockFreeRoots is { } lockRows)
        {
            var locked = (await db.Database.SqlQueryRaw<string>($"""
                SELECT i."Id" AS "Value" FROM "elsa_engine_actor" i WHERE i."Id" IN (SELECT "vActor" FROM {rows}) {lockRows}
                """, JsonSerializer.Serialize(free)).ToListAsync(token)).ToHashSet(StringComparer.Ordinal);
            free = free.FindAll(row => locked.Contains((string)row[0]));
        }
        var retired = await db.Database.SqlQueryRaw<RetiredRoot>($"""
            UPDATE "elsa_engine_actor" AS i SET {RetiredColumns(db)}
            FROM {rows} WHERE i."Id" = r."vActor" AND i."Revision" = r."vRevision" AND NOT i."Retired" AND {NothingLeftToDo}
            RETURNING "Tenant", "Reference", "Id" AS "Actor", "Partition"
            """, JsonSerializer.Serialize(free)).ToListAsync(token);
        if (retired.Count != 0) await RootRetirementStatements.DeleteRootDataAsync(db, retired, token);
        return retired.Count;
    }
}
