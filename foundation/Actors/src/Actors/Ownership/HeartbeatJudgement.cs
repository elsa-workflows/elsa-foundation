namespace Elsa.Actors.Ownership;

/// <summary>
/// What a heartbeat's answer asks of a worker, as <see cref="HeartbeatAnswer.Judge"/> decided it
/// (<see cref="HeartbeatAnswers"/> defines the terms). The Worker carries it out.
/// </summary>
/// <param name="Retake">
/// The pending partitions the answer lists at their pending epoch, in the order the pending partitions were given:
/// the Worker takes them back.
/// </param>
/// <param name="Retired">
/// The pending partitions the answer does not list at their pending epoch and that were pending at that epoch when the
/// heartbeat was sent: they stop being pending.
/// </param>
/// <param name="Release">
/// The rows the answer lists for a partition the worker neither holds at that epoch nor keeps pending: the Worker
/// releases them at the listed epoch, except those another worker of its host claims.
/// </param>
/// <param name="Lost">The partitions the answer says are lost (<see cref="HeartbeatAnswer.Lost"/>): the Worker stands them down.</param>
internal sealed record HeartbeatJudgement(
    IReadOnlyList<int> Retake, IReadOnlyCollection<int> Retired, IReadOnlyList<PartitionFence> Release, IReadOnlyCollection<int> Lost);
