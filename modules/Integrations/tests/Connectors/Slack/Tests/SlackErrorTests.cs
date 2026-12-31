using System.Net;
using Elsa.Integrations.Connectors.Slack;
using Elsa.Connections.Core;
using Elsa.Integrations.Connectors.Slack.Activities;
using Elsa.Integrations.Sdk.Delivery;
using Elsa.Integrations.Sdk.Testing;
using Microsoft.Extensions.DependencyInjection;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Activities;
using Elsa.Activities.Http.Connections;

namespace Elsa.Integrations.Connectors.Slack.Tests;

public sealed class SlackErrorTests
{
    [Theory]
    [InlineData("channel_not_found")]
    [InlineData("not_in_channel")]
    [InlineData("cant_update_message")]
    public async Task Ok_false_faults_with_the_slack_error_code(string error)
    {
        await using var harness = SlackTestSupport.CreateHarness();
        harness.Http.ResponseContent = $$"""{"ok":false,"error":"{{error}}"}""";
        var activity = SlackTestSupport.Activity<SendMessage>(harness, send =>
        {
            send.Channel = "C1";
            send.Text = "hello";
        });

        var fault = await activity.FaultAsync();
        Assert.Equal(error, fault.Code);
        Assert.Contains(error, fault.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(SlackTestSupport.Token, fault.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Missing_scope_includes_needed_in_the_fault_message()
    {
        await using var harness = SlackTestSupport.CreateHarness();
        harness.Http.ResponseContent = """{"ok":false,"error":"missing_scope","needed":"chat:write"}""";
        var activity = SlackTestSupport.Activity<SendMessage>(harness, send =>
        {
            send.Channel = "C1";
            send.Text = "hello";
        });

        var fault = await activity.FaultAsync();
        Assert.Equal("missing_scope", fault.Code);
        Assert.Contains("chat:write", fault.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("invalid_auth")]
    [InlineData("token_revoked")]
    [InlineData("account_inactive")]
    public async Task Auth_errors_throw_connection_unavailable(string error)
    {
        await using var harness = SlackTestSupport.CreateHarness();
        harness.Http.ResponseContent = $$"""{"ok":false,"error":"{{error}}"}""";
        var activity = SlackTestSupport.Activity<SendMessage>(harness, send =>
        {
            send.Channel = "C1";
            send.Text = "hello";
        });

        var exception = await Assert.ThrowsAsync<ConnectionUnavailableException>(
            () => activity.RunAsync());
        Assert.Equal(ConnectionFaultCodes.Unavailable, exception.Code);
        Assert.Equal(SlackTestSupport.ConnectionName, exception.ConnectionName);
        Assert.Contains(error, exception.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(SlackTestSupport.Token, exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Warning_is_logged_and_does_not_fault()
    {
        await using var harness = SlackTestSupport.CreateHarness();
        harness.Http.ResponseContent = """{"ok":true,"channel":"C1","ts":"1.2","warning":"missing_charset"}""";
        var activity = SlackTestSupport.Activity<SendMessage>(harness, send =>
        {
            send.Channel = "C1";
            send.Text = "hello";
        });

        var result = await activity.CompleteAsync();
        Assert.Equal("C1", result.Channel);
        Assert.Contains(harness.LogMessages, message => message.Contains("missing_charset", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Rate_limit_retries_then_succeeds()
    {
        await using var harness = SlackTestSupport.CreateHarness();
        var delays = new List<TimeSpan>();
        harness.Http.Enqueue(CannedHttpResponse.WithStatus(
            HttpStatusCode.TooManyRequests,
            """{"ok":false,"error":"ratelimited"}""",
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Retry-After"] = "0" }));
        harness.Http.EnqueueJson("""{"ok":true,"channel":"C1","ts":"1.2"}""");
        var activity = SlackTestSupport.Activity<SendMessage>(harness, send =>
        {
            send.Channel = "C1";
            send.Text = "hello";
            send.Retry = new SlackRetryOptions
            {
                MaxAttempts = 3,
                DelayAsync = (delay, _) =>
                {
                    delays.Add(delay);
                    return Task.CompletedTask;
                }
            };
        });

        var result = await activity.CompleteAsync();
        Assert.Equal("C1", result.Channel);
        Assert.Equal(2, harness.Http.Recorded.Count);
        Assert.Equal([TimeSpan.Zero], delays);
    }

    [Fact]
    public async Task Rate_limit_faults_when_the_retry_budget_is_exhausted()
    {
        await using var harness = SlackTestSupport.CreateHarness();
        for (var i = 0; i < 3; i++)
        {
            harness.Http.Enqueue(CannedHttpResponse.WithStatus(
                HttpStatusCode.TooManyRequests,
                """{"ok":false,"error":"ratelimited"}""",
                new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Retry-After"] = "2" }));
        }

        var activity = SlackTestSupport.Activity<SendMessage>(harness, send =>
        {
            send.Channel = "C1";
            send.Text = "hello";
            send.Retry = new SlackRetryOptions
            {
                MaxAttempts = 3,
                DelayAsync = (_, _) => Task.CompletedTask
            };
        });

        var fault = await activity.FaultAsync();
        Assert.Equal("rate_limited", fault.Code);
        Assert.True(fault.IsRetryable);
        Assert.Equal(3, harness.Http.Recorded.Count);
    }

    [Fact]
    public async Task Rate_limit_faults_when_retry_after_would_exceed_the_total_cap()
    {
        await using var harness = SlackTestSupport.CreateHarness();
        harness.Http.Enqueue(CannedHttpResponse.WithStatus(
            HttpStatusCode.TooManyRequests,
            "{}",
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Retry-After"] = "120" }));
        var activity = SlackTestSupport.Activity<SendMessage>(harness, send =>
        {
            send.Channel = "C1";
            send.Text = "hello";
            send.Retry = new SlackRetryOptions
            {
                MaxAttempts = 3,
                MaxRetryAfter = TimeSpan.FromSeconds(30),
                MaxTotalWait = TimeSpan.FromSeconds(20),
                DelayAsync = (_, _) => Task.CompletedTask
            };
        });

        var fault = await activity.FaultAsync();
        Assert.Equal("rate_limited", fault.Code);
        Assert.Single(harness.Http.Recorded);
    }

    [Fact]
    public async Task Http_5xx_is_a_retryable_fault()
    {
        await using var harness = SlackTestSupport.CreateHarness();
        harness.Http.ResponseStatus = HttpStatusCode.BadGateway;
        harness.Http.ResponseContent = "unavailable";
        var activity = SlackTestSupport.Activity<SendMessage>(harness, send =>
        {
            send.Channel = "C1";
            send.Text = "hello";
        });

        var fault = await activity.FaultAsync();
        Assert.Equal("http_error", fault.Code);
        Assert.True(fault.IsRetryable);
        Assert.DoesNotContain(SlackTestSupport.Token, fault.Message, StringComparison.Ordinal);
    }

    // Spec 1260: an applicator refuses a run not admitted to connections with its own code. The connector lets the refusal through
    // unchanged, so the engine host records that code and message on the step instead of a generic fault.
    [Fact]
    public async Task A_not_admitted_refusal_of_the_connection_keeps_its_code_and_message()
    {
        var refusal = new ConnectionUnavailableException(SlackTestSupport.ConnectionName, ConnectionFaultCodes.NotAdmitted,
            WorkflowConnectionAdmission.NotAdmittedMessage($"The connection '{SlackTestSupport.ConnectionName}'"));
        await using var harness = ConnectorHarness.Create(configure: services =>
        {
            services.AddSlackConnector();
            services.AddSingleton<IHttpConnectionApplicator>(new RefusingApplicator(refusal));
        });
        var activity = SlackTestSupport.Activity<SendMessage>(harness, send =>
        {
            send.Channel = "C1";
            send.Text = "hello";
        });

        var thrown = await Assert.ThrowsAsync<ConnectionUnavailableException>(
            () => activity.RunAsync());

        Assert.Same(refusal, thrown);
        Assert.Equal("ConnectionNotAdmitted", thrown.Code);
        Assert.Empty(harness.Http.Requests);
    }

    private sealed class RefusingApplicator(Exception refusal) : IHttpConnectionApplicator
    {
        public ValueTask ApplyAsync(HttpRequestMessage request, ConnectionReference? connection,
            CancellationToken cancellationToken = default) => throw refusal;
    }

    [Theory]
    [InlineData("{\"ok\":false,\"error\":\"fatal_error\"}", null)]
    [InlineData("{\"ok\":false,\"error\":\"internal_error\"}", null)]
    [InlineData("{}", null)]
    [InlineData("[]", null)]
    [InlineData("", null)]
    [InlineData("{\"ok\":false,\"error\":\"channel_not_found\"}", "channel_not_found")]
    public async Task A_message_is_uncertain_unless_slack_confirms_or_refuses_it(string answer, string? refusal)
    {
        await using var harness = SlackTestSupport.CreateHarness();
        harness.Http.ResponseContent = answer;
        IActivity[] sends =
        [
            SlackTestSupport.Activity<SendMessage>(harness, send => (send.Channel, send.Text, send.IfUncertain) = ("C1", "hello", UncertainDelivery.ContinueAsUnknown)),
            SlackTestSupport.Activity<ReplyInThread>(harness, reply =>
                (reply.Channel, reply.ThreadTs, reply.Text, reply.IfUncertain) = ("C1", "1.2", "hello", UncertainDelivery.ContinueAsUnknown))
        ];

        foreach (var send in sends)
        {
            var transition = await send.RunAsync();
            Assert.Equal(refusal, transition.Fault?.Code);
            if (refusal is null) Assert.Equal("Unknown", transition.Outcome);
        }
    }
}
