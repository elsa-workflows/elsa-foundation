using Elsa.Actors.Addressing;
using Elsa.Actors.Durable;
using Elsa.Actors.Instances;
using Elsa.Actors.Partitions;
using Xunit;

namespace Elsa.Actors.Tests.Instances;

public sealed class InstanceCacheTests
{
    private const int NoLimit = int.MaxValue;
    private readonly InstanceCache _instances = new(Flaw.None);

    // ---- kept by id ----

    [Fact]
    public void A_kept_slot_is_found_by_its_id_among_all_and_in_a_loop()
    {
        var first = Loaded("orders/1", used: 1);
        var second = Loaded("orders/2", used: 2);

        Assert.Same(first, _instances.ById["orders/1"]);
        Assert.Same(second, _instances.ById["orders/2"]);
        Assert.Equal([first, second], _instances.All);
        var seen = new List<(string, Slot)>();
        foreach (var (id, slot) in _instances) seen.Add((id, slot));
        Assert.Equal([("orders/1", first), ("orders/2", second)], seen);
    }

    [Fact]
    public void A_slot_cannot_be_kept_under_an_id_that_has_one()
    {
        var kept = Loaded("orders/1", used: 1);

        Assert.Throws<ArgumentException>(() => _instances.Add("orders/1", new Slot()));

        Assert.Same(kept, Assert.Single(_instances.All));
    }

    [Fact]
    public void Ids_that_differ_only_in_case_are_two_instances()
    {
        var lower = Loaded("orders/1", used: 1);
        var upper = Loaded("ORDERS/1", used: 2);

        Assert.Same(lower, _instances.ById["orders/1"]);
        Assert.Same(upper, _instances.ById["ORDERS/1"]);
        Assert.Equal(2, _instances.All.Count);
    }

    // ---- a slot leaves ----

    [Fact]
    public void Removing_takes_away_only_the_slot_kept_under_exactly_that_id()
    {
        Loaded("orders/1", used: 1);
        var other = Loaded("orders/2", used: 2);

        _instances.Remove("ORDERS/1");
        Assert.Equal(2, _instances.All.Count);

        _instances.Remove("orders/1");
        Assert.Same(other, Assert.Single(_instances.All));
    }

    // ---- eviction ----

    [Fact]
    public void Evictable_instances_within_both_limits_stay()
    {
        Loaded("orders/1", used: 1);
        Loaded("orders/2", used: 2, InstanceStatus.Finished);

        Assert.Equal(0, _instances.Evict(maxInstances: 2, maxEndedInstances: 1));

        Assert.Equal(["orders/1", "orders/2"], Ids());
    }

    [Fact]
    public void Above_the_limit_the_instances_used_longest_ago_go()
    {
        Loaded("orders/1", used: 30);
        Loaded("orders/2", used: 10);
        Loaded("orders/3", used: 20);
        Loaded("orders/4", used: 40);

        Assert.Equal(2, _instances.Evict(maxInstances: 2, maxEndedInstances: NoLimit));

        Assert.Equal(["orders/1", "orders/4"], Ids());
    }

    /// <summary>Instances that a start made and that took no turn yet: the only ones the Worker gives the same time of use.</summary>
    [Fact]
    public void Of_instances_that_were_never_used_the_one_kept_first_goes()
    {
        Keep("orders/1", new Slot { Loaded = true });
        Keep("orders/2", new Slot { Loaded = true });
        Keep("orders/3", new Slot { Loaded = true });

        Assert.Equal(1, _instances.Evict(maxInstances: 2, maxEndedInstances: NoLimit));

        Assert.Equal(["orders/2", "orders/3"], Ids());
    }

    [Fact]
    public void Ended_instances_above_their_limit_go_whatever_room_the_limit_for_all_leaves()
    {
        Loaded("orders/1", used: 30, InstanceStatus.Finished);
        Loaded("orders/2", used: 10, InstanceStatus.Faulted);
        Loaded("orders/3", used: 20, InstanceStatus.Cancelled);
        Loaded("orders/4", used: 5);

        Assert.Equal(2, _instances.Evict(maxInstances: NoLimit, maxEndedInstances: 1));

        Assert.Equal(["orders/1", "orders/4"], Ids());
    }

