using Elsa.Actors.Addressing;
using Elsa.Actors.Durable;
using Elsa.Actors.Ownership;
using Elsa.Actors.Partitions;
using Xunit;

namespace Elsa.Actors.Tests.Partitions;

/// <summary>Nodes that share eight ordinary partitions, and in most tests one group behind them. A second passes at a time.</summary>
public sealed class PartitionGroupTests
{
    private const int Ordinary = 8;
    private static readonly TimeSpan Lease = TimeSpan.FromSeconds(10), Window = TimeSpan.FromSeconds(3);

    private readonly List<Node> _nodes = [];
    private InMemoryStore _store;
    private long _now = 1_000_000;
    private Task _turn = Task.CompletedTask;     // what a pass over a partition waits for

    public PartitionGroupTests() => _store = NewStore(groups: 1);

    [Theory]
    [InlineData("host-1", 0)]
    [InlineData("host-1-local-3", 0)]
    [InlineData("host-1-group-2", 2)]
    [InlineData("my-group-host-group-1", 1)]
    [InlineData("my-group-host", 0)]
    [InlineData("host-group-0", 0)]
    [InlineData("host-group-5", 0)]
    [InlineData("host-1-local-3-group-2", 2)]
    public void The_name_of_a_node_tells_which_group_it_serves(string node, int group) =>
        Assert.Equal(group, PartitionGroups.ServedBy(node));

    [Fact]
    public void A_database_has_no_more_partitions_than_an_address_can_name()
    {
        Assert.Equal(1_280, PartitionGroups.Total(1_024, PartitionGroups.RoomBehind(1_024)));
        Assert.Equal(1, PartitionGroups.RoomBehind(4_000));
        Assert.Equal(0, PartitionGroups.RoomBehind(4_096));
    }

    [Fact]
    public async Task Every_node_takes_a_share_of_its_own_partitions_only()
    {
        await JoinAsync("a", "b", "c-group-1", "d-group-1");

        await PassAsync(seconds: 5);

        Assert.Equal((4, 0), Held("a"));
        Assert.Equal((4, 0), Held("b"));
        Assert.Equal((0, 32), Held("c-group-1"));
        Assert.Equal((0, 32), Held("d-group-1"));
    }

    [Fact]
    public async Task Ordinary_nodes_take_a_group_over_once_no_node_has_served_it_for_a_lease()
    {
        await JoinAsync("a", "b");

        await PassAsync(seconds: 9);
        Assert.Equal((4, 0), Held("a"));

        await PassAsync(seconds: 4);
        Assert.Equal((4, 32), Held("a"));
        Assert.Equal((4, 32), Held("b"));
    }

    [Fact]
    public async Task Ordinary_nodes_give_a_group_back_when_a_node_that_serves_it_joins()
    {
        await JoinAsync("a", "b");
        await PassAsync(seconds: 15);

        await JoinAsync("c-group-1");
        await PassAsync(seconds: 3);

        Assert.Equal((4, 0), Held("a"));
        Assert.Equal((4, 0), Held("b"));
        Assert.Equal((0, 64), Held("c-group-1"));
    }

    [Fact]
    public async Task A_busy_partition_does_not_keep_the_rest_of_the_group_back()
    {
        await JoinAsync("a");
        await PassAsync(seconds: 15);
        var turn = new TaskCompletionSource();
        _turn = turn.Task;
        var pass = _nodes[0].Runtime.PassAsync(Ordinary + 5).AsTask();

        await JoinAsync("b-group-1");
        await PassAsync(seconds: 3);
        Assert.Equal((8, 1), Held("a"));

        turn.SetResult();
        await pass;
        await PassAsync(seconds: 2);
        Assert.Equal((0, 64), Held("b-group-1"));
    }

    [Fact]
    public async Task A_group_that_was_taken_over_is_shared_at_once_with_an_ordinary_node_that_joins()
    {
        await JoinAsync("a");
        await PassAsync(seconds: 15);

        await JoinAsync("b");
        await PassAsync(seconds: 3);

        Assert.Equal((4, 32), Held("a"));
        Assert.Equal((4, 32), Held("b"));
    }

    [Fact]
    public async Task The_last_node_of_a_group_that_dies_loses_its_partitions_to_the_ordinary_nodes()
    {
        await JoinAsync("a", "b-group-1", "c-group-1");
        await PassAsync(seconds: 5);

        Kill("c-group-1");
        await PassAsync(seconds: 15);
        Assert.Equal((8, 0), Held("a"));
        Assert.Equal((0, 64), Held("b-group-1"));

        Kill("b-group-1");
        await PassAsync(seconds: 25);
        Assert.Equal((8, 64), Held("a"));
    }

    [Fact]
    public async Task A_group_whose_only_host_restarts_stays_free_for_it()
    {
        await JoinAsync("a", "b-group-1");
        await PassAsync(seconds: 15);

        await StopAsync("b-group-1");
        await PassAsync(seconds: 9);
        Assert.Equal((8, 0), Held("a"));

        await JoinAsync("c-group-1");
        await PassAsync(seconds: 1);
        Assert.Equal((0, 64), Held("c-group-1"));
    }

    [Fact]
    public async Task Nodes_of_a_group_never_take_ordinary_partitions()
    {
        await JoinAsync("a-group-1");

        await PassAsync(seconds: 30);

        Assert.Equal((0, 64), Held("a-group-1"));
    }

