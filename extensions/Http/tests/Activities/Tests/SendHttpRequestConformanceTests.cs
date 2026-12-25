using System.Net;
using Elsa.Activities.Http.Activities;
using Xunit;
using Elsa.Activities.Testing;

namespace Elsa.Activities.Http.Tests;

public sealed class SendHttpRequestConformanceTests
{
    private const string Address = "https://example.invalid/conformance";

    [Fact]
    public async Task The_activity_replays_its_response()
    {
        using var transport = new InMemoryTransport();
        await ActivityConformance.Check(new ActivityScenario<SendHttpRequest>(() => new(transport), async run =>
        {
            var transition = await run.ExecuteAsync(new("run", "send", "-", 0, "effect"));

            Assert.Equal(ActivityTransitionKind.Complete, transition.Kind);
            Assert.Equal("Done", transition.Outcome);
            Assert.Equal(200, transition.Result!.Value.GetProperty("statusCode").GetInt32());
            Assert.Null(transition.Waits);
            Assert.Null(transition.Effects);
        }, (activity, _) => activity.Url = new(Address)));

        Assert.Equal(2, transport.Calls);
    }

    private sealed class InMemoryTransport : HttpMessageHandler, IHttpClientFactory
    {
        public int Calls { get; private set; }

        public HttpClient CreateClient(string name) => new(this, disposeHandler: false);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal(Address, request.RequestUri?.AbsoluteUri);
            Calls++;
            return Task.FromResult(SendHttpRequestTestSupport.Respond(HttpStatusCode.OK, "ok"));
        }
    }
}
