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

    private EndpointGate OpenGate() => EndpointGate.Open(_endpoint, Now);

    private EndpointGate ClosedGate() => Settle(Settle(Settle(OpenGate(), Unavailable), Unavailable), Unavailable);

    private EndpointGate? Start(EndpointGate gate, int callsUnderWay = 0, TimeSpan after = default) =>
        _rule.TryStart(gate, callsUnderWay, _endpoint, Now + after);

    private EndpointGate Settle(EndpointGate gate, CallResult result, bool isTest = false) =>
        _rule.Settle(gate, result, isTest, _endpoint, Now);
}
