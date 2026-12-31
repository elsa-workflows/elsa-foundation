namespace Elsa.Actors.Ownership;

/// <summary>
/// What a worker notes just before its host sends the node's heartbeat, so that the answer can be judged against the
/// moment of the send (<see cref="HeartbeatAnswers"/> defines the terms).
/// </summary>
/// <param name="At">The time of the send on the worker's monotonic clock, in milliseconds.</param>
/// <param name="Generation">The worker's period of ownership at the send.</param>
/// <param name="Held">The partitions the worker held at the send, in ascending id, each at its epoch.</param>
/// <param name="Takes">How many takes the worker had started at the send.</param>
/// <param name="Taking">Whether a take of the worker was in flight at the send.</param>
/// <param name="PendingAtSend">The worker's pending partitions at the send, each with its epoch; null when it had none.</param>
internal sealed record HeartbeatSent(
    long At, long Generation, IReadOnlyList<PartitionFence> Held, long Takes, bool Taking, IReadOnlyDictionary<int, long>? PendingAtSend);
