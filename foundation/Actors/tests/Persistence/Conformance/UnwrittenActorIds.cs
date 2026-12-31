using Elsa.Actors.Simulation;

namespace Elsa.Actors.Persistence.Conformance;

/// <summary>Two workflows whose ids differ only in case, both still in memory only: each keeps its own state and its own job.</summary>
internal static class UnwrittenActorIds
{
    private sealed class Waiting : Model<List<string>>
    {
        public override string Key => "unwritten-ids";
        public readonly List<string> Entries = [];
        public override async ValueTask<object?> ExecuteJobAsync(SampleJob job, CancellationToken token)
        {
            Entries.Add(job.Instance.Id);
            await Task.Delay(Timeout.Infinite, token).ConfigureAwait(false);
            return null;
        }

        protected override void Turn(ITurn turn, List<string> state)
        {
            if (state.Count == 0) turn.StartJob("one");
            state.AddRange(turn.Inbox.Select(m => m.Id));
        }
    }

    internal static async Task Run(Context c)
    {
        var upper = new InstanceRef("0/Actor");
        var lower = new InstanceRef("0/actor");
        var model = new Waiting();
        var spec = new StartSpec(model.Key, "probe", Ephemeral: true, ShortWait: TimeSpan.FromMinutes(10));
        var worker = new Worker("unwritten-actors", 0, c.S, new WorkflowInstance([model]), new() { Lease = TimeSpan.FromMinutes(1) });
        await using (worker)
        {
            await new DurableHost([worker]).ActivateAsync(0);
            foreach (var m in new[] { new Message("first", upper, Kinds.Start, Start: spec),
                new Message("second", lower, Kinds.Start, Start: spec), new Message("third", lower, "ping") })
            {
                Context.That(worker.Post(m), "owner rejected the input of an unwritten actor");
                await worker.PollAsync();
                await worker.RunAsync();
            }
            Context.Equal(2, worker.Unwritten.Count(), "wrong number of unwritten actors");
            Context.That(model.Entries.Order(StringComparer.Ordinal).SequenceEqual([upper.Id, lower.Id]), "a job did not enter once for each actor");
            Context.That((await c.S.LoadAsync([upper.Id, lower.Id])).Count == 0, "test actor promoted early");
        }
        var rows = (await c.S.LoadAsync([upper.Id, lower.Id])).ToDictionary(row => row.Id, StringComparer.Ordinal);
        Context.Equal(2, rows.Count, "promotion lost an actor");
        Context.That(Json.Read<List<string>>(rows[upper.Id].State).SequenceEqual(["first"]) &&
            Json.Read<List<string>>(rows[lower.Id].State).SequenceEqual(["second", "third"]), "a workflow took the input of the other id");
        Context.That(rows.Values.All(row => DurableKeyJson.ReadKeys(row.Jobs!).SequenceEqual(["one"])), "a workflow lost its held job");
    }
}
