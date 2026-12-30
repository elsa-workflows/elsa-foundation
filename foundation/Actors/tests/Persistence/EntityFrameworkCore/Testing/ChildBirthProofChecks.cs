using Elsa.Actors.Admissions;
using Elsa.Actors.Persistence.EntityFrameworkCore.Commits;
using Microsoft.EntityFrameworkCore;
using ActorCore = Elsa.Actors.Core;

namespace Elsa.Actors.Persistence.EntityFrameworkCore.Testing;

/// <summary>Builds child proofs from committed rows and the issuer of the same store.</summary>
public static class ChildBirthProofChecks
{
    private sealed record Birth(string Actor, string Fingerprint);

    public sealed record Ticket
    {
        internal Ticket(ActorCore.ActorRef reference, string issuance, FoundationChildIssuance body, byte[] fixtureKey) =>
            (Reference, Issuance, Body, FixtureKey) = (reference, issuance, body, fixtureKey);

        public ActorCore.ActorRef Reference { get; }
        public string Issuance { get; internal init; }
        internal FoundationChildIssuance Body { get; }
        internal byte[] FixtureKey { get; }

        public (int Partition, long Epoch) Fence() => Body.Fence();

        public Task<FoundationChildBirthProof> ConfirmAsync(Func<ActorDb> open, ActorCore.BoundScope scope, CancellationToken token) =>
            ActorOwners.ConfirmRootChildBirthAsync(open, scope, Reference, Issuance, token).AsTask();
    }

    public static async Task<string> ParentReferenceAsync(ActorDb db, string tenant, PendingChildBirth child, CancellationToken token)
    {
        var key = await ReadIssuerAsync(db, token);
        var issue = FoundationChildIssuance.Verify(key, tenant, child.Actor, child.Issuance)
            ?? throw new InvalidOperationException("The prepared child issuance cannot be authenticated in its physical store.");
        return FoundationRootCreator.ReferenceFor(key, tenant, new(issue.Parent, 1));
    }

    public static async Task<Ticket> ReadBirthAsync(Func<ActorDb> open, ActorCore.BoundScope scope, ActorCore.ActorRef parent,
        ActorCore.ActorRef child, long parentRevision, CancellationToken token)
    {
        await using var db = open();
        var parentBirth = await ReadAsync(db, scope, parent, token);
        var childBirth = await ReadAsync(db, scope, child, token);
        var body = new FoundationChildIssuance(scope.Tenant, parentBirth.Actor, parentBirth.Fingerprint,
            parentRevision, childBirth.Actor, childBirth.Fingerprint);
        return Issue(await ReadIssuerAsync(db, token), body, body.Fence());
    }

    public static async Task<Ticket> PlanAbsentAsync(Func<ActorDb> open, Ticket observed, long parentRevision, long ordinal,
        CancellationToken token, bool atCurrentEpoch = false)
    {
        var (partition, epoch) = observed.Fence();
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

    public static Ticket InvalidFingerprint(Ticket observed) => Issue(observed.FixtureKey,
        observed.Body with { ChildFingerprint = "v1:" + new string('F', 64) }, observed.Fence());

    public static Ticket InvalidSignature(Ticket observed) => observed with
    {
        Issuance = observed.Issuance[..^1] + (observed.Issuance[^1] == 'A' ? 'B' : 'A')
    };

    public static async Task<long> ReadEpochAsync(Func<ActorDb> open, Ticket planned, CancellationToken token)
    {
        await using var db = open();
        var (partition, _) = planned.Fence();
        return await db.Partitions.Where(row => row.Id == partition).Select(row => row.Epoch).SingleAsync(token);
    }

    // The existing host tests fabricate only the would-be issuance. Owners commit the actual lifecycle rows.
    private static Ticket Issue(byte[] key, FoundationChildIssuance body, (int Partition, long Epoch) fence)
    {
        var child = new ActorCore.ActorRef(FoundationRootCreator.ReferenceFor(key, body.Tenant, new(body.Child, 1)));
        return new(child, FoundationChildIssuance.Issue(key, body, new PartitionFence(fence.Partition, fence.Epoch, 0)), body, key);
    }

    private static Task<Birth> ReadAsync(ActorDb db, ActorCore.BoundScope scope, ActorCore.ActorRef actor, CancellationToken token) =>
        db.Database.SqlQuery<Birth>($"""
            SELECT "Actor", "Fingerprint" FROM "elsa_engine_root"
            WHERE "Tenant" = {scope.Tenant} AND "Reference" = {actor.Id} AND "Creation" = 1
            """).SingleAsync(token);

    private static async Task<byte[]> ReadIssuerAsync(ActorDb db, CancellationToken token) => (await StoreIssuer.ReadAsync(db, token)).Key;
}
