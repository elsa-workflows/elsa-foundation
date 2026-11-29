using Microsoft.EntityFrameworkCore;

namespace Kernel.EntityFramework;

public sealed partial class EfStore
{
    bool IOwnerPollLookups.CanPollLookups => postgres && _ordinaryRoots is { Discover: true, KeepsParkInputs: true };

    async ValueTask<(Polled Poll, IReadOnlyList<ActorLookup>? Lookups)> IOwnerPollLookups.PollLookupsAsync(
        IReadOnlyCollection<PartitionFence> fences, TimeSpan horizon, int limit, Func<Polled, string[]> selectLookups,
        CancellationToken token, string? claimOwner, IReadOnlyCollection<InstanceRef>? creators)
    {
        if (fences.Count == 0) return (new([], 0), null);
        StoreBatchRules.RequireDistinct(fences);
        var scope = _ordinaryRoots!;
        var committing = false;
        try
        {
            await using var db = create();
            var canClaim = claimOwner is not null && OwnedCommit && db.RequiresPinnedRootNamespace;
            await using var pinned = canClaim
                ? await db.Database.BeginTransactionAsync(token)
                : await BeginPinnedRootOperationAsync(db, token);
            var marker = canClaim
                ? await PostgresRootAdmission.PinRootCommitNamespaceAsync(db, writesJournal: false, token)
                : null;
            if (marker is { } exactMarker && creators is not null)
            {
                var exact = await ClaimCommittedCreatorsAsync(db, scope, exactMarker, claimOwner!, fences, creators, token);
                if (exact.Messages.Count == 0) return (exact, null);
                var exactIds = selectLookups(exact);
                // The targeted claim checked that no checkpoint exists for any of its creators.
                var fresh = exact.Messages.Select(row => row.Message.Target.Id).ToHashSet(StringComparer.Ordinal);
                var exactLookups = exactIds is { Length: > 0 } && exactIds.All(fresh.Contains) ? ActorLookup.Ordinal(exactIds, []) : null;
                token.ThrowIfCancellationRequested();
                committing = true;
                await pinned!.CommitAsync(token);
                return (exact, exactLookups);
            }

            var poll = fences.Count == 1 || scope.FixedPartition is not null
                ? await PollOneAsync(db, fences.Single().Partition, fences.Single().Epoch, horizon, limit, token)
                : await PollOwnedAsync(db, fences, horizon, limit, token);
            var ids = selectLookups(poll);
            IReadOnlyList<ActorLookup>? lookups = null;
            if (ids.Length is > 0 and <= IOwnerPollLookups.MaximumActors)
            {
                try
                {
                    var rows = await LoadPinnedPostgresWorkerRootsAsync(db, scope, ids, token);
                    lookups = ActorLookup.Ordinal(ids, rows);
                }
                catch (Exception) when (!token.IsCancellationRequested)
                {
                    // A failed speculative lookup can abort the transaction. The ordinary load and mark still work.
                    return (poll, null);
                }
            }

            if (marker is not { } physical || await ClaimFreshCreatorsAsync(db, physical, claimOwner!, fences, poll, token) is not { } claimed)
                return (poll, lookups);

            // A successful update is not permission to enter a turn until COMMIT has been acknowledged.
            token.ThrowIfCancellationRequested();
            committing = true;
            await pinned!.CommitAsync(token);
            return (claimed, lookups);
        }
        catch (Exception error) when (committing)
        {
            throw new PollClaimOutcomeUnknown(error);
        }
    }

