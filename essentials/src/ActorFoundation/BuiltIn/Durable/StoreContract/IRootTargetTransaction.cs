using Kernel.Durable;

namespace Kernel.Foundation.Hosting;

/// <summary>One open transaction that puts a message in the inbox of an existing workflow.</summary>
internal interface IRootTargetTransaction
{
    /// <summary>The store's clock, in Unix milliseconds.</summary>
    Task<long> ReadClockAsync(CancellationToken token);

    /// <summary>
    /// The workflow that a reference names, or null. With <paramref name="exclusive"/>, others that ask the same wait until this
    /// transaction ends.
    /// </summary>
    Task<CreationAddress?> FindRootAsync(string tenant, string reference, bool exclusive, CancellationToken token);

    /// <summary>
    /// The workflow's committed checkpoint, or null when it has none or is retired. It does not change until the transaction ends.
    /// Only <paramref name="withHeader"/> reads its header.
    /// </summary>
    Task<RootTarget?> LockTargetAsync(CreationAddress root, string tenant, string reference, bool withHeader, CancellationToken token);

    /// <summary>Whether the workflow's first message still waits. It is not consumed until the transaction ends.</summary>
    Task<bool> LockPendingCreatorAsync(string reference, CancellationToken token);

    /// <summary>Puts the message in the workflow's inbox.</summary>
    Task EnqueueAsync(InboxRow row, CancellationToken token);
}

/// <summary>What a committed checkpoint says about the messages that fit it. A parked workflow has no terminal mark until it ends.</summary>
/// <param name="Header">The checkpoint's header, which a retention policy needs, or null when it was not read.</param>
internal sealed record RootTarget(InstanceStatus Status, bool Suspended, FoundationTerminalStamp? Terminal, FoundationParkMark? Park,
    bool Clearing, string? Header);

/// <summary>A message for an existing workflow, as its inbox stores it. A <paramref name="Due"/> of zero is due at once.</summary>
internal sealed record InboxRow(string Id, int Partition, string Target, string Kind, string Header, string? Payload, long Due, long KeepUntil,
    string? ReplyTo);
