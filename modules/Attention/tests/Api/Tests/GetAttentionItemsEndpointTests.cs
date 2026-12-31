using System.Security.Claims;
using System.Text.Json;
using Elsa.Api.AspNetCore;
using Elsa.Attention.Core;
using Elsa.Foundation.Identity.Authorization;
using Elsa.Foundation.Identity.Core.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;
using Elsa.Testing;

namespace Elsa.Attention.Api.Tests;

public sealed class GetAttentionItemsEndpointTests
{
    [Fact]
    public void Endpoint_is_a_secured_minimal_api_owned_by_the_attention_module()
    {
        var endpoint = GetEndpoint();

        var owner = Assert.IsType<EndpointOwnershipMetadata>(endpoint.Metadata.GetMetadata<EndpointOwnershipMetadata>());
        Assert.Equal("Elsa.Attention.Api", owner.OwnerId);
        Assert.Equal(EndpointAuthoringModels.MinimalApi, endpoint.Metadata.GetMetadata<EndpointAuthoringMetadata>()?.Model);
        var security = Assert.IsType<EndpointSecurityDispositionMetadata>(
            endpoint.Metadata.GetMetadata<EndpointSecurityDispositionMetadata>());
        Assert.Equal(EndpointSecurityDispositionKind.Permission, security.Kind);
        var policy = new PermissionPolicyCodec().Parse(security.Value!);
        Assert.Contains(PermissionKey.Normalize(AttentionPermissions.Read), policy.Descriptor!.Permissions);
        Assert.DoesNotContain(endpoint.Metadata, item => item is Microsoft.AspNetCore.Authorization.AllowAnonymousAttribute);
    }

    [Fact]
    public async Task Repeated_filters_and_tenant_context_are_forwarded_to_aggregation()
    {
        var service = new StubAggregationService();
        var principal = new ClaimsPrincipal(new ClaimsIdentity(
        [
            new Claim(ClaimTypes.NameIdentifier, "user-1"),
            new Claim(IdentityClaimTypes.TenantId, "tenant-1")
        ], "test"));
        var context = CreateContext(service, principal, "?contributorId=workflows.runtime&contributorId=secrets");

        await GetEndpoint().RequestDelegate!(context);

        Assert.Equal(StatusCodes.Status200OK, context.Response.StatusCode);
        Assert.Equal(["workflows.runtime", "secrets"], service.Query!.ContributorIds);
        Assert.Same(principal, service.Query.Context.Principal);
        Assert.Equal("tenant-1", service.Query.Context.TenantId);
    }

    [Fact]
    public async Task Leaving_out_the_filter_selects_no_contributor()
    {
        var service = new StubAggregationService();

        await GetEndpoint().RequestDelegate!(CreateContext(service));

        Assert.True(service.Query!.ContributorIds is null or { Count: 0 });
    }

    [Fact]
    public async Task Enum_values_are_written_in_camel_case()
    {
        var context = CreateContext(new StubAggregationService());

        await GetEndpoint().RequestDelegate!(context);

        context.Response.Body.Position = 0;
        using var body = await JsonDocument.ParseAsync(context.Response.Body);
        var contributors = body.RootElement.GetProperty("contributors");
        Assert.Equal(["ready", "timedOut"], contributors.EnumerateArray().Select(x => x.GetProperty("status").GetString()));
        var item = Assert.Single(contributors[0].GetProperty("items").EnumerateArray());
        Assert.Equal(("warning", "metadata"), (item.GetProperty("severity").GetString(), item.GetProperty("sensitivity").GetString()));
    }

    [Fact]
    public async Task Malformed_filter_returns_request_level_bad_request()
    {
        var context = CreateContext(
            new StubAggregationService(new AttentionQueryException("Contributor IDs cannot be empty.")),
            queryString: "?contributorId=");

        await GetEndpoint().RequestDelegate!(context);

        Assert.Equal(StatusCodes.Status400BadRequest, context.Response.StatusCode);
        context.Response.Body.Position = 0;
        using var body = await JsonDocument.ParseAsync(context.Response.Body);
        Assert.Equal(400, body.RootElement.GetProperty("status").GetInt32());
        Assert.Equal(["Contributor IDs cannot be empty."],
            body.RootElement.GetProperty("errors").GetProperty("generalErrors").EnumerateArray().Select(x => x.GetString()));
    }

