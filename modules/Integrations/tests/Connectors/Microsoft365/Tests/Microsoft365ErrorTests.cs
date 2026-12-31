using System.Net;
using Elsa.Connections.Core;
using Elsa.Integrations.Connectors.Microsoft365;
using Elsa.Integrations.Connectors.Microsoft365.Activities;
using Elsa.Integrations.Sdk.Delivery;
using Elsa.Integrations.Sdk.Testing;
using Microsoft.Extensions.DependencyInjection;
using Elsa.Activities;
using Elsa.Activities.Http.Connections;

namespace Elsa.Integrations.Connectors.Microsoft365.Tests;

public sealed class Microsoft365ErrorTests
{
    [Fact]
    public async Task Graph_error_faults_with_code_and_message_only()
    {
        await using var harness = Microsoft365TestSupport.CreateHarness();
        harness.Http.ResponseStatus = HttpStatusCode.BadRequest;
        harness.Http.ResponseContent = Microsoft365TestSupport.GraphError(
            "ErrorInvalidMailboxItemId",
            "The item id is invalid.",
            extraJson: "\"innerError\":{\"request-id\":\"abc\",\"access_token\":\"" + Microsoft365TestSupport.Token + "\",\"client_secret\":\"" + Microsoft365TestSupport.ClientSecret + "\"}");
        var activity = Microsoft365TestSupport.Activity<SendMail>(harness, send =>
        {
            send.To = "ada@example.com";
            send.Subject = "Hello";
            send.Body = "World";
        });

        var fault = await activity.FaultAsync();
        Assert.Equal("ErrorInvalidMailboxItemId", fault.Code);
        Assert.Contains("The item id is invalid.", fault.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("innerError", fault.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("request-id", fault.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(Microsoft365TestSupport.Token, fault.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(Microsoft365TestSupport.ClientSecret, fault.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(Microsoft365TestSupport.Token, fault.Code, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Authorization_RequestDenied")]
    [InlineData("ErrorAccessDenied")]
    public async Task Forbidden_names_the_required_scope(string code)
    {
        await using var harness = Microsoft365TestSupport.CreateHarness();
        harness.Http.ResponseStatus = HttpStatusCode.Forbidden;
        harness.Http.ResponseContent = Microsoft365TestSupport.GraphError(code, "Access denied");
        var activity = Microsoft365TestSupport.Activity<SendMail>(harness, send =>
        {
            send.To = "ada@example.com";
            send.Subject = "Hello";
            send.Body = "World";
        });

        var fault = await activity.FaultAsync();
        Assert.Equal(code, fault.Code);
        Assert.Contains("Mail.Send", fault.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task InvalidAuthenticationToken_throws_connection_unavailable()
    {
        await using var harness = Microsoft365TestSupport.CreateHarness();
        harness.Http.ResponseStatus = HttpStatusCode.Unauthorized;
        harness.Http.ResponseContent = Microsoft365TestSupport.GraphError(
            "InvalidAuthenticationToken",
            "Access token has expired.",
            extraJson: "\"innerError\":{\"access_token\":\"" + Microsoft365TestSupport.Token + "\"}");
        var activity = Microsoft365TestSupport.Activity<SendMail>(harness, send =>
        {
            send.To = "ada@example.com";
            send.Subject = "Hello";
            send.Body = "World";
        });

        var exception = await Assert.ThrowsAsync<ConnectionUnavailableException>(
            () => activity.RunAsync());
        Assert.Equal(ConnectionFaultCodes.Unavailable, exception.Code);
        Assert.Equal(Microsoft365TestSupport.ConnectionName, exception.ConnectionName);
        Assert.Contains("InvalidAuthenticationToken", exception.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(Microsoft365TestSupport.Token, exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Invalid_grant_throws_connection_unavailable()
    {
        await using var harness = Microsoft365TestSupport.CreateHarness();
        harness.Http.ResponseStatus = HttpStatusCode.BadRequest;
        harness.Http.ResponseContent = """{"error":"invalid_grant","error_description":"AADSTS70000: The refresh token is invalid."}""";
        var activity = Microsoft365TestSupport.Activity<SendMail>(harness, send =>
        {
            send.To = "ada@example.com";
            send.Subject = "Hello";
            send.Body = "World";
        });

        var exception = await Assert.ThrowsAsync<ConnectionUnavailableException>(
            () => activity.RunAsync());
        Assert.Equal(ConnectionFaultCodes.Unavailable, exception.Code);
        Assert.DoesNotContain(Microsoft365TestSupport.Token, exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Empty_401_throws_connection_unavailable()
    {
        await using var harness = Microsoft365TestSupport.CreateHarness();
        harness.Http.ResponseStatus = HttpStatusCode.Unauthorized;
        harness.Http.ResponseContent = "";
        var activity = Microsoft365TestSupport.Activity<SendMail>(harness, send =>
        {
            send.To = "ada@example.com";
            send.Subject = "Hello";
            send.Body = "World";
        });

        var exception = await Assert.ThrowsAsync<ConnectionUnavailableException>(
            () => activity.RunAsync());
        Assert.Equal(ConnectionFaultCodes.Unavailable, exception.Code);
        Assert.Contains("401", exception.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(Microsoft365TestSupport.Token, exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Rate_limit_retries_then_succeeds()
    {
        await using var harness = Microsoft365TestSupport.CreateHarness();
        var delays = new List<TimeSpan>();
        harness.Http.Enqueue(CannedHttpResponse.WithStatus(
            HttpStatusCode.TooManyRequests,
            Microsoft365TestSupport.GraphError("TooManyRequests", "throttled"),
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Retry-After"] = "0" }));
        harness.Http.Enqueue(CannedHttpResponse.WithStatus(HttpStatusCode.Accepted, ""));
        var activity = Microsoft365TestSupport.Activity<SendMail>(harness, send =>
        {
            send.To = "ada@example.com";
            send.Subject = "Hello";
            send.Body = "World";
            send.Retry = new Microsoft365RetryOptions
            {
                MaxAttempts = 3,
                DelayAsync = (delay, _) =>
                {
                    delays.Add(delay);
                    return Task.CompletedTask;
                }
            };
        });

        var transition = await activity.RunAsync();
        Assert.Equal(ActivityTransitionKind.Complete, transition.Kind);
        Assert.Equal(2, harness.Http.Recorded.Count);
        Assert.Equal([TimeSpan.Zero], delays);
    }

    [Fact]
    public async Task ServiceUnavailable_retries_then_succeeds()
    {
        await using var harness = Microsoft365TestSupport.CreateHarness();
        harness.Http.Enqueue(CannedHttpResponse.WithStatus(
            HttpStatusCode.ServiceUnavailable,
            Microsoft365TestSupport.GraphError("UnknownError", "try again"),
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Retry-After"] = "0" }));
        harness.Http.Enqueue(CannedHttpResponse.WithStatus(HttpStatusCode.Accepted, ""));
        var activity = Microsoft365TestSupport.Activity<SendMail>(harness, send =>
        {
            send.To = "ada@example.com";
            send.Subject = "Hello";
            send.Body = "World";
            send.Retry = new Microsoft365RetryOptions
            {
                MaxAttempts = 3,
                DelayAsync = (_, _) => Task.CompletedTask
            };
        });

        var transition = await activity.RunAsync();
        Assert.Equal(ActivityTransitionKind.Complete, transition.Kind);
        Assert.Equal(2, harness.Http.Recorded.Count);
    }

    [Fact]
    public async Task Post_gateway_timeout_is_not_retried_and_faults_as_retryable()
    {
        await using var harness = Microsoft365TestSupport.CreateHarness();
        harness.Http.Enqueue(CannedHttpResponse.WithStatus(
            HttpStatusCode.GatewayTimeout,
            Microsoft365TestSupport.GraphError("UnknownError", "gateway timeout"),
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Retry-After"] = "0" }));
        var activity = Microsoft365TestSupport.Activity<SendMail>(harness, send =>
        {
            send.To = "ada@example.com";
            send.Subject = "Hello";
            send.Body = "World";
            send.Retry = new Microsoft365RetryOptions
            {
                MaxAttempts = 3,
                DelayAsync = (_, _) => Task.CompletedTask
            };
        });

        var fault = await activity.FaultAsync();
        Assert.Equal("UnknownError", fault.Code);
        Assert.True(fault.IsRetryable);
        Assert.Single(harness.Http.Recorded);
    }

    [Fact]
    public async Task Get_gateway_timeout_is_retried_then_succeeds()
    {
        await using var harness = Microsoft365TestSupport.CreateHarness();
        harness.Http.Enqueue(CannedHttpResponse.WithStatus(
            HttpStatusCode.GatewayTimeout,
            Microsoft365TestSupport.GraphError("UnknownError", "gateway timeout"),
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Retry-After"] = "0" }));
        harness.Http.EnqueueJson("""{"id":"u1","displayName":"Ada Lovelace","mail":"ada@example.com"}""");
        var activity = Microsoft365TestSupport.Activity<GetUser>(harness, get =>
        {
            get.UserId = "ada@example.com";
            get.Retry = new Microsoft365RetryOptions
            {
                MaxAttempts = 3,
                DelayAsync = (_, _) => Task.CompletedTask
            };
        });

        var result = await activity.CompleteAsync();
        Assert.True(result.Found);
        Assert.Equal("u1", result.User?.Id);
        Assert.Equal(2, harness.Http.Recorded.Count);
        Assert.All(harness.Http.Recorded, request => Assert.Equal(HttpMethod.Get, request.Method));
    }

    [Fact]
    public async Task Rate_limit_faults_when_the_retry_budget_is_exhausted()
    {
        await using var harness = Microsoft365TestSupport.CreateHarness();
        for (var i = 0; i < 3; i++)
        {
            harness.Http.Enqueue(CannedHttpResponse.WithStatus(
                HttpStatusCode.TooManyRequests,
                Microsoft365TestSupport.GraphError("TooManyRequests", "throttled"),
                new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Retry-After"] = "2" }));
        }

        var activity = Microsoft365TestSupport.Activity<SendMail>(harness, send =>
        {
            send.To = "ada@example.com";
            send.Subject = "Hello";
            send.Body = "World";
            send.Retry = new Microsoft365RetryOptions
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
        await using var harness = Microsoft365TestSupport.CreateHarness();
        harness.Http.Enqueue(CannedHttpResponse.WithStatus(
            HttpStatusCode.TooManyRequests,
            "{}",
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Retry-After"] = "120" }));
        var activity = Microsoft365TestSupport.Activity<SendMail>(harness, send =>
        {
            send.To = "ada@example.com";
            send.Subject = "Hello";
            send.Body = "World";
            send.Retry = new Microsoft365RetryOptions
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
        await using var harness = Microsoft365TestSupport.CreateHarness();
        harness.Http.ResponseStatus = HttpStatusCode.BadGateway;
        harness.Http.ResponseContent = Microsoft365TestSupport.GraphError("UnknownError", "unavailable");
        var activity = Microsoft365TestSupport.Activity<SendMail>(harness, send =>
        {
            send.To = "ada@example.com";
            send.Subject = "Hello";
            send.Body = "World";
        });

        var fault = await activity.FaultAsync();
        Assert.Equal("UnknownError", fault.Code);
        Assert.True(fault.IsRetryable);
        Assert.DoesNotContain(Microsoft365TestSupport.Token, fault.Message, StringComparison.Ordinal);
        Assert.Single(harness.Http.Recorded);
    }

    // Spec 1260: an applicator refuses a run not admitted to connections with its own code. The connector lets the refusal through
    // unchanged, so the engine host records that code and message on the step instead of a generic fault.
    [Fact]
    public async Task A_not_admitted_refusal_of_the_connection_keeps_its_code_and_message()
    {
        var refusal = new ConnectionUnavailableException(Microsoft365TestSupport.ConnectionName, ConnectionFaultCodes.NotAdmitted,
            "This run may not use the connection.");
        await using var harness = ConnectorHarness.Create(configure: services =>
        {
            services.AddMicrosoft365Connector();
            services.AddSingleton<IHttpConnectionApplicator>(new RefusingApplicator(refusal));
        });
        var activity = Microsoft365TestSupport.Activity<SendMail>(harness, send =>
        {
            send.To = "ada@example.com";
            send.Subject = "Hello";
            send.Body = "World";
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
    [InlineData(HttpStatusCode.GatewayTimeout, "", "Unknown")]
    [InlineData(HttpStatusCode.Created, "not json", "Unknown")]
    [InlineData(HttpStatusCode.BadRequest, "", null)]
    public async Task A_teams_message_is_uncertain_unless_graph_refused_it(HttpStatusCode status, string content, string? outcome)
    {
        await using var harness = Microsoft365TestSupport.CreateHarness();
        (harness.Http.ResponseStatus, harness.Http.ResponseContent) = (status, content);
        var activity = Microsoft365TestSupport.Activity<PostTeamsChannelMessage>(harness, post =>
            (post.TeamId, post.ChannelId, post.Content, post.IfUncertain) = ("team", "channel", "Hello", UncertainDelivery.ContinueAsUnknown));

        var transition = await activity.RunAsync();

        Assert.Equal(outcome, transition.Fault is null ? transition.Outcome : null);
    }

    [Theory]
    [InlineData(UncertainDelivery.SendAgain, 2)]
    [InlineData(UncertainDelivery.Fail, 1)]
    public async Task An_unclear_503_repeats_a_message_only_when_the_author_allows_it(UncertainDelivery choice, int requests)
    {
        await using var harness = Microsoft365TestSupport.CreateHarness();
        harness.Http.Enqueue(CannedHttpResponse.WithStatus(HttpStatusCode.ServiceUnavailable, ""));
        harness.Http.Enqueue(CannedHttpResponse.WithStatus(HttpStatusCode.Accepted, ""));
        var activity = Microsoft365TestSupport.Activity<SendMail>(harness, send =>
        {
            (send.To, send.Subject, send.Body, send.IfUncertain) = ("ada@example.com", "Hello", "World", choice);
            send.Retry = new Microsoft365RetryOptions { DelayAsync = (_, _) => Task.CompletedTask };
        });

        var transition = await activity.RunAsync();

        Assert.Equal(requests, harness.Http.Recorded.Count);
        Assert.Equal(choice == UncertainDelivery.Fail ? "DeliveryUnknown" : null, transition.Fault?.Code);
    }
}
