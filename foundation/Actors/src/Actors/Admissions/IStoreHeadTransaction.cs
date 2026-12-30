using System.Security.Cryptography;
using Elsa.Actors.Durable;

namespace Elsa.Actors.Admissions;

/// <summary>What every group of rules reads of the store.</summary>
[System.Diagnostics.CodeAnalysis.Experimental("ELSAEXP001")]
public interface IStoreHeadTransaction
{
    /// <summary>The store's clock, in Unix milliseconds.</summary>
    Task<long> ReadClockAsync(CancellationToken token);

    /// <summary>What the store issues references and selections with.</summary>
    Task<ActorIssuer> ReadIssuerAsync(CancellationToken token);
}

/// <summary>The secret and the partition count from which a store derives the references of its generated roots and the selections of its operators.</summary>
[System.Diagnostics.CodeAnalysis.Experimental("ELSAEXP001")]
public sealed class ActorIssuer(byte[] key, int partitionCount)
{
    internal byte[] Key { get; } = key;
    public int PartitionCount { get; } = partitionCount;

    /// <summary>Every host of this store can open the same selections and pages.</summary>
    public bool Matches(ActorIssuer other) =>
        PartitionCount == other.PartitionCount && CryptographicOperations.FixedTimeEquals(Key, other.Key);

    public PendingRootStart Prepare(PreparedRootStart stage, StartSpec spec) => PreparedStartRules.Offer(stage, spec, Key);

    public PreparedRootStart? Verify(Core.BoundScope scope, Core.ActorRef actor, string issuance) =>
        PreparedStartRules.Verify(Key, scope, actor, issuance);

    public FoundationReadCursor CreateReadCursor() => new(HMACSHA256.HashData(Key, "elsa-preview/journal-cursor/1"u8));
}
