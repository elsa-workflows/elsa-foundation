using Xunit;

namespace Elsa.PacedCalls.Core.Tests;

public sealed class PacedCallTests
{
    private static readonly DateTimeOffset Now = new(2027, 1, 4, 9, 0, 0, TimeSpan.Zero);
    private static readonly CallResult Unavailable = CallResult.Unavailable("503");
    private static readonly CallResult Unknown = CallResult.Unknown("timed out");

    private readonly IRetryRule _retries = new BackoffRetryRule();
    private readonly PacedEndpoint _endpoint = new()
    {
        Name = "orders",
        CallTimeout = TimeSpan.FromSeconds(30),
        RetryDelay = new(TimeSpan.FromSeconds(5), 2, TimeSpan.FromMinutes(5)),
        MaxAttempts = 3
    };

    [Fact]
    public void An_accepted_call_is_done_with_its_response()
    {
        var call = Settle(Start(NewCall()), CallResult.Accepted("order 7"));

        Assert.Equal((PacedCallStatus.Done, PacedCallOutcome.Accepted, "order 7"), (call.Status, call.Outcome, call.Response));
    }

    [Theory]
    [InlineData(CallResultKind.Rejected)]
    [InlineData(CallResultKind.Invalid)]
    public void A_call_that_cannot_be_right_is_done_without_a_retry(CallResultKind kind)
    {
        var call = Settle(Start(NewCall()), new(kind, null, "amount is missing"));

        Assert.Equal((PacedCallStatus.Done, PacedCallOutcome.Rejected, "amount is missing"), (call.Status, call.Outcome, call.Reason));
    }

    [Fact]
    public void A_failed_call_waits_longer_after_each_attempt()
    {
        var once = Settle(Start(NewCall()), Unavailable);
        var twice = Settle(Start(once), Unavailable);

        Assert.Equal((PacedCallStatus.Waiting, Now.AddSeconds(5)), (once.Status, once.DueAt));
        Assert.Equal((PacedCallStatus.Waiting, Now.AddSeconds(10)), (twice.Status, twice.DueAt));
    }

    [Fact]
    public void A_call_gives_up_after_its_last_attempt()
    {
        var call = NewCall();
        for (var attempt = 0; attempt < 3; attempt++) call = Settle(Start(call), Unavailable);

        Assert.Equal((PacedCallStatus.Done, PacedCallOutcome.GaveUp), (call.Status, call.Outcome));
        Assert.Contains("503", call.Reason);
    }

    [Fact]
    public void A_failed_test_call_uses_up_no_attempt()
    {
        var call = NewCall();
        for (var test = 0; test < 10; test++) call = Settle(Start(call, isTest: true), Unavailable);

        Assert.Equal((PacedCallStatus.Waiting, 0, 10), (call.Status, call.FailedAttempts, call.Attempt));
    }

    [Fact]
    public void A_failed_call_past_its_maximum_age_gives_up()
    {
        var call = Settle(Start(NewCall() with { ExpiresAt = Now }), Unavailable);

        Assert.Equal((PacedCallStatus.Done, PacedCallOutcome.GaveUp), (call.Status, call.Outcome));
    }

    [Theory]
    [InlineData(false, PacedCallOutcome.GaveUp)]
    [InlineData(true, PacedCallOutcome.Unknown)]
    public void A_call_that_expires_may_have_arrived_when_its_host_stopped_halfway(bool underWay, PacedCallOutcome outcome)
    {
        var call = underWay ? Start(NewCall()) : NewCall();

        Assert.Equal((outcome, underWay), call.Expire(Now) is var expired ? (expired.Outcome!.Value, expired.MayHaveArrived) : default);
    }

    [Fact]
    public void An_unknown_result_is_final_when_the_endpoint_cannot_recognize_a_repeat()
    {
        var call = Settle(Start(NewCall()), Unknown);

        Assert.Equal((PacedCallStatus.Done, PacedCallOutcome.Unknown, "timed out", true), (call.Status, call.Outcome, call.Reason, call.MayHaveArrived));
    }

    [Fact]
    public void An_unknown_result_is_retried_when_the_endpoint_recognizes_a_repeat()
    {
        var call = Settle(Start(NewCall()), Unknown, _endpoint with { RecognizesRepeats = true });

        Assert.Equal((PacedCallStatus.Waiting, 1), (call.Status, call.FailedAttempts));
    }

    [Fact]
    public void A_call_that_may_have_arrived_once_never_ends_as_not_delivered()
    {
        var endpoint = _endpoint with { RecognizesRepeats = true };
        var call = Settle(Start(NewCall()), Unknown, endpoint);
        call = Settle(Start(call), Unavailable, endpoint);
        call = Settle(Start(call), Unavailable, endpoint);

        Assert.Equal((PacedCallStatus.Done, PacedCallOutcome.Unknown), (call.Status, call.Outcome));
    }

    [Fact]
    public void The_text_for_logs_leaves_out_what_was_sent_and_received()
    {
        var call = NewCall() with { Request = "secret request", Response = "secret response" };

        Assert.DoesNotContain("secret", call.ToString());
        Assert.DoesNotContain("secret", CallResult.Accepted("secret response").ToString());
    }

    [Fact]
    public void Only_the_last_attempt_can_settle_a_call()
    {
        var first = Start(NewCall());
        var second = Start(Settle(first, Unavailable));

        Assert.False(second.CanSettle(first.Attempt, CallResult.Accepted(null)));
        Assert.True(second.CanSettle(second.Attempt, Unavailable));
    }

    [Fact]
    public void An_answer_that_arrives_after_the_slot_expired_still_counts_until_the_call_is_sent_again()
    {
        var started = Start(NewCall());
        var requeued = Settle(started, Unknown, _endpoint with { RecognizesRepeats = true });

        Assert.True(requeued.CanSettle(started.Attempt, CallResult.Accepted(null)));
        Assert.False(requeued.CanSettle(started.Attempt, Unavailable));
        Assert.False(Settle(started, CallResult.Accepted(null)).CanSettle(started.Attempt, CallResult.Rejected("no")));
    }

    [Fact]
    public void A_started_call_holds_its_slot_longer_than_the_call_can_take()
    {
        Assert.True(Start(NewCall()).SlotUntil > Now + _endpoint.CallTimeout);
    }

    private static PacedCall NewCall() =>
        new() { Id = "call-1", Endpoint = "orders", RunId = "run", WaitId = "wait", Request = "{}", CreatedAt = Now, DueAt = Now, ExpiresAt = Now.AddHours(1) };

    private PacedCall Start(PacedCall call, bool isTest = false) => call.Start(_endpoint, isTest, Now);

    private PacedCall Settle(PacedCall call, CallResult result, PacedEndpoint? endpoint = null) =>
        call.Settle(result, endpoint ?? _endpoint, _retries, Now);
}
