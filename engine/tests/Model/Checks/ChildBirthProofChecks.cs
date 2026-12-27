using Elsa.Workflows.Engine.Actors;
using Elsa.Workflows.Engine.Durable;
using Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;
using Elsa.Workflows.Engine.Partitions;
using Microsoft.EntityFrameworkCore;
using ActorCore = Elsa.Actors.Core;
using Contract = Elsa.Workflows.Engine.Contracts;

namespace Elsa.Workflows.Engine.Model.Checks;

internal static class ChildBirthProofChecks
{
    private sealed record Birth(string Actor, string Fingerprint);
    internal sealed record Ticket(ActorCore.ActorRef Reference, string Issuance, FoundationChildIssuance Body, byte[] FixtureKey)
    {
        internal Task<FoundationChildBirthProof> ConfirmAsync(Func<EngineDb> open, Contract.BoundScope scope, CancellationToken token) =>
            EfStore.ConfirmRootChildBirthAsync(open, scope, Reference, Issuance, token).AsTask();
    }

    internal static async Task<Ticket> ReadBirthAsync(Func<EngineDb> open, Contract.BoundScope scope, ActorCore.ActorRef parent,
        ActorCore.ActorRef child, long parentRevision, CancellationToken token)
    {
        await using var db = open();
        var parentBirth = await ReadAsync(db, scope, parent, token);
        var childBirth = await ReadAsync(db, scope, child, token);
        var body = new FoundationChildIssuance(scope.Tenant, parentBirth.Actor, parentBirth.Fingerprint,
            parentRevision, childBirth.Actor, childBirth.Fingerprint);
        return Issue(await ReadIssuerAsync(db, token), body, body.Fence());
    }

    internal static async Task<Ticket> PlanAbsentAsync(Func<EngineDb> open, Ticket observed, long parentRevision, long ordinal,
        CancellationToken token, bool atCurrentEpoch = false)
    {
        var (partition, epoch) = observed.Body.Fence();
        if (atCurrentEpoch)
        {
            await using var db = open();
            epoch = await db.Partitions.Where(row => row.Id == partition).Select(row => row.Epoch).SingleAsync(token);
        }
        return Issue(observed.FixtureKey, observed.Body with
        {
            Child = InstanceRef.ForChild(partition, partition, epoch, ordinal).Id,
            ParentRevision = parentRevision
        }, (partition, epoch));
    }

    internal static Ticket InvalidFingerprint(Ticket observed) => Issue(observed.FixtureKey,
        observed.Body with { ChildFingerprint = "v1:" + new string('F', 64) }, observed.Body.Fence());

    internal static Ticket InvalidSignature(Ticket observed) => observed with
    {
        Issuance = observed.Issuance[..^1] + (observed.Issuance[^1] == 'A' ? 'B' : 'A')
    };

    internal static async Task<long> ReadEpochAsync(Func<EngineDb> open, Ticket planned, CancellationToken token)
    {
        await using var db = open();
        var (partition, _) = planned.Body.Fence();
        return await db.Partitions.Where(row => row.Id == partition).Select(row => row.Epoch).SingleAsync(token);
    }

    // The existing host tests fabricate only the would-be issuance. Owners commit the actual lifecycle rows.
    private static Ticket Issue(byte[] key, FoundationChildIssuance body, (int Partition, long Epoch) fence)
    {
        var child = new ActorCore.ActorRef(FoundationRootCreator.ReferenceFor(key, body.Tenant, new(body.Child, 1)));
        return new(child, FoundationChildIssuance.Issue(key, body, new PartitionFence(fence.Partition, fence.Epoch, 0)), body, key);
    }

    private static Task<Birth> ReadAsync(EngineDb db, Contract.BoundScope scope, ActorCore.ActorRef actor, CancellationToken token) =>
        db.Database.SqlQuery<Birth>($"""
            SELECT "Actor", "Fingerprint" FROM "elsa_engine_root"
            WHERE "Tenant" = {scope.Tenant} AND "Reference" = {actor.Id} AND "Creation" = 1
            """).SingleAsync(token);

    private static async Task<byte[]> ReadIssuerAsync(EngineDb db, CancellationToken token) => (await StoreIssuer.ReadAsync(db, token)).Key;
}
