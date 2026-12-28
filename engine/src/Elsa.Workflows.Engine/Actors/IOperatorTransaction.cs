using Elsa.Actors.Addressing;
using Elsa.Workflows.Engine.Durable;

namespace Elsa.Workflows.Engine.Actors;

/// <summary>One open transaction on operator commands.</summary>
internal interface IOperatorTransaction : IRootTargetTransaction
{
    /// <summary>The workflow that the operation's receipt names while it lives, or null.</summary>
    Task<string?> ReadCommandReceiptAsync(string tenant, string digest, CancellationToken token);

    /// <summary>Proof of the one delivery that parked the workflow at <paramref name="park"/>, or null when there is no such delivery.</summary>
    Task<string?> ReadFailedDeliveryAsync(string tenant, string reference, FoundationParkMark park, CancellationToken token);

    /// <summary>Whether at least <paramref name="limit"/> commands of the workflow wait with a caller on the line.</summary>
    Task<bool> HasHeldCallersAsync(CreationAddress root, int limit, CancellationToken token);

    /// <summary>
    /// Adds a receipt that lives for <paramref name="windowMs"/> to the command that is enqueued next, and returns when it ends. Null when a
    /// live receipt already holds the operation.
    /// </summary>
    Task<long?> TryAddCommandReceiptAsync(string tenant, string digest, string reference, long windowMs, CancellationToken token);
}
