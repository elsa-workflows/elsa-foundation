using System.Text.Json;
using Elsa.Activities.Http.Responding;
using Xunit;

namespace Elsa.Activities.Http.Tests;

public sealed class HttpWorkflowResponseTests
{
    [Fact]
    public void Reads_the_response_instruction_of_a_run()
    {
        using var document = JsonDocument.Parse("""{"statusCode":201,"headers":{"X-Registered":["yes"]},"body":"reply","contentType":"text/plain"}""");
        var response = Assert.IsType<HttpResponseInstruction>(HttpWorkflowResponse.Read(document.RootElement));

        Assert.Equal(201, response.StatusCode);
        Assert.Equal("reply", response.Body?.GetString());
        Assert.Equal("text/plain", response.ContentType);
        Assert.Equal("yes", Assert.Single(response.Headers["X-Registered"]));
    }

    [Theory]
    [InlineData("application/json", """{\"a\":1}""", """{"a":1}""")]
    [InlineData("application/xml", "<a b='1'/>", "<a b='1'/>")]
    [InlineData("application/json; charset=utf-8", """caf\u00e9""", "café")]
    public void Sends_a_text_body_as_is_whatever_its_content_type(string contentType, string jsonText, string sent)
    {
        using var document = JsonDocument.Parse($$"""{"statusCode":200,"headers":{},"body":"{{jsonText}}","contentType":"{{contentType}}"}""");

        var response = HttpWorkflowResponse.Present(new EventReply(EventReplyStatus.Replied, document.RootElement));

        Assert.Equal(contentType, response.ContentType);
        Assert.Equal(sent, response.Body);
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
        Assert.Equal(["2"], response.Headers["Retry-After"]);
        Assert.False(response.Headers.ContainsKey(HttpWorkflowResponse.WorkflowInstanceIdHeader));
    }

    [Fact]
    public void Answers_a_conflict_without_the_id_of_the_run_that_is_in_the_way()
    {
        var response = HttpWorkflowResponse.Present(new EventReply(EventReplyStatus.Refused, RunId: "someone-elses", Refusal: EventRefusal.AlreadyRunning));

        Assert.Equal(409, response.StatusCode);
        Assert.Empty(response.Headers);
    }

    [Fact]
    public void Keeps_every_value_of_a_header_live_and_in_a_held_test_run_reply()
    {
        using var document = JsonDocument.Parse("""{"statusCode":200,"headers":{"X-Tag":["one","two"]}}""");

        var live = HttpWorkflowResponse.Present(new EventReply(EventReplyStatus.Replied, document.RootElement));
        var held = HttpWorkflowResponse.ReadTestRunReply(HttpWorkflowResponse.CaptureTestRunReply(live, ownerAccepted: true));

        Assert.Equal(["one", "two"], live.Headers["X-Tag"]);
        Assert.Equal(["one", "two"], held!.Headers["x-tag"]);
    }

    [Fact]
    public void Counts_the_whole_held_reply_against_the_test_run_budget()
    {
        var reply = new HttpRequestReply(200, "text/plain", null,
            new Dictionary<string, string[]> { ["x-tag"] = Enumerable.Repeat("", 16_000).ToArray() });

        var held = HttpWorkflowResponse.CaptureTestRunReply(reply, ownerAccepted: true);

        Assert.True(held.RetainedBytes >= 48_000, $"Counted {held.RetainedBytes} bytes.");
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
