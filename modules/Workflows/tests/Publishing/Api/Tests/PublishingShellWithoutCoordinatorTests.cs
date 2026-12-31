using CShells.DependencyInjection;
using CShells.Lifecycle;
using Elsa.Events;
using Elsa.Workflows.Design.Validations;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Elsa.Workflows.Publishing.Api.Tests;

/// <summary>
/// Publishing keeps what is published and serves nothing: the shell's activation coordinator does. A shell that selects
/// Publishing and no feature with a coordinator could publish nothing, so it does not start.
/// </summary>
public sealed class PublishingShellWithoutCoordinatorTests
{
    [Fact]
    public async Task A_shell_that_publishes_without_a_feature_that_activates_refuses_to_start()
    {
        const string shellName = "publishing-only";
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddCShells(shells => shells
            .WithAssemblyContaining<WorkflowsPublishingFeature>()
            .WithAssemblyContaining<WorkflowDesignValidationsFeature>()
            .WithAssemblyContaining<EventsFeature>()
            .AddShell(shellName, shell => shell.WithFeature<WorkflowsPublishingFeature>()));
        await using var host = services.BuildServiceProvider(validateScopes: true);

        var refused = await Assert.ThrowsAnyAsync<Exception>(() => host.GetRequiredService<IShellRegistry>().GetOrActivateAsync(shellName));

        Assert.Contains("no feature that activates what it publishes", refused.ToString(), StringComparison.Ordinal);
        Assert.Contains("WorkflowsEngineHosting", refused.ToString(), StringComparison.Ordinal);
        Assert.Contains("WorkflowsRuntimeHosting", refused.ToString(), StringComparison.Ordinal);
    }
}
