using Elsa3.Mapping.Tests.Support;
using Elsa3.Models;
using Xunit;
using static Elsa3.Mapping.Tests.Elsa3BuiltInConversionTests;
using static Elsa3.Mapping.Tests.Elsa3FlowchartDiagnosticsTests;
using static Elsa3.Mapping.Tests.Support.Elsa3FlowchartFixtures;

namespace Elsa3.Mapping.Tests;

/// <summary>
/// A FlowJoin that goes on with the first branch to finish (WaitAny): branches that start together, wait and meet at the
/// join become a Parallel with a threshold of one, and branches of one activity that never waits all run. Any other shape
/// is refused.
/// </summary>
public sealed class Elsa3FirstWinsJoinTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Branches_that_wait_and_meet_become_a_parallel_that_ends_on_its_first_branch(bool withFork)
    {
        var chart = Race(withFork, Write("remind"), Wait("approved"), Delay("deadline"));
        chart.Connections = [.. Start(withFork, "remind", "deadline"), Connect("remind", "Done", "approved"),
            Connect("approved", "Done", "join"), Connect("deadline", "Done", "join"), Connect("join", "Done", "end")];

        var result = await ConversionServices.ConvertAsync(RealActivityCatalog.Create(), ConversionServices.Definition(chart));

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        Assert.DoesNotContain(result.Diagnostics, diagnostic => diagnostic.Severity == Elsa3MigrationDiagnosticSeverity.Warning);
        var root = result.Value!.State.RootActivity!;
        Assert.Equal(["start:Done->join", "join:Done->end"], Connections(root));
        var parallel = Node(result.Value.State, "join");
        Assert.Equal(1, parallel.Structure!.Payload.GetProperty("threshold").GetInt32());
        var branches = parallel.Structure.Payload.GetProperty("branches").EnumerateArray().Select(branch => branch.GetProperty("activity")).ToArray();
        Assert.Equal(["join.branch-1", "deadline"], branches.Select(branch => branch.GetProperty("nodeId").GetString()));
        Assert.Equal(["remind", "approved"], branches[0].GetProperty("structure").GetProperty("payload").GetProperty("activities").EnumerateArray()
            .Select(node => node.GetProperty("nodeId").GetString()));
    }

    [Fact]
    public async Task A_longer_branch_gets_an_id_no_other_activity_has()
    {
        var chart = Race(true, Write("remind"), Wait("approved"), Delay("deadline"), Sequence("other", Write("join.branch-1")));
        chart.Connections = [.. Start(true, "remind", "deadline", "other"), Connect("remind", "Done", "approved"),
            Connect("approved", "Done", "join"), Connect("deadline", "Done", "join"), Connect("join", "Done", "end")];

        var result = await ConversionServices.ConvertAsync(RealActivityCatalog.Create(), ConversionServices.Definition(chart));

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        Assert.Equal("join.branch-1-2", Node(result.Value!.State, "join").Structure!.Payload.GetProperty("branches")[0].GetProperty("activity").GetProperty("nodeId").GetString());
    }

    [Fact]
    public async Task A_branch_that_leads_elsewhere_stays_beside_the_race()
    {
        var chart = Race(true, Wait("approved"), Delay("deadline"), Write("log"));
        chart.Connections = [.. Start(true, "approved", "deadline", "log"),
            Connect("approved", "Done", "join"), Connect("deadline", "Done", "join"), Connect("join", "Done", "end")];

        var result = await ConversionServices.ConvertAsync(RealActivityCatalog.Create(), ConversionServices.Definition(chart));

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        Assert.Equal(["start:Done->join", "start:Done->log", "join:Done->end"], Connections(result.Value!.State.RootActivity!));
    }

    /// <summary>Elsa 3.6.3 ran every branch of one such activity before it came to the join, so the join waits for all of them.</summary>
    [Fact]
    public async Task Branches_of_one_activity_that_never_waits_all_run_before_the_join()
    {
        var chart = Race(true, Write("a"), Write("b"));
        chart.Connections = [.. Start(true, "a", "b"), Connect("a", "Done", "join"), Connect("b", "Done", "join"), Connect("join", "Done", "end")];

        var result = await ConversionServices.ConvertAsync(RealActivityCatalog.Create(), ConversionServices.Definition(chart));

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        Assert.Equal(["start:Done->a", "start:Done->b", "a:Done->end", "b:Done->end"], Connections(result.Value!.State.RootActivity!));
    }

    /// <summary>The other way round the fork is a choice, so it never meets the fork's branches at the join.</summary>
    [Fact]
    public async Task A_path_that_runs_instead_of_the_branches_may_reach_the_same_join()
    {
        var chart = AlternativePath("WaitAny");

        var result = await ConversionServices.ConvertAsync(RealActivityCatalog.Create(), ConversionServices.Definition(chart));

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        Assert.Equal(["start:Done->check", "check:False->skip", "skip:Done->end", "check:True->a", "check:True->b", "a:Done->end", "b:Done->end"],
            Connections(result.Value!.State.RootActivity!), StringComparer.Ordinal);
    }

    [Fact]
    public async Task A_path_that_runs_instead_of_waiting_branches_is_refused_at_their_join()
    {
        var chart = AlternativePath("WaitAny");
        chart.Activities = [.. chart.Activities!.Where(activity => activity.Id is not ("a" or "b")), Wait("a"), Delay("b")];

        var result = await ConversionServices.ConvertAsync(RealActivityCatalog.Create(), ConversionServices.Definition(chart));

        Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ActivityDiagnosticCodes.GraphJoinUnsupported);
    }

    /// <summary>Elsa 3 skips a WaitAll join until every path arrives, and a decision follows only one of these.</summary>
    [Fact]
    public async Task A_join_that_waits_for_both_ways_of_a_decision_never_runs_and_what_follows_is_left_unconnected()
    {
        var chart = AlternativePath("WaitAll");

        var result = await ConversionServices.ConvertAsync(RealActivityCatalog.Create(), ConversionServices.Definition(chart));

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        Assert.Equal(["start:Done->check", "check:False->skip", "check:True->a", "check:True->b"], Connections(result.Value!.State.RootActivity!));
        Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ActivityDiagnosticCodes.DeadConnectionRemoved && diagnostic.Metadata["ActivityNodeId"] == "join");
    }

    [Theory]
    [InlineData("loop")]
    [InlineData("second-way-in")]
    public async Task A_join_that_waits_for_all_is_refused_when_both_ways_may_still_arrive(string shape)
    {
        var chart = AlternativePath("WaitAll");
        chart.Connections!.Add(shape == "loop" ? Connect("skip", "Done", "check") : Connect("start", "Done", "skip"));

        var result = await ConversionServices.ConvertAsync(RealActivityCatalog.Create(), ConversionServices.Definition(chart));

        Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ActivityDiagnosticCodes.GraphJoinUnsupported);
    }

    [Theory]
    [InlineData("longer-branch")]
    [InlineData("continues-after-an-incident")]
    public async Task Branches_that_never_wait_are_refused_when_the_join_may_run_before_one_of_them(string shape)
    {
        var chart = Race(true, Write("a"), Write("b"), Write("c"));
        chart.Connections = [.. Start(true, "a", "b"), Connect("a", "Done", "join"), Connect("b", "Done", "join"), Connect("join", "Done", "end")];
        var definition = ConversionServices.Definition(chart);
        switch (shape)
        {
            case "longer-branch":
                Reconnect(chart, ("b", "join"), Connect("b", "Done", "c"), Connect("c", "Done", "join"));
                break;
            case "continues-after-an-incident":
                definition.Options = new Elsa3WorkflowOptions { IncidentStrategyType = "Elsa.Workflows.IncidentStrategies.ContinueWithIncidentsStrategy, Elsa.Workflows.Core" };
                break;
        }

        var result = await ConversionServices.ConvertAsync(RealActivityCatalog.Create(), definition);

        Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ActivityDiagnosticCodes.GraphJoinUnsupported);
    }

    [Theory]
    [InlineData("branch-without-a-wait")]
    [InlineData("connection-straight-to-the-join")]
    [InlineData("branch-that-may-not-arrive")]
    [InlineData("branch-entered-from-elsewhere")]
    [InlineData("branch-left-by-a-loop")]
    [InlineData("branch-with-a-break")]
    [InlineData("branch-that-starts-the-workflow")]
    [InlineData("loop-back-to-the-join")]
    [InlineData("branch-that-holds-the-start")]
    [InlineData("join-that-is-the-start")]
    public async Task Any_other_shape_is_refused(string shape)
    {
        var chart = Race(true, Wait("approved"), Delay("deadline"));
        chart.Connections = [.. Start(true, "approved", "deadline"),
            Connect("approved", "Done", "join"), Connect("deadline", "Done", "join"), Connect("join", "Done", "end")];
        switch (shape)
        {
            case "branch-without-a-wait":
                Add(chart, Write("note"));
                Reconnect(chart, ("fork", "deadline"), Connect("fork", "Done", "note"), Connect("note", "Done", "join"));
                break;
            case "connection-straight-to-the-join":
                chart.Connections.Add(Connect("fork", "Done", "join"));
                break;
            case "branch-that-may-not-arrive":
                Add(chart, Decision("check"));
                Reconnect(chart, ("approved", "join"), Connect("approved", "Done", "check"), Connect("check", "True", "join"));
                break;
            case "branch-entered-from-elsewhere":
                Add(chart, Write("other"));
                chart.Connections.Add(Connect("fork", "Done", "other"));
                chart.Connections.Add(Connect("other", "Done", "deadline"));
                break;
            case "branch-left-by-a-loop":
                chart.Connections.Add(Connect("approved", "Done", "start"));
                break;
            case "branch-with-a-break":
                Add(chart, Sequence("stop", Activity("break", "Elsa.Break")));
                Reconnect(chart, ("approved", "join"), Connect("approved", "Done", "stop"), Connect("stop", "Done", "join"));
                break;
            case "branch-that-starts-the-workflow":
                Flag(chart, "approved");
                break;
            case "branch-that-holds-the-start":
                Add(chart, Write("remind"));
                Reconnect(chart, ("fork", "approved"), Connect("fork", "Done", "remind"), Connect("remind", "Done", "approved"));
                Flag(chart, "remind");
                break;
            case "join-that-is-the-start":
                Flag(chart, "join");
                break;
            case "loop-back-to-the-join":
                chart.Connections.Add(Connect("end", "Done", "join"));
                break;
        }

        var result = await ConversionServices.ConvertAsync(RealActivityCatalog.Create(), ConversionServices.Definition(chart));

        Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ActivityDiagnosticCodes.GraphJoinUnsupported && diagnostic.Metadata["ActivityNodeId"] == "join");
    }

    private static Elsa3Activity Race(bool withFork, params Elsa3Activity[] branches) =>
        Flowchart("root", [Write("start"), .. withFork ? [Activity("fork", "Elsa.FlowFork")] : Array.Empty<Elsa3Activity>(), .. branches,
            Activity("join", "Elsa.FlowJoin", ("mode", Literal("WaitAny"))), Write("end")]);

    /// <summary>A decision that either forks into <c>a</c> and <c>b</c> or runs <c>skip</c>; all three lead to the join.</summary>
    private static Elsa3Activity AlternativePath(string mode)
    {
        var chart = Flowchart("root", Write("start"), Decision("check"), Activity("fork", "Elsa.FlowFork"), Write("a"), Write("b"), Write("skip"),
            Activity("join", "Elsa.FlowJoin", ("mode", Literal(mode))), Write("end"));
        chart.Connections =
        [
            Connect("start", "Done", "check"), Connect("check", "False", "skip"), Connect("skip", "Done", "join"),
            Connect("check", "True", "fork"), Connect("fork", "Done", "a"), Connect("fork", "Done", "b"),
            Connect("a", "Done", "join"), Connect("b", "Done", "join"), Connect("join", "Done", "end")
        ];
        return chart;
    }

    private static IEnumerable<Elsa3Connection> Start(bool withFork, params string[] branches) => withFork
        ? [Connect("start", "Done", "fork"), .. branches.Select(branch => Connect("fork", "Done", branch))]
        : branches.Select(branch => Connect("start", "Done", branch));

    private static void Flag(Elsa3Activity chart, string nodeId) =>
        chart.Activities!.Single(activity => activity.Id == nodeId).CustomProperties = new Elsa3ActivityCustomProperties { CanStartWorkflow = true };

    private static void Add(Elsa3Activity chart, Elsa3Activity activity) => chart.Activities = [.. chart.Activities!, activity];

    private static void Reconnect(Elsa3Activity chart, (string Source, string Target) removed, params Elsa3Connection[] added) =>
        chart.Connections = [.. chart.Connections!.Where(connection => (connection.Source.Activity, connection.Target.Activity) != removed), .. added];

    private static Elsa3Activity Wait(string nodeId) => Activity(nodeId, "Elsa.Event", ("eventName", Literal(nodeId)));

    private static Elsa3Activity Delay(string nodeId) => Activity(nodeId, "Elsa.Delay", ("timeSpan", Literal("2.00:00:00")));
}
