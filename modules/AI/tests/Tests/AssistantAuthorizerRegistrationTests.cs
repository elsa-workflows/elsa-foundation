using CShells;
using CShells.DependencyInjection;
using CShells.Features;
using CShells.Lifecycle;
using Elsa.AI.Api;
using Elsa.Events;
using Elsa.AI.Core.Context;
using Elsa.AI.Core.Proposals;
using Elsa.AI.Core.Tools;
using Elsa.AI.Core.Turns;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Elsa.AI.Tests;

public sealed class AssistantAuthorizerRegistrationTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_late_additive_authorizer_aborts_real_shell_activation_with_a_replacement_diagnostic(bool inheritedDefaults)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
        if (inheritedDefaults) services.AddAssistant();
        services.AddCShells(builder => builder
            .WithAssemblies(typeof(AmbiguousAuthorizerFeature).Assembly, typeof(EventsFeature).Assembly)
            .AddShell("assistant-authorizer-conflict", shell => shell.WithFeature<AmbiguousAuthorizerFeature>()));
        await using var root = services.BuildServiceProvider();

        var failure = await Assert.ThrowsAnyAsync<Exception>(() =>
            root.GetRequiredService<IShellRegistry>().GetOrActivateAsync("assistant-authorizer-conflict"));

        var diagnostic = string.Join(" ", ExceptionChain(failure).Select(x => x.Message));
        Assert.Contains(nameof(IAssistantToolAuthorizer), diagnostic);
        Assert.Contains("exactly one", diagnostic);
        Assert.Contains("Replace", diagnostic);
    }

    [Theory]
    [InlineData(typeof(IAssistantToolInvoker))]
    [InlineData(typeof(IAssistantContextCollector))]
    [InlineData(typeof(IAssistantActionProposalExecutor))]
    [InlineData(typeof(IAssistantProposalService))]
    [InlineData(typeof(IAssistantStreamingService))]
    public void A_plain_consumer_cannot_resolve_a_default_authorized_path_with_an_ambiguous_authorizer(Type contract)
    {
        using var root = AssistantTestServices.Create(services =>
        {
            services.AddAssistantApi();
            services.AddScoped<IAssistantToolAuthorizer, AllowTestAssistantToolAuthorizer>();
        });
        using var scope = root.CreateScope();

        var failure = Assert.Throws<InvalidOperationException>(() => scope.ServiceProvider.GetRequiredService(contract));

        Assert.Contains(nameof(IAssistantToolAuthorizer), failure.Message);
        Assert.Contains("exactly one", failure.Message);
        Assert.Contains("Replace", failure.Message);
    }

    [Fact]
    public async Task Repeated_default_and_api_configuration_retains_one_authorizer_and_clean_initialization()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        new EventsFeature().ConfigureServices(services);
        services.AddAssistant();
        services.AddAssistantApi();
        services.AddAssistant();
        services.AddAssistantApi();
        services.AddAssistant();
        Assert.Single(services, descriptor => descriptor.ServiceType == typeof(IAssistantToolAuthorizer));
        using var root = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        using var scope = root.CreateScope();

        foreach (var initializer in scope.ServiceProvider.GetServices<IShellInitializer>())
            await initializer.InitializeAsync(CancellationToken.None);

        Assert.NotNull(scope.ServiceProvider.GetRequiredService<IAssistantToolInvoker>());
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<IAssistantContextCollector>());
    }

    [Fact]
    public async Task An_explicit_authorizer_replacement_keeps_the_real_effect_path_available()
    {
        using var fixture = await ProposalFixture.CreateAsync(new ProposalMutationTool(), configure: services =>
        {
            services.AddAssistantApi();
            services.Replace(ServiceDescriptor.Scoped<IAssistantToolAuthorizer, AllowTestAssistantToolAuthorizer>());
        });
        var proposal = await fixture.ProposeAsync();
        await fixture.ApproveAsync(proposal);

        var applied = await fixture.ExecuteAsync(proposal);

        Assert.True(applied.Value?.Executed);
        Assert.Equal("new", fixture.Mutation!.Value);
        Assert.Equal(1, fixture.Mutation.ExecuteCalls);
        Assert.NotNull(applied.Value!.ToolResult!.Receipt);
    }

    private static IEnumerable<Exception> ExceptionChain(Exception? exception)
    {
        for (; exception is not null; exception = exception.InnerException)
            yield return exception;
    }

    [ShellFeature("AssistantAmbiguousAuthorizerProbe", DependsOn = new object[] { typeof(AssistantApiFeature) })]
    public sealed class AmbiguousAuthorizerFeature : AssistantApiFeature
    {
        public override void ConfigureServices(IServiceCollection services)
        {
            base.ConfigureServices(services);
            services.AddScoped<IAssistantToolAuthorizer, AllowTestAssistantToolAuthorizer>();
        }
    }
}
