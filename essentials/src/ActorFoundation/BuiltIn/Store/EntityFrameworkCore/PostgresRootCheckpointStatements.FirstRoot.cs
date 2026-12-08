using Microsoft.EntityFrameworkCore;

namespace Kernel.EntityFramework;

internal sealed partial class PostgresRootCheckpointStatements
{
    /// <summary>
    /// Binds a generated root's first checkpoint: one statement deletes its exact due creator and marks the Instances row as the
    /// root's, then the root list entry and any child effects are written. A faulted first turn of a child-capable root parks the
    /// creator instead.
    /// </summary>
    internal override async Task<bool> BindFirstRootAsync(KernelDb db, EfStore.FirstRootCheckpoint first, CancellationToken cancellationToken)
    {
        if (db.UsesRootChildren && first.Row is { Status: InstanceStatus.Faulted, Fault: not null })
            return await EfStore.BindPostgresCreatorParkAsync(db, first, cancellationToken);
        // The existing transaction owns the fence. Return the exact deleted envelope for application-side
        // comparison. A missing bind or changed envelope returns false and rolls back all effects.
        var family = EfStore.RootStatePrefix(db);
        var fingerprint = CreationProtocol.Fingerprint(first.Creator.Start, first.Creator.Kind, first.Creator.Payload);
        // A first turn that ends the root marks it terminal: Finished, or a Faulted or Cancelled end of a family that ends it.
        var finished = first.Row.Status == InstanceStatus.Finished ||
            first.Row.Status is InstanceStatus.Faulted or InstanceStatus.Cancelled && db.RootStateFamily.Ends(first.Row.Status);
        // Seek the candidate through the Instances primary key's collation, then verify the exact birth join.
        var candidates = await db.Messages.FromSqlInterpolated(EfStore.AddRootWire(db, $"""
            WITH consumed AS (
                DELETE FROM "Messages" m USING "FoundationRootBirths" b
                WHERE b."Creator" = m."Id" AND b."Actor" = m."Target" AND b."Partition" = m."Partition"
                    AND b."Reference" = {first.Reference} AND b."Tenant" = {first.Tenant} AND b."Creation" = 1
                    AND ({first.CreatorSource?.BirthTableOid}::bigint IS NULL OR b.tableoid::bigint = {first.CreatorSource?.BirthTableOid}
                        AND m."Seq" = {first.CreatorSource?.Sequence}::bigint)
                    AND m."Id" = {first.Creator.InboxKey.Id} AND m."InboxScope" = 0 AND NOT m."Done"
                    AND m."KeepUntil" IS NULL AND m."EventMatch" IS NULL
                    AND m."Due" <= floor(extract(epoch from clock_timestamp()) * 1000)::bigint
                RETURNING m.*
            ), bound AS (
                UPDATE "Instances" i SET "FoundationReference" = b."Reference", "FoundationTenant" = b."Tenant",
                    "FoundationHeader" = {first.Header}, "State" = {family} || i."State", /*root-wire*/
                    "FoundationTerminalRevision" = CASE WHEN {finished} THEN {first.JournalRevision} ELSE NULL END,
                    "FoundationTerminalAt" = CASE WHEN {finished} THEN floor(extract(epoch from clock_timestamp()) * 1000)::bigint ELSE NULL END
                FROM "FoundationRootBirths" b JOIN consumed m ON b."Creator" = m."Id" AND b."Actor" = m."Target"
                WHERE b."Reference" = {first.Reference} AND b."Tenant" = {first.Tenant}
                    AND b."Actor" = {first.Creator.Target.Id} AND b."Creation" = 1 AND b."Creator" = {first.Creator.InboxKey.Id}
                    AND b."Fingerprint" = {fingerprint} AND i."Id" = {first.Creator.Target.Id}
                    AND i."Id" = b."Actor" AND i."Partition" = b."Partition"
                    AND i."Revision" = {first.JournalRevision} AND i."Status" = {(int)first.Row.Status} AND i."FoundationReference" IS NULL
                    AND (NOT {finished} OR NOT EXISTS (SELECT 1 FROM "Subscriptions" WHERE "Instance" = i."Id"))
                RETURNING i."Id"
            )
            SELECT consumed.* FROM consumed JOIN bound ON bound."Id" = consumed."Target"
            """, first.Wire)).AsNoTracking().ToListAsync(cancellationToken);
        if (candidates.Count != 1) return false;
        await EfStore.WriteRootListAsync(db, first.Creator.Target.Id, first.Header, cancellationToken);
        return first.MatchesCreator(PostgresRootAdmission.DecodeCreator(candidates[0], db.UsesRootChildren)) &&
            (first.ChildEffects is null || await first.ChildEffects.BindAsync(db, first.Tenant, cancellationToken));
    }
}
