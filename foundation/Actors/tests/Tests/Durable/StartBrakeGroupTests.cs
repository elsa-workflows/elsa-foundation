using Elsa.Actors.Durable;
using Elsa.Actors.Partitions;
using Xunit;

namespace Elsa.Actors.Tests.Durable;

/// <summary>A host with an owner of the ordinary partitions and one of a group. Each begins 100 starts a second.</summary>
public sealed class StartBrakeGroupTests
{
    private const int Ordinary = 2, Behind = 500, Group = 1;
    private const string Owner = "host", GroupOwner = "host-group-1";
    private static readonly HashSet<int> OrdinaryPartitions = [0, 1];
    private static readonly HashSet<int> GroupPartitions = Partitions(Group);
    private readonly StartBrake _brake = new(new StandingClock());

    public StartBrakeGroupTests()
    {
        _brake.Elsewhere(new HashSet<int>(), Ordinary);
        Measure(Owner, OrdinaryPartitions);
        Measure(GroupOwner, GroupPartitions);
    }

    [Fact]
    public void A_group_that_is_behind_refuses_its_own_starts_and_no_others()
    {
        _brake.Counted(GroupOwner, GroupPartitions, Behind);

        Assert.True(_brake.IsBehind(Group));
        Assert.True(_brake.IsBehindEverywhere(Group));
        Assert.True(_brake.IsBehindAt(Ordinary));
        Assert.Throws<RootAdmissionRefused>(() => _brake.RequireRoom(Group));
        Assert.Throws<RootAdmissionRefused>(() => _brake.RequireRoomHere(Group));
        _brake.RequireRoom();
        _brake.RequireRoomHere();
        _brake.RequireRoomAt(0);
    }

    [Fact]
    public void Ordinary_work_that_is_behind_refuses_no_starts_of_a_group()
    {
        _brake.Counted(Owner, OrdinaryPartitions, Behind);

        Assert.True(_brake.IsBehindEverywhere());
        _brake.RequireRoom(Group);
        _brake.RequireRoomHere(Group);
        _brake.RequireRoomAt(Ordinary);
    }

    [Fact]
    public void Each_owner_publishes_how_long_a_start_of_its_own_group_would_wait()
    {
        _brake.Counted(GroupOwner, GroupPartitions, Behind);

        Assert.Equal(0, _brake.ToPublish(Owner));
        Assert.Equal(5_000, _brake.ToPublish(GroupOwner));
    }

    [Fact]
    public void Starts_that_wait_in_a_group_count_for_the_ordinary_owner_that_has_taken_it_over()
    {
        _brake.Counted(GroupOwner, new HashSet<int>(), 0);
        _brake.Counted(Owner, OrdinaryPartitions.Union(GroupPartitions).ToHashSet(), Behind - 1);
        Assert.False(_brake.IsBehind());

        _brake.Accepted(Ordinary);

        Assert.True(_brake.IsBehindEverywhere());
        Assert.True(_brake.IsBehindEverywhere(Group));
    }

    [Fact]
    public void A_group_whose_owners_are_behind_on_other_hosts_is_full_apart_from_the_others()
    {
        _brake.Counted(GroupOwner, new HashSet<int>(), 0);
        _brake.Elsewhere(GroupPartitions, Ordinary);

        Assert.True(_brake.IsBehindEverywhere(Group));
        Assert.False(_brake.IsBehindEverywhere());
        Assert.False(_brake.IsBehindEverywhere(Group + 1));
    }

    private void Measure(string owner, HashSet<int> partitions)
    {
        _brake.Counted(owner, partitions, 100);
        _brake.Worked(owner, TimeSpan.FromSeconds(1), 100);
    }

    private static HashSet<int> Partitions(int group)
    {
        var range = PartitionGroups.Range(group, Ordinary);
        return [.. Enumerable.Range(range.Lo, range.Count)];
    }

    private sealed class StandingClock : TimeProvider
    {
        public override long GetTimestamp() => 0;
    }
}
