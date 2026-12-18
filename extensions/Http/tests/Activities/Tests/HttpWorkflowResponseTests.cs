using System.Text.Json;
using Elsa.Activities.Http.Kernel;
using Xunit;

namespace Elsa.Activities.Http.Tests;

public sealed class HttpWorkflowResponseTests
{
    [Theory]
    [InlineData("""{"StatusCode":201,"Headers":{"x-historical":"yes"},"Body":"reply","ContentType":"text/plain"}""", "x-historical")]
    [InlineData("""{"statusCode":201,"headers":{"X-Registered":["yes"]},"body":"reply","contentType":"text/plain"}""", "X-Registered")]
    public void Reads_the_retained_and_registered_response_wires(string json, string header)
    {
        using var document = JsonDocument.Parse(json);
        var response = Assert.IsType<Models.HttpResponseInstruction>(HttpWorkflowResponse.Read(document.RootElement));

        Assert.Equal(201, response.StatusCode);
        Assert.Equal("reply", response.Body?.GetString());
        Assert.Equal("text/plain", response.ContentType);
        Assert.Equal("yes", Assert.Single(response.Headers[header]));
    }

    [Theory]
    [InlineData(EventRefusal.RateLimited, 429, "RateLimited")]
    [InlineData(EventRefusal.Busy, 503, "NodeBusy")]
    [InlineData(EventRefusal.InboxFull, 503, "InboxFull")]
    public void Presents_exact_pressure_refusal(EventRefusal refusal, int status, string body)
    {
        var reply = new EventReply(EventReplyStatus.Refused, Refusal: refusal, RetryAfter: TimeSpan.FromMilliseconds(1250));

        var response = HttpWorkflowResponse.Present(reply);

        Assert.Equal(status, response.StatusCode);
        Assert.Equal(body, response.Body);
        Assert.Equal("2", response.Headers["Retry-After"]);
        Assert.False(response.Headers.ContainsKey(HttpWorkflowResponse.WorkflowInstanceIdHeader));
    }

    [Theory]
    [InlineData(EventReplyStatus.HostLost, 503, "the workflow's owner was lost")]
    [InlineData(EventReplyStatus.NoReceiver, 404, "no workflow serves this route")]
    [InlineData(EventReplyStatus.TimedOut, 408, "the workflow did not answer in time")]
    public void Presents_the_transport_outcome(EventReplyStatus outcome, int status, string body)
    {
        var response = HttpWorkflowResponse.Present(new EventReply(outcome));

        Assert.Equal(status, response.StatusCode);
        Assert.Equal(body, response.Body);
    }
}
