using Microsoft.EntityFrameworkCore;
using Contract = Kernel.Foundation.Contracts;
using static Kernel.EntityFramework.RootAdmissionWire;

namespace Kernel.EntityFramework;

internal sealed partial class SqliteRootAdmission
{
    private static async Task<string> InsertScheduleCreatorAsync(KernelDb db, string tenant, ScheduleRootKey key,
        string actorType, StartSpec specification, CancellationToken ct)
    {
        var issuer = await ReadIssuerAsync(db, ct);
        var creator = RootScheduleInventory.BuildCreator(key, tenant, specification, issuer.Key, issuer.Partitions, out var reference);
        var (header, payload) = EncodeCreator(creator);
        if (!FitsEnvelope(header, payload)) throw new MetadataLimitExceeded(nameof(specification), EfStore.RootContentBytes);
        var fingerprint = CreationProtocol.Fingerprint(creator.Start, creator.Kind, creator.Payload)!;
        RequireOne(await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "FoundationRootBirths" ("Tenant", "Reference", "Actor", "Partition", "Creation", "Creator", "Fingerprint")
            VALUES ({tenant}, {reference}, {creator.Target.Id}, {creator.Target.Partition}, 1, {creator.InboxKey.Id}, {fingerprint})
            """, ct));
        RequireOne(await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "FoundationScheduleRoots" ("Tenant", "Key", "Definition", "Reference", "ActorType")
            VALUES ({tenant}, {key.Key}, {key.Definition}, {reference}, {actorType})
            """, ct));
        await EnqueueAsync(db, creator.Target.Id, creator.Target.Partition, creator.InboxKey.Id, 0, creator.Kind, header,
            payload, due: null, keepUntil: null, replyTo: null, token: ct);
        return reference;
    }
}
