using Microsoft.EntityFrameworkCore;
using static Kernel.EntityFramework.EfStore;

namespace Kernel.EntityFramework;

internal sealed partial class PostgresRootCheckpointStatements
{
    // A faulted first turn of a child-capable root keeps its exact creator as consumed and opens the Park at the first revision.
    private static async Task<bool> BindCreatorParkAsync(KernelDb db, FirstRootCheckpoint park, CancellationToken token)
    {
        var creator = park.Creator;
        if (creator.Start is not { } start) return false;
        var parent = start.Parent;
        var effects = park.ChildEffects;
        // A detached creator has the issuing actor in the physical Sender but no attached Parent.
        if (creator.BindFoundationChild != (creator.Sender is not null) || creator.BindFoundationChild && !db.UsesRootChildren ||
            (parent is null ? !db.UsesRootAuthoredEvents || effects is not null
                : creator.Sender != parent || effects is null)) return false;
        var fingerprint = CreationProtocol.Fingerprint(creator.Start, creator.Kind, creator.Payload);
        if (fingerprint is null) return false;
        var family = RootStatePrefix(db);
        var retained = await db.Messages.FromSqlInterpolated(AddRootWire(db, $"""
            WITH kept AS (
                UPDATE "Messages" m SET "Done" = true, "Trial" = 0, "FoundationKeptBy" = {(short)ParkKeepReason.Consumed}
                FROM "FoundationRootBirths" b
                WHERE b."Actor" = m."Target" AND b."Partition" = m."Partition" AND b."Creator" = m."Id"
                    AND b."Tenant" = {park.Tenant} AND b."Reference" = {park.Reference} AND b."Creation" = 1
                    AND b."Fingerprint" = {fingerprint} AND m."Id" = {creator.InboxKey.Id} AND m."Target" = {creator.Target.Id}
                    AND m."InboxScope" = 0 AND (m."Due" = 0 OR
                        {parent}::text IS NULL AND m."Due" <= floor(extract(epoch from clock_timestamp()) * 1000)::bigint)
                    AND m."Sender" IS NOT DISTINCT FROM {creator.Sender}::text AND NOT m."Done"
                    AND m."KeepUntil" IS NULL AND m."ReplyTo" IS NOT DISTINCT FROM {creator.ReplyTo}::text
                    AND m."EventMatch" IS NULL AND m."FoundationKeptBy" IS NULL
                RETURNING m.*
            ), bound AS (
                UPDATE "Instances" i SET "FoundationReference" = {park.Reference}, "FoundationTenant" = {park.Tenant},
                    "FoundationHeader" = {park.Header}, "State" = {family} || i."State", /*root-wire*/
                    "FoundationParkAt" = floor(extract(epoch from clock_timestamp()) * 1000)::bigint,
                    "FoundationParkRevision" = {park.JournalRevision}
                FROM kept k
                WHERE i."Id" = k."Target" AND i."Partition" = k."Partition" AND i."Parent" IS NOT DISTINCT FROM {parent}::text
                    AND i."Revision" = {park.JournalRevision} AND i."Status" = {(int)InstanceStatus.Faulted} AND i."Fault" = {park.Row.Fault}
                    AND i."FoundationReference" IS NULL AND i."FoundationTerminalAt" IS NULL AND i."FoundationTerminalRevision" IS NULL
                RETURNING i."Id"
            )
            SELECT kept.* FROM kept JOIN bound ON bound."Id" = kept."Target"
            """, park.Wire)).AsNoTracking().ToListAsync(token);
        if (retained.Count == 1) await WriteRootListAsync(db, creator.Target.Id, park.Header, token);
        return retained is [var envelope] && park.MatchesCreator(PostgresRootAdmission.DecodeCreator(envelope, children: true)) &&
            (effects is null || await effects.BindAsync(db, park.Tenant, token));
    }
}