    private async Task<Polled> ClaimCommittedCreatorsAsync(KernelDb db, WorkerRoots scope, uint marker, string owner,
        IReadOnlyCollection<PartitionFence> fences, IReadOnlyCollection<InstanceRef> creators, CancellationToken token)
    {
        var owned = fences.ToDictionary(fence => fence.Partition);
        var actors = creators.Where(actor => owned.ContainsKey(actor.Partition)).ToArray();
        var partitions = actors.Select(actor => owned[actor.Partition]).ToArray();
        var page = await db.Database.SqlQuery<GeneratedPollRow>($"""
            WITH source AS MATERIALIZED (
                SELECT c.relnamespace FROM "KernelStoreVersions" v JOIN pg_catalog.pg_class c ON c.oid = v.tableoid
                WHERE v."Id" = {StoreVersionEntity.MarkerId} AND c.oid::bigint = {(long)marker}
            ), wanted AS MATERIALIZED (
                SELECT * FROM unnest({actors.Select(actor => actor.Id).ToArray()}::text[],
                    {partitions.Select(fence => fence.Partition).ToArray()}::integer[],
                    {partitions.Select(fence => fence.Epoch).ToArray()}::bigint[],
                    {partitions.Select(fence => fence.Position).ToArray()}::bigint[]) AS w(actor, partition, epoch, position)
            ), held AS MATERIALIZED (
                SELECT p."Id" FROM (SELECT DISTINCT partition, epoch, position FROM wanted) w
                JOIN "Partitions" p ON p."Id" = w.partition AND p."Epoch" = w.epoch AND p."Position" = w.position
                JOIN pg_catalog.pg_class c ON c.oid = p.tableoid JOIN source s ON s.relnamespace = c.relnamespace
                WHERE p."Owner" = {owner}
                ORDER BY p."Id" FOR UPDATE OF p
            ), claimed AS (
                UPDATE "Messages" m SET "Seen" = w.epoch
                FROM wanted w JOIN held h ON h."Id" = w.partition
                JOIN "FoundationRootBirths" b ON b."Partition" = w.partition AND b."Actor" = w.actor
                    AND b."Creator" = 'root:' || w.actor AND b."Creation" = 1
                CROSS JOIN source s
                WHERE m."Partition" = w.partition AND m."Target" = w.actor AND m."Id" = b."Creator"
                    AND m."InboxScope" = 0 AND m."EventMatch" IS NULL AND NOT m."Done"
                    AND m."Seen" = 0 AND m."Attempts" = 0 AND m."Trial" = 0 AND m."Due" = 0
                    AND m."ReplyTo" IS NULL AND m."Sender" IS NULL
                    AND EXISTS (SELECT 1 FROM pg_catalog.pg_class c WHERE c.oid = m.tableoid AND c.relnamespace = s.relnamespace)
                    AND EXISTS (
                        SELECT 1 FROM "Nodes" n JOIN pg_catalog.pg_class c ON c.oid = n.tableoid
                        WHERE n."Id" = {owner} AND n."LeaseUntil" >= floor(extract(epoch FROM clock_timestamp()) * 1000)::bigint
                            AND c.relnamespace = s.relnamespace)
                    AND NOT EXISTS (SELECT 1 FROM "Instances" i WHERE i."Partition" = w.partition AND i."Id" = w.actor)
                    AND NOT EXISTS (SELECT 1 FROM "Messages" prior WHERE prior."Partition" = w.partition
                        AND prior."Target" = w.actor AND NOT prior."Done" AND prior."Seq" < m."Seq")
                RETURNING m.*, b."Partition" AS "BirthPartition", b."Tenant" AS "BirthTenant",
                    b."Reference" AS "BirthReference", b."Fingerprint" AS "BirthFingerprint", b.tableoid::bigint AS "BirthTableOid"
            )
            SELECT floor(extract(epoch FROM clock_timestamp()) * 1000)::bigint AS "Now",
                m."Id", NULL::bytea AS "IssuedWire", m."InboxScope", m."EventMatch", m."Seq", m."Target", m."Kind",
                m."Payload", m."Sender", m."Start", m."Due", 0::bigint AS "Seen", m."Attempts", m."Trial", m."KeepUntil",
                m."ReplyTo", m."JobGeneration", FALSE AS "SplitEventPayload", m."BirthPartition",
                m."BirthTenant", m."BirthReference", m."BirthFingerprint", m."BirthTableOid"
            FROM (SELECT 1) clock LEFT JOIN claimed m ON TRUE
            ORDER BY m."Seq"
            """).ToListAsync(token);
        var poll = ToGeneratedPoll(page, scope, db);
        // Inspect the decoded creator before allowing its mark to commit. Unknown shapes still get the regular path.
        return poll.Messages.All(IsFreshCreator)
            ? poll with { Messages = poll.Messages.Select(row => row with { ClaimedEpoch = owned[row.Message.Target.Partition].Epoch }).ToArray() }
            : new([], poll.Now);
    }

