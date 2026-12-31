using System.Security.Claims;
using Elsa.Foundation.Identity.Core.Authorization;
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
        Assert.All(permissions.Asked, context => Assert.Equal((principal, "tenant-1"), (context.Principal, context.TenantId)));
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

    private static IServiceCollection Services(Permissions permissions) => new ServiceCollection()
        .AddLogging()
        .AddSingleton<IPermissionAuthorizationService>(permissions)
        .AddScoped<IAttentionContributor>(_ => new Contributor("orders"))
        .AddScoped<IAttentionContributor>(_ => new Contributor("billing"))
        .AddAttentionCore();

    private sealed class Contributor(string id) : IAttentionContributor
    {
        public AttentionContributorDescriptor Descriptor { get; } = new(id, id, $"{id}:read");

        public Task<AttentionContribution> EvaluateAsync(AttentionContributorContext context, CancellationToken cancellationToken = default) =>
            Task.FromResult(AttentionContribution.Ready([]));
    }

    private sealed class Permissions(params string[] granted) : IPermissionAuthorizationService
    {
        public List<PermissionEvaluationContext> Asked { get; } = [];

        public ValueTask<PermissionEvaluationResult> AuthorizeAsync(PermissionEvaluationContext context, CancellationToken cancellationToken = default)
        {
            Asked.Add(context);
            return ValueTask.FromResult(granted.Contains(context.Permission) ? PermissionEvaluationResult.Success : PermissionEvaluationResult.Denied());
        }
    }
}
