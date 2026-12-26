namespace Elsa.Workflows.Engine.Simulation;

internal static class InboxRoundChecks
{
    private const int Limit = 4;

    internal static async Task Run(Action<bool, string> check)
    {
        Round(check);
        Lap(check);
        await Owner(check);
        await OldestFirst(check);
    }

    private static void Round(Action<bool, string> check)
    {
        var round = new InboxRound();
        var held = Held(0, 1, 2, 3, 4, 5, 6, 7);
        check(ReferenceEquals(round.Next(held), held), "the first poll reads every partition");
        check(!round.Answered(held, held, Limit - 1, Limit, news: true) && ReferenceEquals(round.Next(held), held),
            "a poll that comes back short has read everything: the owner waits to be woken, and then reads every partition again");

        check(round.Answered(held, held, Limit, Limit, news: true) && Ids(round.Next(held)) == "0 1 2 3",
            "a full page halves what the next poll reads, and the owner reads on without being woken");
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
        round.Answered(held, held, Limit, Limit, news: true);
        Full(round, held);
        check(Ids(round.Next(fewer)) == "4 6", "a stretch is cut from the partitions that the owner holds now");
        round.Clear();
        check(ReferenceEquals(round.Next(held), held), "a new period of ownership starts with every partition");

        var one = Held(3);
        check(round.Answered(one, one, Limit, Limit, news: true) && Ids(round.Next(one)) == "3", "an owner of one partition reads it on while a full page brings something new");
        check(!round.Answered(one, one, Limit, Limit, news: false), "and waits to be woken once a page brings nothing new");
    }

    /// <summary>One partition holds a page of messages that the owner knows already, and nothing else waits.</summary>
    private static void Lap(Action<bool, string> check)
    {
        var round = new InboxRound();
        var held = Held(0, 1, 2, 3, 4, 5, 6, 7);
        var (polls, ended) = Known(round, held);
        check(polls < 3 * held.Count && ended.Count == held.Count,
            $"an owner reads every partition to its end, and then waits to be woken (after {polls} polls)");
        check(Known(round, held).Polls == 1, "it reads one stretch when it reads again without being woken");
        round.Woken();
        (polls, ended) = Known(round, held);
        check(polls > 1 && ended.Count == held.Count, "a wake says that there may be something new anywhere: the owner reads every partition to its end again");

        // Reads as the owner does until the round tells it to wait. Returns the polls that it took, and the partitions that were read to their end.
        static (int Polls, HashSet<int> Ended) Known(InboxRound round, IReadOnlyList<PartitionFence> held)
        {
            var ended = new HashSet<int>();
            for (var polls = 1; ; polls++)
            {
                var stretch = round.Next(held);
                var full = stretch.Any(fence => fence.Partition == 0);
                if (!full || stretch.Count == 1) ended.UnionWith(stretch.Select(fence => fence.Partition));
                if (!round.Answered(held, stretch, full ? Limit : 0, Limit, news: false) || polls == 1_000) return (polls, ended);
            }
        }
    }

    /// <summary>One partition holds far more than the owner reads at once. A message in another partition is still read after a few polls.</summary>
    private static async Task Owner(Action<bool, string> check)
    {
        const int partitions = 8, backlog = 200;
        var store = new InMemoryStore(partitions, () => 1_700_000_000_000) { PollsByPartition = true };
        check(new Watchdog(TimeSpan.FromSeconds(10), _ => { }).Watch(store) is IPollsByPartition { PollsByPartition: true },
            "an owner also learns through the watchdog that its store fills a page partition by partition");
        var observed = new List<string>();
        var options = new WorkerOptions
        {
            Monotonic = () => 0, Partitions = partitions, PollLimit = Limit,
            OnObservedDelivery = row => observed.Add(row.Message.Id)
        };
        await using var owner = Worker.ForNode("inbox-round", store, new WorkflowInstance([]), options);
        await owner.GainSetAsync([.. Enumerable.Range(0, partitions)], default);
        await owner.RunAsync();

        await store.AddAsync(new Message("quiet", InstanceRef.In(5, "missing-quiet"), "work"));
        for (var i = 0; i < backlog; i++)
            await store.AddAsync(new Message($"flood-{i}", InstanceRef.In(0, $"missing-{i}"), "work"));
        check((await store.PollAsync(owner.Fences, TimeSpan.Zero, Limit)).Messages.All(row => row.Message.Target.Partition == 0),
            "a page of this store comes from the first partition that fills it, although the oldest message waits in another");
        await owner.WokenAsync(null);
        var passes = 0;
        for (; passes < 8 && !observed.Contains("quiet"); passes++) await owner.RunAsync();
        check(observed.Contains("quiet"),
            $"one wake is enough to read a message behind another partition's backlog (after {passes} passes and {observed.Count - 1} of its {backlog} messages)");

        for (var pass = 0; pass < backlog && owner.PassWanted; pass++) await owner.RunAsync();
        check(observed.Count == backlog + 1 && observed.Distinct().Count() == observed.Count && !owner.PassWanted,
            "the owner reads on without another wake until every message of the backlog is read once, and then asks for no further pass");
    }

    /// <summary>The same backlog in a store whose page holds the oldest messages of all partitions. Its owner reads all partitions with every poll.</summary>
    private static async Task OldestFirst(Action<bool, string> check)
    {
        const int partitions = 8, backlog = 200;
        var store = new InMemoryStore(partitions, () => 1_700_000_000_000);
        var observed = new List<string>();
        var options = new WorkerOptions
        {
            Monotonic = () => 0, Partitions = partitions, PollLimit = Limit,
            OnObservedDelivery = row => observed.Add(row.Message.Id)
        };
        await using var owner = Worker.ForNode("oldest-first", store, new WorkflowInstance([]), options);
        await owner.GainSetAsync([.. Enumerable.Range(0, partitions)], default);
        await owner.RunAsync();

        var sent = new List<string>();
        for (var i = 0; i < backlog; i++)
        {
            sent.Add($"message-{i}");
            await store.AddAsync(new Message(sent[^1], InstanceRef.In(i % 3 == 0 ? 5 : 0, $"missing-{i}"), "work"));
        }
        await owner.WokenAsync(null);
        for (var pass = 0; pass < backlog && owner.PassWanted; pass++) await owner.RunAsync();
        check(observed.SequenceEqual(sent) && !owner.PassWanted,
            "the owner of a store that reads oldest first reads every message in the order of its arrival, whatever its partition");
    }

    private static void Full(InboxRound round, IReadOnlyList<PartitionFence> held) =>
        round.Answered(held, round.Next(held), Limit, Limit, news: true);

    private static void Short(InboxRound round, IReadOnlyList<PartitionFence> held, int messages) =>
        round.Answered(held, round.Next(held), messages, Limit, news: messages > 0);

    private static IReadOnlyList<PartitionFence> Held(params int[] partitions) => [.. partitions.Select(partition => new PartitionFence(partition, 1, 0))];

    private static string Ids(IReadOnlyList<PartitionFence> fences) => string.Join(" ", fences.Select(fence => fence.Partition));
}