    private static bool IsFreshCreator(Stored row) =>
        row is { Seen: 0, Trial: 0, Attempts: 0, PersistedHold: false, ReleasedBy: null, RootCreator: PostgresCreatorWitness } &&
        row.Message is { Kind: Kinds.Start, Sender: null, ReplyTo: null, Due: null, Start: { Ephemeral: false, Parent: null } };

    private static async Task<Polled?> ClaimFreshCreatorsAsync(KernelDb db, uint marker, string node,
        IReadOnlyCollection<PartitionFence> fences, Polled poll, CancellationToken token)
    {
        var creators = poll.Messages.Where(IsFreshCreator).ToArray();
        if (creators.Length == 0) return null;

        var byPartition = fences.ToDictionary(fence => fence.Partition);
        var claims = creators.Select(row => row with { ClaimedEpoch = byPartition[row.Message.Target.Partition].Epoch })
            .ToDictionary(row => row.Message.InboxKey);
        var roots = creators.Select(row => (PostgresCreatorWitness)row.RootCreator!).ToArray();
        var partitions = roots.Select(root => byPartition[root.Root.Partition]).ToArray();
        var marked = await db.Database.ExecuteSqlInterpolatedAsync($"""
            WITH source AS MATERIALIZED (
                SELECT c.relnamespace FROM "KernelStoreVersions" v JOIN pg_catalog.pg_class c ON c.oid = v.tableoid
                WHERE v."Id" = {StoreVersionEntity.MarkerId} AND c.oid::bigint = {(long)marker}
            ), wanted AS MATERIALIZED (
                SELECT * FROM unnest({creators.Select(row => row.Message.InboxKey.Id).ToArray()}::text[],
                    {roots.Select(root => root.Root.Actor).ToArray()}::text[], {creators.Select(row => row.Seq).ToArray()}::bigint[],
                    {partitions.Select(fence => fence.Partition).ToArray()}::integer[],
                    {partitions.Select(fence => fence.Epoch).ToArray()}::bigint[],
                    {partitions.Select(fence => fence.Position).ToArray()}::bigint[],
                    {roots.Select(root => root.BirthTableOid).ToArray()}::bigint[])
                    AS w(id, actor, seq, partition, epoch, position, birth_table)
            ), held AS MATERIALIZED (
                SELECT p."Id"
                FROM (SELECT DISTINCT partition, epoch, position FROM wanted) w
                JOIN "Partitions" p ON p."Id" = w.partition AND p."Epoch" = w.epoch AND p."Position" = w.position
                JOIN pg_catalog.pg_class c ON c.oid = p.tableoid JOIN source s ON s.relnamespace = c.relnamespace
                WHERE p."Owner" = {node}
                ORDER BY p."Id" FOR UPDATE OF p
            )
            UPDATE "Messages" m SET "Seen" = w.epoch
            FROM wanted w JOIN held h ON h."Id" = w.partition CROSS JOIN source s
            WHERE m."Partition" = w.partition AND m."Target" = w.actor AND m."Id" = w.id AND m."Seq" = w.seq
                AND m."InboxScope" = 0 AND m."EventMatch" IS NULL AND NOT m."Done" AND m."Seen" = 0
                AND m."Trial" = 0 AND m."Attempts" = 0 AND m."Due" = 0 AND m."Sender" IS NULL AND m."ReplyTo" IS NULL
                AND EXISTS (SELECT 1 FROM pg_catalog.pg_class c WHERE c.oid = m.tableoid AND c.relnamespace = s.relnamespace)
                AND EXISTS (
                    SELECT 1 FROM "Nodes" n JOIN pg_catalog.pg_class c ON c.oid = n.tableoid
                    WHERE n."Id" = {node} AND n."LeaseUntil" >= floor(extract(epoch from clock_timestamp()) * 1000)::bigint
                        AND c.relnamespace = s.relnamespace)
                AND EXISTS (
                    SELECT 1 FROM "FoundationRootBirths" b
                    WHERE b."Partition" = w.partition AND b."Actor" = w.actor AND b."Creator" = w.id AND b."Creation" = 1
                        AND b.tableoid::bigint = w.birth_table)
                AND NOT EXISTS (SELECT 1 FROM "Instances" i WHERE i."Partition" = w.partition AND i."Id" = w.actor)
            """, token);
        // A partial write rolls back on disposal. The unchanged page can take the ordinary marking path.
        return marked == creators.Length
            ? poll with { Messages = poll.Messages.Select(row => claims.GetValueOrDefault(row.Message.InboxKey, row)).ToArray() }
            : null;
    }

