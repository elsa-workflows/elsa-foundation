using Elsa.Actors.Simulation;

namespace Elsa.Actors.Persistence.Conformance;

/// <summary>Runs the same sequence workload used by the cost checks for the command text measurements.</summary>
public sealed class SequenceOwner(IWorkerStore store)
{
    private readonly Worker _owner = new("owner", 0, store, new WorkflowInstance(Stress.Models()),
        new WorkerOptions { Lease = TimeSpan.FromHours(1), Partitions = 8 });
    public static string Durable => Sequence.Durable;
    public static string Balanced => Sequence.Balanced;

    public async Task StartAsync()
    {
        await new DurableHost([_owner]).ActivateAsync(_owner.Partition);
        await _owner.PollAsync();
    }

    public void Post(string id, InstanceRef target, int length, string mode) =>
        _owner.Post(new Message(id, target, Kinds.Start, Start: Sequence.Spec(length, mode)), fresh: true);

    public Task DrainAsync() => Cost.Drain(_owner, poll: false);
}
