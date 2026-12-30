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
    public void An_id_that_is_no_alias_resolves_to_itself()
    {
        Loaded("orders/1", used: 1);

        Assert.Equal("orders/1", _instances.Canonical("orders/1"));
        Assert.Equal("orders/unknown", _instances.Canonical("orders/unknown"));
    }

    // ---- the store knows an instance under another id ----

    [Fact]
    public void A_slot_the_store_knows_under_the_id_it_was_asked_for_stays_as_it_is()
    {
        var source = Asked("orders/1");

        var slot = _instances.Redirect("orders/1", "orders/1", source);

        Assert.Same(source, slot);
        Assert.Same(source, _instances.ById["orders/1"]);
        Assert.Null(source.Aliases);
        Assert.Equal("orders/1", _instances.Canonical("orders/1"));
    }

    [Fact]
    public void A_slot_the_store_knows_under_another_id_moves_there_and_the_id_asked_for_becomes_its_alias()
    {
        var source = Asked("ORDERS/1");

        var slot = _instances.Redirect("ORDERS/1", "orders/1", source);

        Assert.Same(source, slot);
        Assert.Same(source, Assert.Single(_instances.ById).Value);
        Assert.Same(source, _instances.ById["orders/1"]);
        Assert.Equal("orders/1", _instances.Canonical("ORDERS/1"));
        Assert.Equal(["ORDERS/1"], source.Aliases);
    }

    /// <summary>
    /// The Worker goes through the slots in the order of the dictionary, so where a moved slot lands is behaviour:
    /// it is added under the store's id before the id asked for is removed, which puts it behind the slots kept here.
    /// </summary>
    [Fact]
    public void A_slot_that_moves_to_the_stores_id_comes_after_the_slots_that_were_kept()
    {
        Loaded("orders/0", used: 1);
        var source = Asked("ORDERS/1");
        Loaded("orders/2", used: 2);

        _instances.Redirect("ORDERS/1", "orders/1", source);

        Assert.Equal(["orders/0", "orders/2", "orders/1"], Ids());
    }

    [Fact]
    public void A_redirect_to_an_id_that_has_a_slot_returns_that_slot_and_drops_the_one_asked_for()
    {
        var kept = Loaded("orders/1", used: 1);
        var source = Asked("ORDERS/1");

        var slot = _instances.Redirect("ORDERS/1", "orders/1", source);

        Assert.Same(kept, slot);
        Assert.Same(kept, Assert.Single(_instances.ById).Value);
        Assert.Equal("orders/1", _instances.Canonical("ORDERS/1"));
        Assert.Equal(["ORDERS/1"], kept.Aliases);
    }

    [Fact]
    public void The_aliases_of_a_redirected_slot_become_aliases_of_the_slot_that_is_kept()
    {
        var kept = Loaded("orders/1", used: 1);
        var source = Asked("Orders/1");
        _instances.Redirect("ORDERS/1", "Orders/1", Asked("ORDERS/1"));

        _instances.Redirect("Orders/1", "orders/1", source);

        Assert.Equal("orders/1", _instances.Canonical("ORDERS/1"));
        Assert.Equal("orders/1", _instances.Canonical("Orders/1"));
        Assert.Equal(["ORDERS/1", "Orders/1"], kept.Aliases!.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void The_aliases_of_a_slot_follow_it_when_it_moves_to_an_id_that_has_no_slot()
    {
        var source = Asked("Orders/1");
        _instances.Redirect("ORDERS/1", "Orders/1", Asked("ORDERS/1"));

        var slot = _instances.Redirect("Orders/1", "orders/1", source);

        Assert.Same(source, slot);
        Assert.Equal("orders/1", _instances.Canonical("ORDERS/1"));
        Assert.Equal("orders/1", _instances.Canonical("Orders/1"));
        Assert.Equal(["ORDERS/1", "Orders/1"], source.Aliases!.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void An_alias_that_becomes_the_id_its_slot_is_kept_under_is_an_alias_no_longer()
    {
        var source = Asked("orders/1");
        _instances.Redirect("ORDERS/1", "orders/1", Asked("ORDERS/1"));

        var slot = _instances.Redirect("orders/1", "ORDERS/1", source);

        Assert.Same(source, slot);
        Assert.Same(source, Assert.Single(_instances.ById).Value);
        Assert.Same(source, _instances.ById["ORDERS/1"]);
        Assert.Equal("ORDERS/1", _instances.Canonical("ORDERS/1"));
        Assert.Equal("ORDERS/1", _instances.Canonical("orders/1"));
        Assert.Equal(["orders/1"], source.Aliases);
    }

    /// <summary>
    /// Pins the statement of a redirect that makes the store's id an alias no longer when it was the alias of
    /// another slot. No path of the Worker to this state is known.
    /// </summary>
    [Fact]
    public void An_alias_of_one_slot_that_becomes_the_id_of_another_is_an_alias_no_longer()
    {
        Redirected("ORDERS/1", "orders/1");
        var source = Asked("Orders/1");

        var slot = _instances.Redirect("Orders/1", "ORDERS/1", source);

        Assert.Same(source, slot);
        Assert.Same(source, _instances.ById["ORDERS/1"]);
        Assert.Equal("ORDERS/1", _instances.Canonical("ORDERS/1"));
        Assert.Equal("ORDERS/1", _instances.Canonical("Orders/1"));
    }

    // ---- a slot leaves ----

    [Fact]
    public void Removing_a_slot_without_aliases_says_that_it_was_kept()
    {
        Loaded("orders/1", used: 1);

        Assert.True(_instances.Remove("orders/1"));

        Assert.Empty(_instances.All);
    }

    [Fact]
    public void A_removed_slot_takes_its_aliases_with_it_and_leaves_those_of_other_slots()
    {
        Redirected("ORDERS/1", "orders/1");
        var other = Redirected("ORDERS/2", "orders/2");

        Assert.True(_instances.Remove("orders/1"));

        Assert.Same(other, Assert.Single(_instances.All));
        Assert.Equal("ORDERS/1", _instances.Canonical("ORDERS/1"));
        Assert.Equal("orders/2", _instances.Canonical("ORDERS/2"));
    }

    [Fact]
    public void Removing_an_id_under_which_nothing_is_kept_says_so_and_changes_nothing()
    {
        var slot = Redirected("ORDERS/1", "orders/1");

        Assert.False(_instances.Remove("ORDERS/1"));
        Assert.False(_instances.Remove("orders/2"));

        Assert.Same(slot, Assert.Single(_instances.All));
        Assert.Equal("orders/1", _instances.Canonical("ORDERS/1"));
    }

    /// <summary>
    /// The Worker calls this at a hand-over after it removed the slots of the ids that leave, and their aliases went
    /// with them. No state of the Worker was found in which an alias is left for it, so the test keeps the slots to
    /// show what the operation does.
    /// </summary>
    [Fact]
    public void Forgetting_the_aliases_of_some_ids_leaves_the_aliases_of_the_others_and_every_slot()
    {
        var gone = Redirected("ORDERS/1", "orders/1");
        var staying = Redirected("ORDERS/2", "orders/2");

        _instances.RemoveAliasesTo(id => id == "orders/1");

        Assert.Equal("ORDERS/1", _instances.Canonical("ORDERS/1"));
        Assert.Equal("orders/2", _instances.Canonical("ORDERS/2"));
        Assert.Equal([gone, staying], _instances.All);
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

    [Theory]
    [InlineData(0, NoLimit)]
    [InlineData(NoLimit, 0)]
    public void An_evicted_slot_takes_its_aliases_with_it(int maxInstances, int maxEndedInstances)
    {
        var slot = Redirected("ORDERS/1", "orders/1");
        (slot.Loaded, slot.Row) = (true, Row("orders/1", InstanceStatus.Finished));

        Assert.Equal(1, _instances.Evict(maxInstances, maxEndedInstances));

        Assert.Empty(_instances.All);
        Assert.Equal("ORDERS/1", _instances.Canonical("ORDERS/1"));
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

    /// <summary>A slot as a message for an id without a slot makes it: nothing is known of the instance yet.</summary>
    private Slot Asked(string id) => Keep(id, new Slot());

    /// <summary>The slot of an instance whose row was read, with nothing in flight and nothing waiting.</summary>
    private Slot Loaded(string id, long used, InstanceStatus status = InstanceStatus.Running) =>
        Keep(id, new Slot { Loaded = true, Used = used, Row = Row(id, status) });

    /// <summary>A slot that was asked for as <paramref name="requested"/> and that the store knows as <paramref name="canonical"/>.</summary>
    private Slot Redirected(string requested, string canonical) => _instances.Redirect(requested, canonical, Asked(requested));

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
