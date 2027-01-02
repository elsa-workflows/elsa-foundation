using System.Runtime.CompilerServices;
using Elsa.Expressions.Core.Contracts;
using Elsa.Expressions.Core.Models;
using Elsa.Workflows.Design.Api.Capabilities;
using Elsa.Workflows.Design.Core.Contracts;
using Elsa.Workflows.Design.Core.Models;
using Elsa.Workflows.Design.Core.Services;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Elsa.Workflows.Design.Api.Tests.Unit;

public sealed class WorkflowDesignOperationalCapabilitySourceTests
{
    [Fact]
    public async Task Inspection_link_requires_registration_without_activating_the_inspector()
    {
        using var provider = new ServiceCollection()
            .AddScoped<Core.Composition.IActivityComposition>(_ => throw new InvalidOperationException())
            .BuildServiceProvider(validateScopes: true);
        var source = new WorkflowDesignOperationalCapabilitySource(services: provider.GetRequiredService<IServiceProviderIsService>());
        var link = Assert.Single(Assert.Single(await source.GetCapabilitiesAsync()).Links);
        Assert.Equal("activity-inspection", link.Rel);
        Assert.Equal("design/workflows/activities/inspect", link.Href);
    }

    [Fact]
    public async Task Contributes_only_composed_authoring_links()
    {
        var unavailable = await new WorkflowDesignOperationalCapabilitySource().GetCapabilitiesAsync();
        var scopedVariables = (ScopedVariableAuthoringContract)RuntimeHelpers.GetUninitializedObject(typeof(ScopedVariableAuthoringContract));
        var scopedOnly = await new WorkflowDesignOperationalCapabilitySource(scopedVariables).GetCapabilitiesAsync();
        var complete = await new WorkflowDesignOperationalCapabilitySource(
            scopedVariables,
            [new StubInputOptionsProvider()]).GetCapabilitiesAsync();

        Assert.Empty(unavailable);
        Assert.Equal(["scoped-variable-analysis"], Assert.Single(scopedOnly).Links.Select(link => link.Rel));
        Assert.Equal(
            ["activity-input-options", "scoped-variable-analysis"],
            Assert.Single(complete).Links.Select(link => link.Rel).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task Advertises_the_rename_plan_only_when_a_planner_is_composed()
    {
        var planner = new StubRenamePlanner();

        var declaration = Assert.Single(await new WorkflowDesignOperationalCapabilitySource(renamePlanner: planner).GetCapabilitiesAsync());

        var link = Assert.Single(declaration.Links);
        Assert.Equal("scoped-variable-rename-plan", link.Rel);
        Assert.Equal("design/workflows/scoped-variables/rename-plan", link.Href);
    }

    private sealed class StubRenamePlanner : IScriptVariableRenamePlanner
    {
        public ValueTask<ScriptVariableRenamePlan> PlanAsync(
            WorkflowDefinitionState state, string scopeId, string referenceKey, string newName,
            Func<ActivityNode, CancellationToken, ValueTask<string?>>? scriptInputKeyOf = null,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    [Fact]
    public async Task Advertises_expression_tooling_only_when_context_and_provider_are_composed()
    {
        var context = (IExpressionAuthoringContextService)RuntimeHelpers.GetUninitializedObject(typeof(ExpressionAuthoringContextService));
        var provider = new StubExpressionToolingProvider();
        var resolver = new StubExpressionToolingProviderResolver(provider);

        Assert.DoesNotContain(
            await new WorkflowDesignOperationalCapabilitySource(expressionTooling: context).GetCapabilitiesAsync(),
            declaration => declaration.CapabilityId == "expressions.tooling.v1");
        Assert.DoesNotContain(
            await new WorkflowDesignOperationalCapabilitySource(expressionToolingProviders: [provider]).GetCapabilitiesAsync(),
            declaration => declaration.CapabilityId == "expressions.tooling.v1");
        Assert.DoesNotContain(
            await new WorkflowDesignOperationalCapabilitySource(
                expressionTooling: context,
                expressionToolingProviders: [provider]).GetCapabilitiesAsync(),
            declaration => declaration.CapabilityId == "expressions.tooling.v1");

        Assert.DoesNotContain(
            await new WorkflowDesignOperationalCapabilitySource(
                expressionTooling: context,
                expressionToolingProviders: [],
                expressionToolingResolver: resolver).GetCapabilitiesAsync(),
            declaration => declaration.CapabilityId == "expressions.tooling.v1");

        var tooling = Assert.Single((await new WorkflowDesignOperationalCapabilitySource(
            expressionTooling: context,
            expressionToolingProviders: [provider],
            expressionToolingResolver: resolver).GetCapabilitiesAsync()).Where(declaration => declaration.CapabilityId == "expressions.tooling.v1"));

        Assert.Equal(
            ["expression-tooling-completions", "expression-tooling-context", "expression-tooling-descriptors", "expression-tooling-hover", "expression-tooling-symbols", "expression-tooling-validate"],
            tooling.Links.Select(link => link.Rel).Order(StringComparer.Ordinal));
    }

    private sealed class StubInputOptionsProvider : IActivityInputOptionsProvider
    {
        public string Key => "test";
        public ValueTask<IReadOnlyList<ActivityInputOption>> GetOptionsAsync(ActivityInputOptionsContext context, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult<IReadOnlyList<ActivityInputOption>>([]);
    }

    private sealed class StubExpressionToolingProvider : IExpressionToolingProvider
    {
        public string ExpressionType => "Test";
        public ExpressionToolingContractVersion SupportedVersion => ExpressionToolingContractVersion.V1;
        public ValueTask<ExpressionToolingOutcome<ExpressionToolingCapabilities>> GetCapabilitiesAsync(ExpressionToolingRequestScope scope, CancellationToken cancellationToken) => throw new NotSupportedException();
        public ValueTask<ExpressionToolingOutcome<ExpressionToolingItems>> GetCompletionsAsync(ExpressionCompletionRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();
        public ValueTask<ExpressionToolingOutcome<ExpressionHover>> GetHoverAsync(ExpressionHoverRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();
        public ValueTask<ExpressionToolingOutcome<ExpressionDiagnosticSet>> ValidateAsync(ExpressionValidationRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private sealed class StubExpressionToolingProviderResolver(IExpressionToolingProvider provider) : IExpressionToolingProviderResolver
    {
        public IExpressionToolingProvider? Find(string expressionType) =>
            StringComparer.Ordinal.Equals(expressionType, provider.ExpressionType) ? provider : null;
    }
}
