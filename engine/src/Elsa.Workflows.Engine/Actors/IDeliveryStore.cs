using System.Security.Cryptography;
using Elsa.Workflows.Engine.Durable;

namespace Elsa.Workflows.Engine.Actors;

/// <summary>
/// The part of an engine store that takes what comes from outside the owner of a workflow: starts, messages, operator commands, schedules,
/// events, retention and the reading of recorded values. <see cref="RootStartAdmission"/>, <see cref="ProtectedRootAdmission"/>,
/// <see cref="PreparedStartProofs"/>, <see cref="MessageAdmission"/>, <see cref="OperatorAdmission"/>, <see cref="RootSchedules"/>,
/// <see cref="EventAdmission"/>, <see cref="KeptEvents"/>, <see cref="EventStartAdmission"/>, <see cref="EventOutbox"/>,
/// <see cref="RootRetention"/> and <see cref="RecordedValues"/> hold the rules. A store only supplies transactions and rows, so the rules are
/// the same for every store.
/// </summary>
internal interface IDeliveryStore : IDeliveryStore<IDeliveryTransaction>
{
    /// <summary>Whether the store could not answer for a reason that passes, such as a database that is busy or restarts.</summary>
    bool IsTemporary(Exception error);
}

/// <summary>
/// Runs an admission against the part of the transaction it needs. A store with a wider transaction
/// can serve the same admission without opening another transaction.
/// </summary>
internal interface IDeliveryStore<out TTransaction>
{
    /// <summary>
    /// Runs <paramref name="work"/> in one transaction and commits it. An exception rolls the transaction back. A store may run the work again
    /// after it lost a lock or a race, so the work must not keep anything from an earlier run. A store that can reach the owners of the workflows
    /// wakes those that got a message after the commit. Without that they find it at their next poll.
    /// </summary>
    /// <param name="work">The work, which gets <paramref name="token"/>.</param>
    /// <param name="token">Bounds the work. Once it is cancelled, no commit begins.</param>
    /// <param name="readOnly">Whether the work writes nothing. The store then does not wait for the right to write.</param>
    /// <param name="caller">
    /// Bounds the commit, when that is not up to <paramref name="token"/>. So a commit that landed is not reported as refused.
    /// </param>
    Task<T> RunAsync<T>(Func<TTransaction, CancellationToken, Task<T>> work, CancellationToken token, bool readOnly = false,
        CancellationToken? caller = null);
}

/// <summary>
/// One open transaction on deliveries. Each group of rules sees only its own part of it. A read sees what others committed before it began.
/// </summary>
internal interface IDeliveryTransaction : IProtectedStartTransaction, IMessageTransaction, IOperatorTransaction, IRootScheduleTransaction,
    IRetentionTransaction, IEventTransaction, IKeptEventTransaction, IEventRegistrationTransaction, IEventOutboxTransaction,
    IRecordedValueTransaction;

/// <summary>What every group of rules reads of the store.</summary>
internal interface IStoreHeadTransaction
{
    /// <summary>The store's clock, in Unix milliseconds.</summary>
    Task<long> ReadClockAsync(CancellationToken token);

    /// <summary>What the store issues references and selections with.</summary>
    Task<RootIssuer> ReadIssuerAsync(CancellationToken token);
}

/// <summary>The secret and the partition count from which a store derives the references of its generated roots and the selections of its operators.</summary>
internal sealed record RootIssuer(byte[] Key, int PartitionCount)
{
    /// <summary>Every host of this store can open the same selections and pages.</summary>
    internal FoundationReadCursor CreateReadCursor() => new(HMACSHA256.HashData(Key, "elsa-preview/journal-cursor/1"u8));
}
