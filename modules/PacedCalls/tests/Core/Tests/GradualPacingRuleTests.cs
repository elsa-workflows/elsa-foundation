using Xunit;

namespace Elsa.PacedCalls.Core.Tests;

public sealed class GradualPacingRuleTests
{
    private static readonly DateTimeOffset Now = new(2027, 1, 4, 9, 0, 0, TimeSpan.Zero);
    private static readonly CallResult Accepted = CallResult.Accepted(null);
    private static readonly CallResult Unavailable = CallResult.Unavailable("503");

    private readonly IPacingRule _rule = new GradualPacingRule();
    private readonly PacedEndpoint _endpoint = new()
    {
        Name = "orders",
        MaxParallelCalls = 3,
        MinInterval = TimeSpan.FromMilliseconds(100),
        FailuresBeforeClosing = 3,
        TestDelay = new(TimeSpan.FromSeconds(10), 2, TimeSpan.FromSeconds(30))
    };

    [Fact]
    public void An_open_gate_admits_calls_up_to_its_limit()
    {
        var gate = OpenGate();

        Assert.NotNull(Start(gate, callsUnderWay: 2));
        Assert.Null(Start(gate, callsUnderWay: 3));
    }

    [Fact]
    public void Calls_start_at_least_the_minimum_interval_apart()
    {
        var gate = Start(OpenGate())!;

        Assert.Null(Start(gate, after: TimeSpan.FromMilliseconds(99)));
        Assert.NotNull(Start(gate, after: TimeSpan.FromMilliseconds(100)));
    }

    [Fact]
    public void A_lowered_limit_applies_at_once()
    {
        Assert.Null(_rule.TryStart(OpenGate(), 1, _endpoint with { MaxParallelCalls = 1 }, Now));
    }

    [Fact]
    public void Failures_in_a_row_close_the_gate()
    {
        var gate = Settle(Settle(OpenGate(), Unavailable), Unavailable);
        Assert.False(gate.IsClosed);

        gate = Settle(gate, CallResult.Unknown("timed out"));

        Assert.Equal(Now, gate.ClosedAt);
    }

    [Theory]
    [InlineData(CallResultKind.Accepted)]
    [InlineData(CallResultKind.Rejected)]
    public void Any_answer_in_between_keeps_the_gate_open(CallResultKind answer)
    {
        var gate = Settle(Settle(OpenGate(), Unavailable), Unavailable);
        gate = Settle(gate, new CallResult(answer, null, null));
        gate = Settle(Settle(gate, Unavailable), Unavailable);

        Assert.False(gate.IsClosed);
    }

    [Fact]
    public void Test_calls_keep_the_minimum_interval_too()
    {
        var endpoint = _endpoint with { MinInterval = TimeSpan.FromMinutes(1), FailuresBeforeClosing = 1 };
        var gate = _rule.TryStart(OpenGate(), 0, endpoint, Now)!;
        gate = _rule.Settle(gate, Unavailable, false, endpoint, Now);
        Assert.Null(_rule.TryStart(gate, 0, endpoint, Now.AddSeconds(59)));

        gate = _rule.TryStart(gate, 0, endpoint, Now.AddMinutes(1))!;
        gate = _rule.Settle(gate, Unavailable, true, endpoint, Now.AddMinutes(1));
        Assert.Null(_rule.TryStart(gate, 0, endpoint, Now.AddSeconds(119)));
        Assert.NotNull(_rule.TryStart(gate, 0, endpoint, Now.AddMinutes(2)));
    }

    [Fact]
    public void A_closed_gate_admits_one_test_call_after_the_test_delay()
    {
        var gate = ClosedGate();

        Assert.Null(Start(gate, after: TimeSpan.FromSeconds(9)));
        Assert.Null(Start(gate, callsUnderWay: 1, after: TimeSpan.FromSeconds(10)));
        Assert.NotNull(Start(gate, after: TimeSpan.FromSeconds(10)));
    }

    [Fact]
    public void Each_failed_test_call_doubles_the_wait_for_the_next_one()
    {
        var gate = Settle(ClosedGate(), Unavailable, isTest: true);
        Assert.Equal(Now.AddSeconds(20), gate.NextStartAt);

        gate = Settle(gate, Unavailable, isTest: true);
        Assert.Equal(Now.AddSeconds(30), gate.NextStartAt);
    }

    [Fact]
    public void Calls_that_left_before_the_gate_closed_do_not_change_it()
    {
        var gate = ClosedGate();

        Assert.Equal(gate, Settle(gate, Accepted));
        Assert.Equal(gate, Settle(gate, Unavailable));
    }

