using System.Security.Claims;
using Elsa.Activities;
using Elsa.Decisions.Core;
using Elsa.Decisions.Workflows;
using Elsa.Foundation.Identity.Core.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Elsa.Workflows.Engine.Hosting.Tests;

public sealed class DecisionPublicationTests
{
    [Fact]
    public void Repeating_the_feature_registers_the_activity_once()
    {
        var services = new ServiceCollection();
        var feature = new DecisionsWorkflowsFeature();
        feature.ConfigureServices(services);
        feature.ConfigureServices(services);

        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var registration = Assert.Single(scope.ServiceProvider.GetServices<ActivityRegistration>());
        Assert.Equal(EvaluateDecision.ActivityType, registration.Descriptor.Type);
        Assert.True(registration.UsesInvocationIdentity);
        Assert.NotNull(registration.BeforeExecution);
    }

    [Fact]
    public async Task A_plain_host_without_a_publisher_refuses_access_without_installing_HTTP_services()
    {
        var services = new ServiceCollection().AddDecisionsWorkflows();

        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        Assert.Null(scope.ServiceProvider.GetService<IHttpContextAccessor>());
        Assert.Single(scope.ServiceProvider.GetServices<ActivityRegistration>());
        var authorizer = scope.ServiceProvider.GetRequiredService<IDecisionPublicationAuthorizer>();
        await Assert.ThrowsAnyAsync<InvalidOperationException>(() => authorizer.EnsureAsync("tenant", "asset"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void The_scoped_host_selection_wins_in_either_order_and_survives_a_copied_shell(bool hostFirst)
    {
        var services = new ServiceCollection();
        if (hostFirst)
            services.UseDecisionPublicationAuthorizer<HostPublisher>();
        services.AddDecisionsWorkflows();
        new DecisionsWorkflowsFeature().ConfigureServices(services);
        if (!hostFirst)
            services.UseDecisionPublicationAuthorizer<HostPublisher>();

        IServiceCollection child = new ServiceCollection();
        foreach (var descriptor in services)
            child.Add(descriptor);
        new DecisionsWorkflowsFeature().ConfigureServices(child);
        Assert.Throws<InvalidOperationException>(() => child.UseDecisionPublicationAuthorizer<OtherPublisher>());

        using var provider = child.BuildServiceProvider(validateScopes: true);
        using var first = provider.CreateScope();
        using var second = provider.CreateScope();
        var publisher = Assert.Single(first.ServiceProvider.GetServices<IDecisionPublicationAuthorizer>());
        Assert.IsType<HostPublisher>(publisher);
        Assert.Same(publisher, first.ServiceProvider.GetRequiredService<IDecisionPublicationAuthorizer>());
        Assert.NotSame(publisher, second.ServiceProvider.GetRequiredService<IDecisionPublicationAuthorizer>());
    }

    [Theory]
    [InlineData(null)]
    [InlineData(DecisionPermissions.Read)]
    [InlineData(DecisionPermissions.Source)]
    public async Task Publishing_checks_read_then_source_on_the_same_asset_and_stops_at_denial(string? refusedPermission)
    {
        var principal = new ClaimsPrincipal(new ClaimsIdentity("publisher"));
        var permissions = new DecisionPermissionRecorder { RefusedPermission = refusedPermission };
        using var cancellation = new CancellationTokenSource();
        using var provider = PublisherHost(permissions, principal);
        using var scope = provider.CreateScope();
        var authorizer = scope.ServiceProvider.GetRequiredService<IDecisionPublicationAuthorizer>();
        var exception = await Record.ExceptionAsync(() => authorizer.EnsureAsync("tenant", "asset", cancellation.Token));

        if (refusedPermission is null)
            Assert.Null(exception);
        else
            Assert.IsAssignableFrom<InvalidOperationException>(exception);
        var expected = refusedPermission == DecisionPermissions.Read
            ? new[] { DecisionPermissions.Read }
            : [DecisionPermissions.Read, DecisionPermissions.Source];
        Assert.Equal(expected, permissions.Checks.Select(check => check.Context.Permission));
        foreach (var (context, cancellationToken) in permissions.Checks)
        {
            Assert.Same(principal, context.Principal);
            Assert.Equal("tenant", context.TenantId);
            Assert.Equal("asset", context.Resource);
            Assert.Equal(cancellation.Token, cancellationToken);
        }
    }

    [Fact]
    public async Task An_unauthenticated_publisher_is_refused_before_any_permission_check()
    {
        var permissions = new DecisionPermissionRecorder();
        using var provider = PublisherHost(permissions, new ClaimsPrincipal());
        using var scope = provider.CreateScope();
        var authorizer = scope.ServiceProvider.GetRequiredService<IDecisionPublicationAuthorizer>();
        await Assert.ThrowsAnyAsync<InvalidOperationException>(() => authorizer.EnsureAsync("tenant", "asset"));
        Assert.Empty(permissions.Checks);
    }

    private static ServiceProvider PublisherHost(DecisionPermissionRecorder permissions, ClaimsPrincipal publisher)
    {
        var services = new ServiceCollection();
        services.AddSingleton<IPermissionAuthorizationService>(permissions);
        services.AddSingleton<IHttpContextAccessor>(new PublisherContext { HttpContext = new DefaultHttpContext { User = publisher } });
        services.AddDecisionsWorkflows();
        new DecisionsWorkflowsFeature().ConfigureServices(services);
        return services.BuildServiceProvider(validateScopes: true);
    }

    private class HostPublisher : IDecisionPublicationAuthorizer
    {
        public Task EnsureAsync(string tenantId, string assetId, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    private sealed class OtherPublisher : HostPublisher;

    private sealed class PublisherContext : IHttpContextAccessor
    {
        public HttpContext? HttpContext { get; set; }
    }
}