    [Fact]
    public async Task Unexpected_aggregation_failure_is_not_converted_to_partial_success()
    {
        // The module endpoint pipeline contains unexpected failures as a sanitized problem: the
        // caller never sees a partial success, and the failure's own message never leaks.
        var context = CreateContext(new StubAggregationService(new InvalidOperationException("aggregation unavailable")));
        context.Response.Body = new MemoryStream();

        await GetEndpoint().RequestDelegate!(context);

        Assert.Equal(StatusCodes.Status500InternalServerError, context.Response.StatusCode);
        context.Response.Body.Position = 0;
        var body = await new StreamReader(context.Response.Body).ReadToEndAsync();
        Assert.DoesNotContain("aggregation unavailable", body);
        Assert.DoesNotContain("items", body);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Contributor_permissions_use_the_same_authorization_service_as_endpoints(bool granted)
    {
        var authorization = new StubAuthorization(granted);
        var services = new ServiceCollection().AddSingleton<IPermissionAuthorizationService>(authorization);
        new AttentionApiFeature().ConfigureServices(services);
        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        var caller = new AttentionQueryContext(new ClaimsPrincipal(), "tenant-1");

        var allowed = await scope.ServiceProvider.GetRequiredService<IAttentionPermissionEvaluator>().IsAllowedAsync("orders:read", caller);

        Assert.Equal(granted, allowed);
        Assert.Equal(new PermissionEvaluationContext(caller.Principal, "orders:read", "tenant-1"), authorization.Asked);
    }

    private static RouteEndpoint GetEndpoint()
    {
        using var services = new ServiceCollection().AddRouting().AddElsaEndpoints().BuildServiceProvider();
        var routes = new TestEndpointRouteBuilder(services);
        AttentionApi.MapAttentionApi(routes);
        return Assert.Single(routes.DataSources.SelectMany(source => source.Endpoints).OfType<RouteEndpoint>());
    }

    private static DefaultHttpContext CreateContext(
        IAttentionAggregationService service,
        ClaimsPrincipal? principal = null,
        string? queryString = null)
    {
        var services = new ServiceCollection().AddLogging();
        new AttentionApiFeature().ConfigureServices(services);
        services.Replace(ServiceDescriptor.Singleton(service));
        var context = new DefaultHttpContext
        {
            RequestServices = services.BuildServiceProvider(),
            User = principal ?? new ClaimsPrincipal(new ClaimsIdentity(authenticationType: "test"))
        };
        context.Response.Body = new MemoryStream();
        if (queryString is not null)
            context.Request.QueryString = new QueryString(queryString);
        return context;
    }

    private sealed class StubAuthorization(bool granted) : IPermissionAuthorizationService
    {
        public PermissionEvaluationContext? Asked { get; private set; }

        public ValueTask<PermissionEvaluationResult> AuthorizeAsync(PermissionEvaluationContext context, CancellationToken cancellationToken = default)
        {
            Asked = context;
            return ValueTask.FromResult(granted ? PermissionEvaluationResult.Success : PermissionEvaluationResult.Denied());
        }
    }

    private sealed class StubAggregationService(Exception? exception = null) : IAttentionAggregationService
    {
        public AttentionQuery? Query { get; private set; }

        public Task<AttentionAggregationResult> AggregateAsync(AttentionQuery query, CancellationToken cancellationToken = default)
        {
            Query = query;
            if (exception is not null)
                return Task.FromException<AttentionAggregationResult>(exception);

            return Task.FromResult(new AttentionAggregationResult(
                DateTimeOffset.UtcNow,
                [
                    new AttentionContributorResult(
                        "workflows.runtime", "Workflow runtime", AttentionContributorStatus.Ready,
                        DateTimeOffset.UtcNow, 1, false,
                        [
                            new AttentionItem(
                                "run", "1", AttentionSeverity.Warning, "A run failed", null, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, 1,
                                new AttentionDestination("/runs", "Inspect"), [], AttentionSensitivity.Metadata)
                        ]),
                    new AttentionContributorResult(
                        "secrets", "Secrets", AttentionContributorStatus.TimedOut,
                        DateTimeOffset.UtcNow, 0, false, [], "CONTRIBUTOR_TIMEOUT")
                ]));
        }
    }
}
