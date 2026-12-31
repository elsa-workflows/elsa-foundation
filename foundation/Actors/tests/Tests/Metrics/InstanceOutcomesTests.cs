using System.Diagnostics.Metrics;
using Elsa.Actors.Durable;
using Elsa.Actors.Metrics;
using Xunit;

namespace Elsa.Actors.Tests.Metrics;

public sealed class InstanceOutcomesTests : IDisposable
{
    private readonly InstanceOutcomes _outcomes;
    private readonly Readings _readings;

    public InstanceOutcomesTests()
    {
        var meter = new Meter(nameof(InstanceOutcomesTests));
        _outcomes = new(meter);
        _readings = new(meter);
    }

    public void Dispose() => _readings.Dispose();

    [Fact]
    public void Every_outcome_is_reported_as_zero_before_the_first_one() => AssertCounts();

    [Fact]
    public void A_turn_that_leaves_the_instance_running_is_no_outcome()
    {
        Land(null, InstanceStatus.Running);
        Land(InstanceStatus.Running, InstanceStatus.Running);

        AssertCounts();
    }

    [Fact]
    public void An_instance_counts_when_it_ends_also_in_its_first_turn()
    {
        Land(InstanceStatus.Running, InstanceStatus.Finished);
        Land(null, InstanceStatus.Finished);
        Land(null, InstanceStatus.Cancelled);
        Land(InstanceStatus.Running, InstanceStatus.Faulted);

        AssertCounts(finished: 2, cancelled: 1, faulted: 1);
    }

    [Fact]
    public void An_instance_that_ends_in_memory_has_no_row_and_counts()
    {
        _outcomes.Landed(new("order") { Slot = new(), Status = InstanceStatus.Finished });

        AssertCounts(finished: 1);
    }

    [Fact]
    public void A_parked_instance_counts_as_parked_and_later_as_what_its_operator_makes_of_it()
    {
        _outcomes.Landed(new("order") { Slot = Slot(InstanceStatus.Running), Row = Row(InstanceStatus.Faulted), OpensPark = true });
        Land(InstanceStatus.Faulted, InstanceStatus.Cancelled);

        AssertCounts(parked: 1, cancelled: 1);
    }

    [Fact]
    public void An_instance_that_is_ended_and_deleted_in_one_turn_counts()
    {
        _outcomes.Landed(new("order") { Slot = Slot(InstanceStatus.Running), Row = Row(InstanceStatus.Cancelled) with { Retired = true }, Delete = true });

        AssertCounts(cancelled: 1);
    }

    [Fact]
    public void What_happens_after_the_end_is_not_counted_again()
    {
        Land(InstanceStatus.Finished, InstanceStatus.Finished);
        var refused = TurnOutcome.Refuse("order", Row(InstanceStatus.Finished), [], "Ended");
        refused.Slot = Slot(InstanceStatus.Finished);
        _outcomes.Landed(refused);
        _outcomes.Landed(new("order") { Slot = Slot(InstanceStatus.Finished), Row = Row(InstanceStatus.Finished) with { Retired = true }, Delete = true });

        AssertCounts();
    }

    [Fact]
    public void A_workload_class_is_counted_apart_from_ordinary_work()
    {
        Land(null, InstanceStatus.Finished);
        _outcomes.Landed(new("order") { Slot = new(), Status = InstanceStatus.Finished }, "batch");
        _outcomes.Landed(new("order") { Slot = new(), Status = InstanceStatus.Finished }, "batch");

        AssertCounts(finished: 1);
        Assert.Equal(2, _readings["elsa.engine.instance.outcomes finished batch"]);
    }

    private void Land(InstanceStatus? before, InstanceStatus after) =>
        _outcomes.Landed(new("order") { Slot = Slot(before), Row = Row(after) });

    private static Slot Slot(InstanceStatus? status) => new() { Row = status is { } known ? Row(known) : null };

    private static InstanceRow Row(InstanceStatus status) => new("order", "model", "definition", status, "{}", 1, null);

    private void AssertCounts(int finished = 0, int faulted = 0, int cancelled = 0, int parked = 0) =>
        Assert.Equal((finished, faulted, cancelled, parked), (Count("finished"), Count("faulted"), Count("cancelled"), Count("parked")));

    private int Count(string outcome) => (int)_readings[$"elsa.engine.instance.outcomes {outcome}"];
}