    [Fact]
    public void A_retired_predecessor_counts_as_ended_and_an_instance_without_a_row_does_not()
    {
        Keep("orders/1", new Slot { Loaded = true, Used = 1, Row = Row("orders/1", InstanceStatus.Running) with { Retired = true } });
        Keep("orders/2", new Slot { Loaded = true, Used = 2 });

        Assert.Equal(1, _instances.Evict(maxInstances: NoLimit, maxEndedInstances: 0));

        Assert.Equal(["orders/2"], Ids());
    }

    [Fact]
    public void The_ended_instances_that_went_no_longer_count_towards_the_limit_for_all()
    {
        Loaded("orders/1", used: 40, InstanceStatus.Finished);
        Loaded("orders/2", used: 50, InstanceStatus.Finished);
        Loaded("orders/3", used: 10);
        Loaded("orders/4", used: 20);

        Assert.Equal(1, _instances.Evict(maxInstances: 3, maxEndedInstances: 1));

        Assert.Equal(["orders/2", "orders/3", "orders/4"], Ids());
    }

    [Fact]
    public void An_ended_instance_within_its_limit_goes_like_any_other_when_it_was_used_longest_ago()
    {
        Loaded("orders/1", used: 10, InstanceStatus.Finished);
        Loaded("orders/2", used: 20);

        Assert.Equal(1, _instances.Evict(maxInstances: 1, maxEndedInstances: 1));

        Assert.Equal(["orders/2"], Ids());
    }

    [Theory]
    [InlineData("not loaded yet")]
    [InlineData("a turn or commit in flight")]
    [InlineData("a message waits for it")]
    [InlineData("a caller waits for its output")]
    [InlineData("its row is in memory only")]
    [InlineData("a detached turn is in flight")]
    public void An_instance_in_use_stays_and_does_not_count_towards_the_limit(string use)
    {
        InUse("orders/1", use);
        Loaded("orders/2", used: 20);

        Assert.Equal(0, _instances.Evict(maxInstances: 1, maxEndedInstances: NoLimit));

        Assert.Equal(["orders/1", "orders/2"], Ids());
    }

    // ---- the mutation the simulation must catch ----

    [Fact]
    public void With_the_evict_busy_mutation_an_instance_with_a_turn_in_flight_is_evicted()
    {
        var instances = new InstanceCache(Flaw.EvictBusy);
        instances.Add("orders/1", new Slot { Loaded = true, Busy = true, Used = 1, Row = Row("orders/1", InstanceStatus.Running) });

        Assert.Equal(1, instances.Evict(maxInstances: 0, maxEndedInstances: NoLimit));
    }

    [Fact]
    public void Another_mutation_does_not_evict_an_instance_with_a_turn_in_flight()
    {
        var instances = new InstanceCache(~Flaw.EvictBusy);
        instances.Add("orders/1", new Slot { Loaded = true, Busy = true, Used = 1, Row = Row("orders/1", InstanceStatus.Running) });

        Assert.Equal(0, instances.Evict(maxInstances: 0, maxEndedInstances: NoLimit));
    }

    private Slot Keep(string id, Slot slot)
    {
        _instances.Add(id, slot);
        return slot;
    }

    /// <summary>The slot of an instance whose row was read, with nothing in flight and nothing waiting.</summary>
    private Slot Loaded(string id, long used, InstanceStatus status = InstanceStatus.Running) =>
        Keep(id, new Slot { Loaded = true, Used = used, Row = Row(id, status) });

    /// <summary>A running instance that was used longest ago, so only its use keeps it.</summary>
    private void InUse(string id, string use)
    {
        var slot = Loaded(id, used: 1);
        switch (use)
        {
            case "not loaded yet": (slot.Loaded, slot.Row) = (false, null); break;
            case "a turn or commit in flight": slot.Busy = true; break;
            case "a message waits for it": slot.Inbox.Add(new Delivery(new Message("paid", new InstanceRef(id), "signal").AsIssued(), seq: 1)); break;
            case "a caller waits for its output": slot.Replies.Add(new LiveReplyRoute("caller", Tenant: null)); break;
            case "its row is in memory only": slot.Unwritten = true; break;
            case "a detached turn is in flight": slot.DetachedAuthoredTurn = true; break;
            default: throw new ArgumentOutOfRangeException(nameof(use), use, null);
        }
    }

    private string[] Ids() => _instances.ById.Keys.ToArray();

    private static InstanceRow Row(string id, InstanceStatus status) => new(id, "model", "definition", status, "{}", Revision: 3, Parent: null, Creation: 1);
}
