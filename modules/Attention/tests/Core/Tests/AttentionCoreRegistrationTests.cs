using System.Security.Claims;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Elsa.Attention.Core.Tests;

/// <summary>Core works from plain dependency injection, with no web or shell host.</summary>
public sealed class AttentionCoreRegistrationTests
{
    [Fact]
    public async Task An_application_collects_attention_with_its_own_permissions_and_contributors()
    {
        var permissions = new Permissions("orders:read");
        await using var provider = Services(permissions).BuildServiceProvider(validateScopes: true);
        await using var scope = provider.CreateAsyncScope();
        var principal = new ClaimsPrincipal();

        var result = await scope.ServiceProvider.GetRequiredService<IAttentionAggregationService>()
            .AggregateAsync(new AttentionQuery(new AttentionQueryContext(principal, "tenant-1"), ["orders", "billing"]));

        Assert.Equal(
            [("orders", AttentionContributorStatus.Ready), ("billing", AttentionContributorStatus.Forbidden)],
            result.Contributors.Select(x => (x.ContributorId, x.Status)));
        Assert.All(permissions.Callers, caller => Assert.Equal((principal, "tenant-1"), (caller.Principal, caller.TenantId)));
    }

    [Theory]
    [InlineData(0, 5, 2)]
    [InlineData(5, 0, 2)]
    [InlineData(5, 5, -1)]
    public void Invalid_options_are_refused_before_a_contributor_runs(int timeoutSeconds, int items, int calls)
    {
        using var provider = Services(new Permissions())
            .Configure<AttentionOptions>(options =>
            {
                options.ContributorTimeout = TimeSpan.FromSeconds(timeoutSeconds);
                options.MaxItemsPerContributor = items;
                options.MaxDownstreamCallsPerContributor = calls;
            })
            .BuildServiceProvider();
        using var scope = provider.CreateScope();

        Assert.Throws<OptionsValidationException>(() => scope.ServiceProvider.GetRequiredService<IAttentionAggregationService>());
    }

    [Fact]
    public void A_contributor_without_a_permission_is_refused()
    {
        using var provider = Services(new Permissions())
            .AddScoped<IAttentionContributor>(_ => new Contributor("open", permission: ""))
            .BuildServiceProvider();
        using var scope = provider.CreateScope();

        Assert.Throws<ArgumentException>(() => scope.ServiceProvider.GetRequiredService<IAttentionAggregationService>());
    }

    private static IServiceCollection Services(Permissions permissions) => new ServiceCollection()
        .AddLogging()
        .AddSingleton<IAttentionPermissionEvaluator>(permissions)
        .AddScoped<IAttentionContributor>(_ => new Contributor("orders", "orders:read"))
        .AddScoped<IAttentionContributor>(_ => new Contributor("billing", "billing:read"))
        .AddAttentionCore();

    private sealed class Contributor(string id, string permission) : IAttentionContributor
    {
        public AttentionContributorDescriptor Descriptor { get; } = new(id, id, permission);

        public Task<AttentionContribution> EvaluateAsync(AttentionContributorContext context, CancellationToken cancellationToken = default) =>
            Task.FromResult(AttentionContribution.Ready([]));
    }

    private sealed class Permissions(params string[] granted) : IAttentionPermissionEvaluator
    {
        public List<AttentionQueryContext> Callers { get; } = [];

        public Task<bool> IsAllowedAsync(string permission, AttentionQueryContext caller, CancellationToken cancellationToken = default)
        {
            Callers.Add(caller);
            return Task.FromResult(granted.Contains(permission));
        }
    }
}
