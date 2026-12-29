using Elsa.Http.Core.Routing;
using Elsa.Workflows.Runtime.Core.StandaloneTriggers;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Elsa.Workflows.Runtime.Http.Tests;

public sealed class HttpReservationPolicyTests
{
    [Theory]
    [InlineData("orders/{id}", "POST", "orders/{orderId}", "post", true)]
    [InlineData("ORDERS/{id}", "POST", "orders/{orderId}", "POST", true)]
    [InlineData("orders/{id}", "POST", "orders/{orderId}", "GET", false)]
    [InlineData("orders/{id:int}", "POST", "orders/{name:int}", "POST", true)]
    [InlineData("orders/{id:int}", "POST", "orders/{name:guid}", "POST", false)]
    [InlineData("files/{*rest}", "POST", "files/{**path}", "POST", true)]
    [InlineData("files/{*rest}", "POST", "files/{path}", "POST", false)]
    [InlineData("~user", "POST", "~user", "POST", true)]
    [InlineData("", "POST", "", "POST", true)]
    [InlineData("", "POST", "orders", "POST", false)]
    [InlineData("orders/{id}", "POST", "other/{name}", "POST", false)]
    public void Two_claims_conflict_when_they_take_the_same_requests(
        string firstRoute, string firstMethod, string secondRoute, string secondMethod, bool expected)
    {
        using var provider = Provider(); var policy = Assert.Single(provider.GetServices<IIngressReservationPolicy>());
        var first = Claim(firstRoute, firstMethod); var second = Claim(secondRoute, secondMethod);
        Assert.Equal(expected, policy.Conflicts(first, second));
        Assert.Equal(expected, policy.Conflicts(second, first));
        if (firstRoute != secondRoute) Assert.NotEqual(first.StimulusHash, second.StimulusHash);
    }

    [Theory]
    [InlineData("route")] [InlineData("syntax")] [InlineData("no method")] [InlineData("method")] [InlineData("type")]
    public void Malformed_claims_refuse_with_a_contextual_domain_failure(string defect)
    {
        using var provider = Provider(); var policy = Assert.Single(provider.GetServices<IIngressReservationPolicy>());
        var first = Claim("orders/{id}", "POST");
        var metadata = first.Metadata.ToDictionary(item => item.Key, item => item.Value);
        if (defect == "route") metadata.Remove(HttpEndpointRouting.TemplateMetadataKey);
        if (defect == "syntax") metadata[HttpEndpointRouting.TemplateMetadataKey] = "orders/{";
        if (defect == "no method") metadata.Remove(HttpEndpointRouting.MethodMetadataKey);
        if (defect == "method") metadata[HttpEndpointRouting.MethodMetadataKey] = "bad method";
        var malformed = first with { StimulusType = defect == "type" ? "foreign" : first.StimulusType, Metadata = metadata };
        var failure = Assert.Throws<TriggerOperationException>(() => policy.Conflicts(first, malformed));
        Assert.Equal("unavailable", failure.Code); Assert.NotNull(failure.InnerException);
    }

    [Fact]
    public void Repeated_feature_configuration_installs_one_semantic_policy()
    {
        var services = new ServiceCollection(); var feature = new WorkflowsRuntimeStandaloneHttpFeature();
        feature.ConfigureServices(services); feature.ConfigureServices(services);
        using var provider = services.BuildServiceProvider();
        Assert.Equal(HttpEndpointRouting.StimulusType, Assert.Single(provider.GetServices<IIngressReservationPolicy>()).StimulusType);
    }

    private static ServiceProvider Provider()
    { var services = new ServiceCollection(); new WorkflowsRuntimeStandaloneHttpFeature().ConfigureServices(services); return services.BuildServiceProvider(); }
    private static RuntimeIngressReservationDescriptor Claim(string route, string method) =>
        new(HttpEndpointRouting.StimulusType, "original-identity:" + route + ":" + method, new Dictionary<string, string>
        {
            [HttpEndpointRouting.TemplateMetadataKey] = route,
            [HttpEndpointRouting.MethodMetadataKey] = method
        });
}
