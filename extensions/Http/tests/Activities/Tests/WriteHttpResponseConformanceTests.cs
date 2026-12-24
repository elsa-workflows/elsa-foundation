extern alias ActivityKit;

using System.Text.Json;
using Elsa.Activities.Http.Activities;
using Elsa.Activities.Runtime.Core.Models;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using Contract = global::Elsa.Activities;
using Kit = ActivityKit::Elsa.Activities.Testing;

namespace Elsa.Activities.Http.Tests;

public sealed class WriteHttpResponseConformanceTests
{
    [Theory]
    [InlineData(0, 200, "x-proof")]
    [InlineData(201, 201, "x-proof")]
    [InlineData(201, null, "invalid header")]
    public async Task Response_replays_its_wire_result_or_refuses_invalid_headers(int statusCode, int? expectedStatus, string header)
    {
        var body = JsonSerializer.SerializeToElement(new { accepted = true });
        var services = new ServiceCollection();
        new KernelActivitiesHttpFeature().ConfigureServices(services);
        using var provider = services.BuildServiceProvider();
        var registration = Assert.Single(provider.GetServices<RuntimeActivityRegistration>(), item => item.ActivityType == typeof(WriteHttpResponse));
        await Kit.ActivityConformance.Check(new Kit.ActivityScenario<WriteHttpResponse>(
            () => (WriteHttpResponse)ActivatorUtilities.CreateInstance(provider, registration.ActivityType), async run =>
            {
                var transition = await run.ExecuteAsync(new("run", "response", "-", 0, "effect"));
                if (expectedStatus is null)
                {
                    Assert.Equal(Contract.ActivityTransitionKind.Fault, transition.Kind);
                    Assert.Equal("http.headers.invalid", transition.Fault?.Code);
                    Assert.Null(transition.Result);
                    Assert.Null(transition.Effects);
                    return;
                }

                Assert.Equal(Contract.ActivityTransitionKind.Complete, transition.Kind);
                var result = transition.Result!.Value;
                Assert.Equal(expectedStatus.Value, result.GetProperty("statusCode").GetInt32());
                Assert.Equal("recorded", Assert.Single(result.GetProperty("headers").GetProperty(header).EnumerateArray()).GetString());
                Assert.Equal("application/json", result.GetProperty("contentType").GetString());
                Assert.True(JsonElement.DeepEquals(body, result.GetProperty("body")));
                var reply = Assert.IsType<Contract.Effect.Response>(Assert.Single(transition.Effects!));
                Assert.True(JsonElement.DeepEquals(result, reply.Item!.Value));
            }, (activity, _) =>
            {
                activity.StatusCode = statusCode;
                activity.Body = body;
                activity.ContentType = "application/json";
                activity.Headers = new Dictionary<string, string[]> { [header] = ["recorded"] };
            }));
    }
}