    [Fact]
    public void An_answered_test_call_reopens_the_gate_with_one_call_and_adds_one_per_answer()
    {
        var gate = Settle(ClosedGate(), Accepted, isTest: true);
        Assert.False(gate.IsClosed);
        Assert.Null(Start(gate, callsUnderWay: 1, after: TimeSpan.FromMinutes(1)));

        gate = Settle(gate, Accepted);
        Assert.NotNull(Start(gate, callsUnderWay: 1, after: TimeSpan.FromMinutes(1)));

        for (var i = 0; i < 10; i++) gate = Settle(gate, Accepted);
        Assert.Null(Start(gate, callsUnderWay: 3, after: TimeSpan.FromMinutes(1)));
    }

    [Fact]
    public void An_invalid_call_was_not_sent_so_it_says_nothing_about_the_endpoint()
    {
        var invalid = CallResult.Invalid("no path");
        var failing = Settle(OpenGate(), Unavailable);
        var closed = ClosedGate();

        Assert.Equal(failing, Settle(failing, invalid));
        Assert.Equal(closed, Settle(closed, invalid, isTest: true));
    }

    [Fact]
    public void An_endpoint_with_a_health_check_gets_no_test_calls()
    {
        Assert.Null(_rule.TryStart(ClosedGate(), 0, _endpoint with { HasHealthCheck = true }, Now.AddHours(1)));
    }

    [Fact]
    public void Health_checks_go_one_at_a_time_with_a_growing_wait()
    {
        var due = Now.AddSeconds(10);
        Assert.Null(StartCheck(OpenGate(), due));
        Assert.Null(StartCheck(ClosedGate(), due.AddSeconds(-1)));

        var checking = StartCheck(ClosedGate(), due)!;
        // A check that times out can still bring its result.
        Assert.Null(StartCheck(checking, due + _endpoint.CallTimeout + PacedCall.LatestSend));
        Assert.NotNull(StartCheck(checking, due + _endpoint.CallTimeout + TimeSpan.FromMinutes(1)));

        Assert.Equal(due.AddSeconds(20), _rule.SettleHealthCheck(checking, isUp: false, _endpoint, due).NextStartAt);
    }

    [Fact]
    public void After_a_good_health_check_one_call_goes_out_and_its_failure_closes_the_gate_again()
    {
        var gate = _rule.SettleHealthCheck(ClosedGate(), isUp: true, _endpoint, Now);

        Assert.NotNull(Start(gate));
        Assert.Null(Start(gate, callsUnderWay: 1));
        Assert.True(Settle(gate, Unavailable).IsClosed);
        Assert.False(Settle(Settle(gate, Accepted), Unavailable).IsClosed);
    }

    [Fact]
    public void A_health_check_waits_for_the_calls_from_before_the_gate_closed()
    {
        Assert.Null(StartCheck(ClosedGate(), Now.AddSeconds(10), callsUnderWay: 1));
    }

    [Fact]
    public void The_wait_keeps_growing_when_checks_are_good_but_calls_fail()
    {
        var gate = ClosedGate();
        var waits = new List<TimeSpan> { gate.NextStartAt - Now };
        for (var i = 0; i < 2; i++)
        {
            gate = Settle(_rule.SettleHealthCheck(gate, isUp: true, _endpoint, Now), Unavailable);
            waits.Add(gate.NextStartAt - Now);
        }
        Assert.Equal([10, 20, 30], waits.Select(wait => wait.TotalSeconds));

        gate = Settle(_rule.SettleHealthCheck(gate, isUp: true, _endpoint, Now), Accepted);
        for (var i = 0; i < 3; i++) gate = Settle(gate, Unavailable);
        Assert.Equal(Now.AddSeconds(10), gate.NextStartAt);
    }

    private EndpointGate? StartCheck(EndpointGate gate, DateTimeOffset at, int callsUnderWay = 0) =>
        _rule.TryStartHealthCheck(gate, callsUnderWay, _endpoint, at);

    private EndpointGate OpenGate() => EndpointGate.Open(_endpoint, Now);

    private EndpointGate ClosedGate() => Settle(Settle(Settle(OpenGate(), Unavailable), Unavailable), Unavailable);

    private EndpointGate? Start(EndpointGate gate, int callsUnderWay = 0, TimeSpan after = default) =>
        _rule.TryStart(gate, callsUnderWay, _endpoint, Now + after);

    private EndpointGate Settle(EndpointGate gate, CallResult result, bool isTest = false) =>
        _rule.Settle(gate, result, isTest, _endpoint, Now);
}
