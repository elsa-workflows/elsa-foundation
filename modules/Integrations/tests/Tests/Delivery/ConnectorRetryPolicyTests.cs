using Elsa.Integrations.Sdk.Delivery;
using Elsa.Integrations.Sdk.DependencyInjection;
using Microsoft.Extensions.DependencyInjection;

namespace Elsa.Integrations.Tests.Delivery;

public sealed class ConnectorRetryPolicyTests
{
    [Theory]
    [InlineData(null, 1)]
    [InlineData("invalid", 1)]
    [InlineData("-1", 1)]
    [InlineData("0", 0)]
    [InlineData("+2", 2)]
    [InlineData("8", 8)]
    [InlineData("120", 30)]
    [InlineData("Thu, 01 Jan 1970 00:00:00 GMT", 0)]
    public void The_retry_header_selects_a_bounded_wait(string? header, int seconds)
    {
        using var response = new HttpResponseMessage();
        if (header is not null)
            response.Headers.TryAddWithoutValidation("Retry-After", header);

        var delay = new ConnectorRetryPolicy().GetDelay(response.Headers);

        Assert.Equal(TimeSpan.FromSeconds(seconds), delay);
    }

    [Fact]
    public void Adding_the_runtime_preserves_the_host_policy()
    {
        var policy = new ConnectorRetryPolicy { MaxAttempts = 1 };
        var services = new ServiceCollection();
        services.AddSingleton(policy);

        services.AddElsaIntegrationsRuntime();

        using var provider = services.BuildServiceProvider(validateScopes: true);
        using var scope = provider.CreateScope();
        Assert.Same(policy, Assert.Single(scope.ServiceProvider.GetServices<ConnectorRetryPolicy>()));
    }

    [Fact]
    public async Task Cancellation_interrupts_a_pending_wait()
    {
        using var cancellation = new CancellationTokenSource();
        var wait = new ConnectorRetryPolicy().DelayAsync(TimeSpan.FromSeconds(30), cancellation.Token);

        cancellation.Cancel();

        var exception = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => wait);
        Assert.Equal(cancellation.Token, exception.CancellationToken);
    }
}
