using CShells.Lifecycle;
using Elsa.Decisions.Core;
using Microsoft.Extensions.DependencyInjection;

namespace Elsa.Decisions.Evaluation.Tests;

public sealed class DecisionRegistrationTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_shell_and_plain_DI_keep_the_same_explicit_choices(bool shellFirst)
    {
        var services = new ServiceCollection();
        var feature = new DecisionsFeature();
        if (shellFirst)
            feature.ConfigureServices(services);

        services.UseDecisionCompiler<HostEngine>().UseDecisionEvaluator<HostEngine>();
        services.AddDecisions();
        if (!shellFirst)
            feature.ConfigureServices(services);

        using var provider = services.BuildServiceProvider(validateScopes: true);
        await Assert.Single(provider.GetServices<IShellInitializer>()).InitializeAsync(CancellationToken.None);
        using var scope = provider.CreateScope();
        Assert.IsType<HostEngine>(Assert.Single(scope.ServiceProvider.GetServices<IDecisionCompiler>()));
        Assert.IsType<HostEngine>(Assert.Single(scope.ServiceProvider.GetServices<IDecisionEvaluator>()));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Competing_selections_fail_in_either_order_without_losing_the_first(bool hostFirst)
    {
        var services = new ServiceCollection();
        if (hostFirst)
            services.UseDecisionCompiler<HostEngine>().UseDecisionEvaluator<HostEngine>();
        else
            services.UseDecisionCompiler<DecisionEngine>().UseDecisionEvaluator<DecisionEngine>();

        services.AddDecisions();
        if (hostFirst)
        {
            Assert.Throws<InvalidOperationException>(() => services.UseDecisionCompiler<DecisionEngine>());
            Assert.Throws<InvalidOperationException>(() => services.UseDecisionEvaluator<DecisionEngine>());
        }
        else
        {
            Assert.Throws<InvalidOperationException>(() => services.UseDecisionCompiler<HostEngine>());
            Assert.Throws<InvalidOperationException>(() => services.UseDecisionEvaluator<HostEngine>());
        }

        using var provider = services.BuildServiceProvider(validateScopes: true);
        using var scope = provider.CreateScope();
        var expected = hostFirst ? typeof(HostEngine) : typeof(DecisionEngine);
        Assert.IsType(expected, Assert.Single(scope.ServiceProvider.GetServices<IDecisionCompiler>()));
        Assert.IsType(expected, Assert.Single(scope.ServiceProvider.GetServices<IDecisionEvaluator>()));
    }

    [Fact]
    public async Task A_keyed_compiler_is_independent_of_the_default_and_its_replacement()
    {
        var services = new ServiceCollection();
        services.AddKeyedScoped<IDecisionCompiler, DecisionEngine>("preview");
        new DecisionsFeature().ConfigureServices(services);
        services.UseDecisionCompiler<HostEngine>();

        using var provider = services.BuildServiceProvider(validateScopes: true);
        await Assert.Single(provider.GetServices<IShellInitializer>()).InitializeAsync(CancellationToken.None);
        using var scope = provider.CreateScope();
        Assert.IsType<HostEngine>(scope.ServiceProvider.GetRequiredService<IDecisionCompiler>());
        Assert.IsType<DecisionEngine>(scope.ServiceProvider.GetRequiredKeyedService<IDecisionCompiler>("preview"));
        Assert.IsType<DecisionEngine>(scope.ServiceProvider.GetRequiredService<IDecisionEvaluator>());
    }

    private sealed class HostEngine : IDecisionCompiler, IDecisionEvaluator
    {
        private readonly DecisionEngine _engine = new();

        public DecisionCompilation Compile(string xml, CancellationToken cancellationToken = default) =>
            _engine.Compile(xml, cancellationToken);

        public DecisionEvaluation Evaluate(DecisionArtifact artifact, IReadOnlyDictionary<string, DecisionValue> inputs,
            int operationBudget = 1_000_000, CancellationToken cancellationToken = default) =>
            _engine.Evaluate(artifact, inputs, operationBudget, cancellationToken);
    }
}
