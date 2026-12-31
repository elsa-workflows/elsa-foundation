namespace Elsa.Actors.Simulation;

/// <summary>Runs a sample model with a single owner and no injected faults.</summary>
public static class ReferenceRun
{
    public static (InstanceRow Row, IEnumerable<JournalRow> Journal) Run(IExecutionModel model, StartSpec start)
    {
        var time = 1_000_000L;
        var store = new InMemoryStore(1, () => time);
        var worker = new Worker("reference", 0, store, new WorkflowInstance([model]), new WorkerOptions { Monotonic = () => time });
        new DurableHost([worker]).ActivateAsync(0).AsTask().Wait();
        worker.PollAsync().Wait();
        var id = InstanceRef.In(0, "reference");
        worker.Post(new Message("start", id, Kinds.Start, Start: start), fresh: true);
        var published = new HashSet<string>(StringComparer.Ordinal);
        for (var round = 0; round < 200 && store.Instances.GetValueOrDefault(id.Id)?.Status is null or InstanceStatus.Running; round++)
        {
            worker.WokenAsync(null).AsTask().Wait();      // one pass that reads the inbox
            worker.RunAsync().AsTask().Wait();
            foreach (var s in store.Subscriptions.Where(s => s.Instance == id.Id).ToList())
                if (published.Add(s.Key)) EventRouting.PublishAsync(store, new EventRow(s.Key, "e-" + s.Key, null, time + 3_600_000)).AsTask().Wait();
            time += 1_000;
        }
        var row = store.Instances[id.Id];
        if (row.Status != InstanceStatus.Finished) throw new InvalidOperationException($"the reference run of {start.Definition} ended as {row.Status}");
        return (row, store.Journal.Values.Where(j => j.Instance == id.Id).OrderBy(j => j.Position));
    }
}