    private async Task<IReadOnlyList<InstanceRow>> LoadPostgresWorkerRootsAsync(KernelDb db, WorkerRoots scope,
        IReadOnlyCollection<string> ids, CancellationToken token)
    {
        var actors = ids.Distinct(StringComparer.Ordinal).ToArray();
        if (actors.Length == 0) return [];
        await using var pinned = await BeginPinnedRootOperationAsync(db, token);
        return await LoadPinnedPostgresWorkerRootsAsync(db, scope, actors, token);
    }

    private async Task<IReadOnlyList<InstanceRow>> LoadPinnedPostgresWorkerRootsAsync(KernelDb db, WorkerRoots scope,
        string[] actors, CancellationToken token)
    {
        // Pending and retired actors retain a birth but have no loadable checkpoint. An unknown birth is a malformed worker lookup.
        // Seek the checkpoint using the Instances primary-key collation, then require the exact ordinal birth address.
        var rows = await db.Database.SqlQuery<WorkerRootLoad>(WithPhysicalRootColumns(db, $"""
            SELECT b."Tenant", b."Reference", b."Actor", b."Partition", b."Fingerprint",
                i."Id", b."Creation", i."State", /*root-wire*/ AS "Wire", i."StateVersion", i."Revision",
                i."FoundationHeader" AS "Header", i."History", i."Status", i."Suspended",
                i."FoundationTerminalRevision" AS "TerminalRevision", i."FoundationTerminalAt" AS "TerminalAt",
                /*root-read-clock*/ AS "AsOf", i."Jobs", i."NextJobGeneration", i."Fault", /*root-park-at*/ AS "ParkAt",
                i."Parent", i."Children"
            FROM unnest({actors}::text[]) WITH ORDINALITY AS request(actor, ordinal)
            JOIN "FoundationRootBirths" b ON b."Actor" = request.actor AND b."Creation" = 1
            LEFT JOIN "Instances" i ON i."Id" = b."Actor" COLLATE pg_catalog."default"
                AND i."Id" COLLATE pg_catalog."C" = b."Actor" AND i."Partition" = b."Partition"
                AND i."FoundationReference" = b."Reference" AND i."FoundationTenant" = b."Tenant" AND NOT i."Retired"
            WHERE ({scope.FixedPartition}::integer IS NULL OR b."Partition" = {scope.FixedPartition})
            ORDER BY request.ordinal
            """)).ToListAsync(token);
        return MaterializeWorkerRoots(db, scope, rows, actors.Length);
    }
}
