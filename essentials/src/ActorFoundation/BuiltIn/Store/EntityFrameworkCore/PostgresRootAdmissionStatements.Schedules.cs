using Microsoft.EntityFrameworkCore;
using static Kernel.EntityFramework.PostgresRootAdmission;
using static Kernel.EntityFramework.RootAdmissionWire;

namespace Kernel.EntityFramework;

internal sealed partial class PostgresRootAdmissionStatements
{
    internal override async Task<(RootStartWrite Write, string Reference)> WriteScheduleCreatorAsync(KernelDb db, string tenant,
        ScheduleRootKey key, string actorType, StartSpec specification, RootIssuer issuer, CancellationToken cancellationToken)
    {
        var creator = RootScheduleInventory.BuildCreator(key, tenant, specification, issuer.Key, issuer.Partitions, out var reference);
        var (header, payload) = EncodeCreator(creator);
        if (!FitsEnvelope(header, payload)) throw new MetadataLimitExceeded(nameof(specification), EfStore.RootContentBytes);
        var fingerprint = CreationProtocol.Fingerprint(creator.Start, creator.Kind, creator.Payload)!;
        var result = (await db.Database.SqlQuery<RootStartWrite>($"""
            WITH claimed AS (
                INSERT INTO "FoundationScheduleRoots" ("Tenant", "Key", "Definition", "Reference", "ActorType")
                VALUES ({tenant}, {key.Key}, {key.Definition}, {reference}, {actorType})
                ON CONFLICT ("Tenant", "Key") DO NOTHING RETURNING "Reference"
            ), birth AS (
                INSERT INTO "FoundationRootBirths" ("Tenant", "Reference", "Actor", "Partition", "Creation", "Creator", "Fingerprint")
                SELECT {tenant}, "Reference", {creator.Target.Id}, {creator.Target.Partition}, 1, {creator.InboxKey.Id}, {fingerprint}
                FROM claimed
                RETURNING "Actor", "Partition", "Creator"
            ), creator AS (
                INSERT INTO "Messages" ("Id", "InboxScope", "Target", "Partition", "Kind", "Due", "Payload", "Start",
                    "Done", "Seen", "Attempts", "Trial", "JobGeneration")
                SELECT birth."Creator", 0, birth."Actor", birth."Partition", {creator.Kind}, 0, {payload}::text, {header},
                    false, 0, 0, 0, 0 FROM birth
                RETURNING "Id"
            )
            SELECT EXISTS (SELECT 1 FROM claimed) AS "Claimed",
                EXISTS (SELECT 1 FROM creator) AS "Enqueued"
            """).ToListAsync(cancellationToken)).Single();
        return (result, reference);
    }
}
