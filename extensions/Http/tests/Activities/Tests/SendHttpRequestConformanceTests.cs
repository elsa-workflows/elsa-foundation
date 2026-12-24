extern alias ActivityKit;

using System.Net;
using System.Text.Json;
using Elsa.Activities.Http.Activities;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using Contract = global::Elsa.Activities;
using Kit = ActivityKit::Elsa.Activities.Testing;

namespace Elsa.Activities.Http.Tests;

public sealed class SendHttpRequestConformanceTests
{
    private const string Address = "https://example.invalid/conformance";

    [Theory]
    [InlineData("\"" + Address + "\"", true)]
    [InlineData("6", false)]
    public async Task The_installed_callback_replays_success_or_refuses_before_sending(string url, bool accepted)
    {
        using var document = JsonDocument.Parse(url);
        using var transport = new InMemoryTransport();
        await using var provider = SendHttpRequestTestSupport.NewServices(services => services.AddSingleton<IHttpClientFactory>(transport));
        await using var scope = provider.CreateAsyncScope();
        var factory = scope.ServiceProvider.GetRequiredKeyedService<ObjectFactory<Contract.IActivity>>(typeof(SendHttpRequest));
        await Kit.ActivityConformance.Check(new Kit.ActivityScenario<Contract.IActivity>(
            () => factory(scope.ServiceProvider, null), async run =>
            {
                var transition = await run.ExecuteAsync(new("run", "send", "-", 0, "effect"));
                if (accepted)
                {
                    Assert.Equal(Contract.ActivityTransitionKind.Complete, transition.Kind);
                    Assert.Equal("Done", transition.Outcome);
                    Assert.Equal(200, transition.Result!.Value.GetProperty("statusCode").GetInt32());
                }
                else
                {
                    Assert.Equal(Contract.ActivityTransitionKind.Fault, transition.Kind);
                    Assert.Equal("http.request.invalid", transition.Fault?.Code);
                    Assert.Null(transition.Result);
                }

                Assert.Null(transition.Waits);
                Assert.Null(transition.Effects);
            }, (activity, _) => activity.GetType().GetProperty(nameof(SendHttpRequest.Url))!.SetValue(activity, document.RootElement)));

        Assert.Equal(accepted ? 2 : 0, transport.Calls);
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
