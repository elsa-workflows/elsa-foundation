namespace Elsa.Workflows.Engine.Simulation;

internal static class InboxRoundChecks
{
    private const int Limit = 4;

    internal static async Task Run(Action<bool, string> check)
    {
        Round(check);
        await Owner(check);
    }

    private static void Round(Action<bool, string> check)
    {
        var round = new InboxRound();
        var held = Held(0, 1, 2, 3, 4, 5, 6, 7);
        check(ReferenceEquals(round.Next(held), held), "the first poll reads every partition");
        round.Answered(held, held, Limit - 1, Limit);
        check(ReferenceEquals(round.Next(held), held), "a poll that comes back short is followed by one of every partition");

        round.Answered(held, held, Limit, Limit);
        check(Ids(round.Next(held)) == "0 1 2 3", "a full page halves what the next poll reads");
        Full(round, held);
        Full(round, held);
        check(Ids(round.Next(held)) == "0", "a stretch is halved down to one partition");
        Full(round, held);
        check(Ids(round.Next(held)) == "1", "one partition that fills a page has had its turn");

        Short(round, held, Limit / 2);
        check(Ids(round.Next(held)) == "2", "a stretch that brings half a page keeps its size, and the next one begins behind it");
        Short(round, held, 1);
        check(Ids(round.Next(held)) == "3 4", "a stretch that brings less than half a page is doubled");
        Short(round, held, 0);
        check(Ids(round.Next(held)) == "5 6 7 0", "the round goes on at the first partition after the last one");
        Short(round, held, 0);
        check(ReferenceEquals(round.Next(held), held), "a stretch of every partition is the whole set again");

        var fewer = Held(0, 4, 6);
        round.Answered(held, held, Limit, Limit);
        Full(round, held);
        check(Ids(round.Next(fewer)) == "4 6", "a stretch is cut from the partitions that the owner holds now");
        round.Clear();
        check(ReferenceEquals(round.Next(held), held), "a new period of ownership starts with every partition");

        var one = Held(3);
        round.Answered(one, one, Limit, Limit);
        check(Ids(round.Next(one)) == "3", "an owner of one partition reads it again");
    }

    /// <summary>One partition holds far more than the owner reads at once. A message in another partition is still read after a few polls.</summary>
    private static async Task Owner(Action<bool, string> check)
    {
        const int partitions = 8, backlog = 200;
        var store = new InMemoryStore(partitions, () => 1_700_000_000_000);
        var observed = new List<string>();
        var options = new WorkerOptions
        {
            Monotonic = () => 0, Partitions = partitions, PollLimit = Limit,
            OnObservedDelivery = row => observed.Add(row.Message.Id)
        };
        await using var owner = Worker.ForNode("inbox-round", store, new WorkflowInstance([]), options);
        await owner.GainSetAsync([.. Enumerable.Range(0, partitions)], default);
        await owner.RunAsync();

        for (var i = 0; i < backlog; i++)
            await store.AddAsync(new Message($"flood-{i}", InstanceRef.In(0, $"missing-{i}"), "work"));
        await store.AddAsync(new Message("quiet", InstanceRef.In(5, "missing-quiet"), "work"));
        for (var pass = 0; pass < 8 && !observed.Contains("quiet"); pass++)
        {
            await owner.WokenAsync(null);
            await owner.RunAsync();
        }
        check(observed.Contains("quiet") && observed.Count < backlog / 2,
            $"a message is read while another partition still holds a backlog (after {observed.Count - 1} of its {backlog} messages)");

        for (var pass = 0; pass < backlog && observed.Count <= backlog; pass++)
        {
            await owner.WokenAsync(null);
            await owner.RunAsync();
        }
        check(observed.Count == backlog + 1 && observed.Distinct().Count() == observed.Count, "every message of the backlog is read once");
    }

    private static void Full(InboxRound round, IReadOnlyList<PartitionFence> held) =>
        round.Answered(held, round.Next(held), Limit, Limit);

    private static void Short(InboxRound round, IReadOnlyList<PartitionFence> held, int messages) =>
        round.Answered(held, round.Next(held), messages, Limit);

    private static IReadOnlyList<PartitionFence> Held(params int[] partitions) => [.. partitions.Select(partition => new PartitionFence(partition, 1, 0))];

    private static string Ids(IReadOnlyList<PartitionFence> fences) => string.Join(" ", fences.Select(fence => fence.Partition));
}
