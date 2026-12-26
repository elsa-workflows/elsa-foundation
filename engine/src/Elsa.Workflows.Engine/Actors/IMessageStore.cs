namespace Elsa.Workflows.Engine.Actors;

/// <summary>
/// Messages that callers send to one workflow. <see cref="MessageAdmission"/> holds the rules; a store supplies transactions and rows.
/// An exception rolls a transaction back. A store may run the work again after it lost a lock, so the work must not keep anything from
/// an earlier run.
/// </summary>
internal interface IMessageStore
{
    /// <summary>
    /// Runs <paramref name="work"/> in one transaction and commits it. With <paramref name="readOnly"/> the work writes nothing and the
    /// store does not wait for the right to write.
    /// </summary>
    Task<T> RunAsync<T>(Func<IMessageTransaction, CancellationToken, Task<T>> work, bool readOnly, CancellationToken token);
}

/// <summary>One open transaction on messages.</summary>
internal interface IMessageTransaction : IRootTargetTransaction
{
    /// <summary>Whether a live receipt says that the workflow already got the message.</summary>
    Task<bool> HasReceiptAsync(string reference, string digest, CancellationToken token);

    /// <summary>
    /// Adds a receipt that lives for <paramref name="windowMs"/> to the message that is enqueued next, and returns when it ends. Null when a
    /// live receipt already holds the message.
    /// </summary>
    Task<long?> TryAddReceiptAsync(string reference, string digest, long windowMs, CancellationToken token);
}
