namespace Elsa.Workflows.Engine.Actors;

/// <summary>One open transaction on messages.</summary>
internal interface IMessageTransaction : IRootTargetTransaction
{
    /// <summary>Whether a live receipt says that the workflow already got the message.</summary>
    Task<bool> HasMessageReceiptAsync(string reference, string digest, CancellationToken token);

    /// <summary>
    /// Adds a receipt that lives for <paramref name="windowMs"/> to the message that is enqueued next, and returns when it ends. Null when a
    /// live receipt already holds the message.
    /// </summary>
    Task<long?> TryAddMessageReceiptAsync(string reference, string digest, long windowMs, CancellationToken token);
}
