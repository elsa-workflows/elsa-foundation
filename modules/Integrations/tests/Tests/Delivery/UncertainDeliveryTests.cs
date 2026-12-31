using System.Net;
using Elsa.Activities;
using Elsa.Activities.Http.Connections;
using Elsa.Integrations.Sdk;
using Elsa.Integrations.Sdk.Delivery;
using Elsa.Integrations.Sdk.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Elsa.Integrations.Tests.Delivery;

public sealed class UncertainDeliveryTests
{
    [Theory]
    [InlineData(UncertainDelivery.SendAgain, ActivityTransitionKind.Complete, "Done", 1)]
    [InlineData(UncertainDelivery.Fail, ActivityTransitionKind.Fault, null, 0)]
    [InlineData(UncertainDelivery.ContinueAsUnknown, ActivityTransitionKind.Complete, "Unknown", 0)]
    public async Task The_author_decides_whether_a_message_is_sent_again_after_a_lost_attempt(
        UncertainDelivery choice, ActivityTransitionKind kind, string? outcome, int requests)
    {
        await using var harness = ConnectorHarness.Create();

        var transition = await Send(harness, choice).RunAsync(lostAttempts: 1);

        Assert.Equal((kind, requests), (transition.Kind, harness.Http.Requests.Count));
        if (outcome is null) Assert.Equal("DeliveryUnknown", transition.Fault!.Code);
        else Assert.Equal((outcome, true), (transition.Outcome, transition.Result.HasValue));
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError, true)]
    [InlineData(HttpStatusCode.GatewayTimeout, true)]
    [InlineData(HttpStatusCode.BadRequest, false)]
    [InlineData(HttpStatusCode.TooManyRequests, false)]
    [InlineData(HttpStatusCode.ServiceUnavailable, true)]
    public async Task An_error_response_is_uncertain_unless_the_service_refused_the_message(HttpStatusCode status, bool uncertain)
    {
        await using var harness = ConnectorHarness.Create();
        harness.Http.ResponseStatus = status;

        await AssertUncertainAsync(harness, uncertain);
    }

    [Fact]
    public async Task A_service_that_asks_to_try_later_refused_the_message()
    {
        await using var harness = ConnectorHarness.Create();
        harness.Http.Enqueue(CannedHttpResponse.WithStatus(HttpStatusCode.ServiceUnavailable, "", new Dictionary<string, string> { ["Retry-After"] = "1" }));

        await AssertUncertainAsync(harness, uncertain: false);
    }

    [Theory]
    [InlineData(UncertainDelivery.SendAgain, "Timeout")]
    [InlineData(UncertainDelivery.Fail, "DeliveryUnknown")]
    public async Task A_service_that_never_answers_ends_the_wait(UncertainDelivery choice, string fault)
    {
        await using var harness = ConnectorHarness.Create();
        var activity = Send(harness, choice);
        (activity.Client, activity.AnswerTimeout) = (new HttpClient(new SilentService()), TimeSpan.FromMilliseconds(50));

        Assert.Equal(fault, (await activity.RunAsync()).Fault!.Code);
    }

    [Theory]
    [InlineData(HttpRequestError.ResponseEnded, true)]
    [InlineData(HttpRequestError.NameResolutionError, false)]
    [InlineData(HttpRequestError.ConnectionError, false)]
    public async Task A_lost_connection_is_uncertain_unless_it_never_opened(HttpRequestError error, bool uncertain)
    {
        await using var harness = ConnectorHarness.Create();
        harness.Http.Respond = (_, _) => throw new HttpRequestException(error);

        await AssertUncertainAsync(harness, uncertain);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_host_that_stops_leaves_the_decision_to_the_next_attempt(bool answers)
    {
        await using var harness = ConnectorHarness.Create();
        using var stop = new CancellationTokenSource();
        harness.Http.Respond = (_, _) =>
        {
            stop.Cancel();
            throw answers ? new HttpRequestException(HttpRequestError.ResponseEnded) : new OperationCanceledException(stop.Token);
        };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Send(harness, UncertainDelivery.ContinueAsUnknown).RunAsync(stop.Token));
    }

    private static async Task AssertUncertainAsync(ConnectorHarness harness, bool uncertain)
    {
        if (uncertain) Assert.Equal("Unknown", (await Send(harness, UncertainDelivery.ContinueAsUnknown).RunAsync()).Outcome);
        else await Assert.ThrowsAsync<HttpRequestException>(() => Send(harness, UncertainDelivery.ContinueAsUnknown).RunAsync());
    }

    private static SendNote Send(ConnectorHarness harness, UncertainDelivery choice)
    {
        var activity = ActivatorUtilities.CreateInstance<SendNote>(harness.Services);
        activity.IfUncertain = choice;
        return activity;
    }

    private sealed class SilentService : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return new HttpResponseMessage();
        }
    }

    private sealed class SendNote(IHttpClientFactory clients, IHttpConnectionApplicator connections) : ConnectorActivity<string>(clients, connections)
    {
        public UncertainDelivery IfUncertain { get; set; }
        public HttpClient? Client { get; set; }
        public TimeSpan? AnswerTimeout { get; set; }

        protected override ValueTask<ActivityTransition> ExecuteAsync(ActivityExecutionContext context)
        {
            var delivery = new DeliveryTracker();
            return delivery.DeliverAsync(context, IfUncertain, async cancellationToken =>
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, "https://example.com/notes");
                using var response = await delivery.SendAsync(Client ?? CreateHttpClient(), request, cancellationToken);
                return Complete(await response.EnsureSuccessStatusCode().Content.ReadAsStringAsync(cancellationToken));
            }, AnswerTimeout);
        }
    }
}
