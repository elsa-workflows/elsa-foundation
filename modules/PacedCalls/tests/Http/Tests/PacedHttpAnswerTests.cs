using System.Net;
using Elsa.PacedCalls.Core;
using Xunit;

namespace Elsa.PacedCalls.Http.Tests;

public sealed class PacedHttpAnswerTests
{
    [Theory]
    [InlineData(200, CallResultKind.Accepted)]
    [InlineData(204, CallResultKind.Accepted)]
    [InlineData(400, CallResultKind.Rejected)]
    [InlineData(403, CallResultKind.Rejected)]
    [InlineData(409, CallResultKind.Rejected)]
    [InlineData(422, CallResultKind.Rejected)]
    // The credentials are wrong, not the call: it waits until they are right.
    [InlineData(401, CallResultKind.Unavailable)]
    [InlineData(407, CallResultKind.Unavailable)]
    [InlineData(408, CallResultKind.Unavailable)]
    [InlineData(429, CallResultKind.Unavailable)]
    [InlineData(503, CallResultKind.Unavailable)]
    // The endpoint may have done something before it answered this.
    [InlineData(302, CallResultKind.Unknown)]
    [InlineData(500, CallResultKind.Unknown)]
    [InlineData(502, CallResultKind.Unknown)]
    [InlineData(504, CallResultKind.Unknown)]
    public void A_status_says_what_became_of_the_call(int status, CallResultKind expected) =>
        Assert.Equal(expected, new PacedHttpAnswer((HttpStatusCode)status, "").ToResult().Kind);

    [Fact]
    public void A_rejection_carries_the_status_and_what_the_endpoint_said()
    {
        var result = new PacedHttpAnswer(HttpStatusCode.UnprocessableContent, "no such customer").ToResult();

        Assert.Equal("no such customer", result.Response);
        Assert.Contains("422", result.Reason);
    }

    [Fact]
    public void An_accepted_call_stays_accepted_when_its_answer_cannot_be_read()
    {
        var result = new PacedHttpAnswer(HttpStatusCode.OK, null).ToResult();

        Assert.Equal(CallResultKind.Accepted, result.Kind);
        Assert.NotNull(result.Reason);
    }
}