    [Fact]
    public async Task A_node_that_runs_since_before_a_group_was_added_takes_it_over_too()
    {
        _store = NewStore(groups: 0);
        await JoinAsync("a");
        await PassAsync(seconds: 20);
        Assert.Equal((8, 0), Held("a"));

        AddGroup();
        await PassAsync(seconds: 5);

        Assert.Equal((8, 64), Held("a"));
    }

    [Theory]
    [MemberData(nameof(Seeds))]
    public async Task Whatever_joins_or_dies_every_partition_ends_with_a_node_that_should_hold_it(int seed)
    {
        const int groups = 2;
        var random = new Random(seed);
        _store = NewStore(groups);
        await JoinAsync("first");
        for (var step = 0; step < 25; step++)
        {
            var running = _nodes.Where(node => node.Name != "first").ToList();
            if (random.Next(2) == 0 || running.Count == 0)
                await JoinAsync($"{step}{(random.Next(3) is > 0 and var group ? $"-group-{group}" : "")}");
            else if (random.Next(2) == 0) Kill(running[random.Next(running.Count)].Name);
            else await StopAsync(running[random.Next(running.Count)].Name);
            await PassAsync(random.Next(12));
        }

        await PassAsync(seconds: 30);

        for (var group = 0; group <= groups; group++)
        {
            var serving = _nodes.Where(node => PartitionGroups.ServedBy(node.Name) == group).Select(node => node.Name).ToHashSet();
            if (serving.Count == 0) serving = [.. _nodes.Where(node => PartitionGroups.ServedBy(node.Name) == 0).Select(node => node.Name)];
            var range = PartitionGroups.Range(group, Ordinary);
            var owners = _store.Partitions[range.Lo..range.Hi].Select(row => row.Owner!).ToList();
            Assert.All(owners, owner => Assert.Contains(owner, serving));
            Assert.All(owners.CountBy(owner => owner), held => Assert.True(held.Value <= (range.Count + serving.Count - 1) / serving.Count));
        }
    }

    public static TheoryData<int> Seeds => [.. Enumerable.Range(0, 200)];

    private InMemoryStore NewStore(int groups) => new(PartitionGroups.Total(Ordinary, groups), () => _now);

    // The rows of this store never change in number, so its content moves to a larger one.
    private void AddGroup()
    {
        var before = _store;
        _store = NewStore(groups: 1);
        foreach (var (name, row) in before.Nodes) _store.Nodes[name] = row;
        before.Partitions.CopyTo(_store.Partitions, 0);
    }

    private async Task JoinAsync(params string[] names)
    {
        foreach (var name in names)
        {
            var runtime = new PartitionRuntime(name, _store, Ordinary, Window, groups: 2);
            await runtime.StartAsync(new Host(this, name));
            _nodes.Add(new(name, runtime));
        }
    }

    private void Kill(string name) => _nodes.RemoveAll(node => node.Name == name);

    private async Task StopAsync(string name)
    {
        await _nodes.Single(node => node.Name == name).Runtime.StopAsync();
        Kill(name);
    }

    private async Task PassAsync(int seconds)
    {
        for (var second = 0; second < seconds; second++)
        {
            foreach (var (_, runtime) in _nodes)
            {
                await runtime.HeartbeatAsync();
                await runtime.BalanceAsync();
            }
            _now += 1_000;
        }
    }

    private (int Ordinary, int Group) Held(string name) =>
        (_store.Partitions[..Ordinary].Count(row => row.Owner == name), _store.Partitions[Ordinary..].Count(row => row.Owner == name));

    private sealed record Node(string Name, PartitionRuntime Runtime);

    /// <summary>Takes and releases partitions in the store, and has no work in them.</summary>
    private sealed class Host(PartitionGroupTests cluster, string name) : IScopeHost, INodeLeaseHost, IScopeSetRelease
    {
        public TimeSpan? NodeLease => Lease;
        public bool SupportsSetRelease => true;

        public async ValueTask<IScopeActivation?> ActivateAsync(int scope, CancellationToken cancellationToken) =>
            await cluster._store.TakeAsync(scope, name, Lease, cancellationToken) is { } taken ? new Scope(cluster, scope, taken.Epoch) : null;

        public async ValueTask<ClusterView?> HeartbeatAsync(TimeSpan window, CancellationToken cancellationToken) =>
            (await cluster._store.NodeHeartbeatAsync(name, Lease, window, cancellationToken)).Cluster;

        public async ValueTask ReleaseAsync(IReadOnlyList<IScopeActivation> activations, CancellationToken cancellationToken)
        {
            foreach (var activation in activations) await activation.DisposeAsync();
        }

        public ValueTask<IReadOnlyCollection<int>> PassAsync(CancellationToken cancellationToken) => new([]);
    }

    private sealed class Scope(PartitionGroupTests cluster, int scope, long epoch) : IScopeActivation
    {
        int IScopeActivation.Scope => scope;
        public bool Active { get; private set; } = true;
        public ValueTask WokenAsync(InstanceRef? actor, CancellationToken cancellationToken) => default;

        public async ValueTask<TimeSpan?> RunAsync(CancellationToken cancellationToken)
        {
            await cluster._turn;
            return null;
        }

        public async ValueTask DisposeAsync()
        {
            Active = false;
            await cluster._store.ReleaseAsync(scope, epoch);
        }
    }
}
