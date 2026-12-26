using CShells;
using CShells.Configuration;
using CShells.DependencyInjection;
using CShells.Features;
using CShells.Lifecycle;
using Elsa.Activities.Design.Api;
using Elsa.Api.Capabilities;
using Elsa.Api.Capabilities.Contracts;
using Elsa.Api.Capabilities.Models;
using Elsa.Expressions;
using Elsa.Expressions.Api;
using Elsa.Expressions.Core.Contracts;
using Elsa.Expressions.Core.Models;
using Elsa.Expressions.JavaScript;
using Elsa.Expressions.Liquid;
using Elsa.Workflows.Design.Api;
using Elsa.Workflows.Publishing.Api;
using Elsa.Workflows.Publishing.Api.Capabilities;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Elsa.Architecture.Tests;

public sealed class DomainApiCapabilityRegistrationTests
{
    public static TheoryData<Type, ApiCapabilityDeclaration> DomainFeatures => new()
    {
        { typeof(Elsa.Workflows.Dashboard.WorkflowsDashboardRetainedFeature), new("elsa.api.workflow-dashboard",1,[new("workflow-portfolio","_elsa/workflows/dashboard/definitions"),new("workflow-run-health","_elsa/workflows/dashboard/runs")],"WorkflowsDashboardRetained") },
        { typeof(Elsa.Connections.ConnectionsApiFeature), new("elsa.api.connections",1,[new("connections","connections"),new("connection-picker","connections/picker")],"ConnectionsApi") },
        { typeof(Elsa.Secrets.SecretsApiFeature), new("elsa.api.secrets",1,[new("secrets","secrets"),new("secret-picker","secrets/picker")],"SecretsApi") },
        { typeof(Elsa.Attention.Api.AttentionApiFeature), new("elsa.api.attention",1,[new("attention-items","_elsa/attention/items")],"AttentionApi") },
        { typeof(Elsa.AI.Api.AssistantApiFeature), new("elsa.api.assistant",1,[new("assistant-bootstrap","_elsa/assistant/bootstrap"),new("assistant-sessions","_elsa/assistant/sessions")],"AssistantApi") },
        { typeof(Elsa.Diagnostics.OpenTelemetry.OpenTelemetryFeature), new("elsa.api.open-telemetry",1,[new("telemetry-resources","diagnostics/opentelemetry/resources/search")],"DiagnosticsOpenTelemetry") },
        { typeof(WorkflowsDesignApiFeature), ExpectedApiCapabilities.WorkflowDesign },
        { typeof(ActivitiesDesignApiFeature), ExpectedApiCapabilities.ActivityDesign },
        // The expressions declaration is internal to its API, so its wire values are stated here.
        {
            typeof(ExpressionsApiFeature),
            new ApiCapabilityDeclaration(
                "elsa.api.expressions",
                1,
                [new("expression-descriptors", "expressions/descriptors"), new("variable-types", "expressions/variable-types")],
                "ExpressionsApi")
        },
        {
            typeof(WorkflowsPublishingApiFeature),
            PublishingApiCapabilities.StaticDeclaration with
            {
                Links = PublishingApiCapabilities.StaticDeclaration.Links
                    .Where(link => !link.Rel.Contains("test-run", StringComparison.Ordinal)).ToArray()
            }
        }
    };

    [Theory]
    [MemberData(nameof(DomainFeatures))]
    public void Canonical_domain_api_depends_on_capability_aggregation_and_registers_one_stable_declaration(
        Type featureType,
        ApiCapabilityDeclaration expected)
    {
        var featureAttribute = Assert.Single(featureType.GetCustomAttributes(typeof(ShellFeatureAttribute), inherit: false).Cast<ShellFeatureAttribute>());
        Assert.Contains("ApiCapabilities", featureAttribute.DependsOn.Select(dependency =>
            dependency is Type dependencyType ? ShellBuilder.ResolveFeatureName(dependencyType) : dependency?.ToString()));

        var services = new ServiceCollection();
        ((IShellFeature)Activator.CreateInstance(featureType)!).ConfigureServices(services);
        var declaration = Assert.Single(
            services.Where(descriptor => descriptor.ServiceType == typeof(ApiCapabilityDeclaration))
                .Select(descriptor => descriptor.ImplementationInstance)
                .OfType<ApiCapabilityDeclaration>());

        Assert.Equivalent(expected, declaration, strict: true);
        Assert.All(declaration.Links, link =>
        {
            Assert.False(link.Href.StartsWith('/'));
            Assert.False(Uri.TryCreate(link.Href, UriKind.Absolute, out _));
        });
    }

    [Theory]
    [InlineData(typeof(Elsa.Attention.Api.AttentionApiFeature))]
    [InlineData(typeof(Elsa.Secrets.SecretsApiFeature))]
    [InlineData(typeof(Elsa.Diagnostics.OpenTelemetry.OpenTelemetryFeature))]
    [InlineData(typeof(Elsa.Diagnostics.StructuredLogs.StructuredLogsFeature))]
    public async Task A_standalone_contributor_discovers_and_activates_its_capability_dependency(Type featureType)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
        services.AddCShells(builder => builder
            .WithAssemblies(featureType.Assembly)
            .AddShell("capability-leaf", shell => shell.WithFeature(featureType)));
        await using var root = services.BuildServiceProvider();

        var shell = await root.GetRequiredService<IShellRegistry>().GetOrActivateAsync("capability-leaf");
        await using var scope = shell.BeginScope();
        var features = scope.ServiceProvider.GetRequiredService<IReadOnlyCollection<ShellFeatureDescriptor>>();
        var capabilities = Assert.Single(features, feature => feature.Id == "ApiCapabilities");
        Assert.Equal(typeof(ApiCapabilitiesFeature), capabilities.StartupType);
        var enabled = scope.ServiceProvider.GetRequiredService<ShellSettings>().EnabledFeatures.ToArray();
        Assert.Contains("ApiCapabilities", enabled);
        Assert.True(Array.IndexOf(enabled, "ApiCapabilities") < Array.IndexOf(enabled, ShellBuilder.ResolveFeatureName(featureType)));
    }

    [Fact]
    public async Task Structured_log_capabilities_use_the_host_configured_routes()
    {
        var services = new ServiceCollection();
        new Elsa.Diagnostics.StructuredLogs.StructuredLogsFeature().ConfigureServices(services);
        services.Configure<Elsa.Diagnostics.StructuredLogs.Core.StructuredLogsOptions>(options =>
        {options.RecentPath="/custom/logs";options.SourcesPath="/custom/sources";options.StreamPath="/custom/stream";});
        using var provider = services.BuildServiceProvider();
        var source = Assert.Single(provider.GetServices<IApiCapabilitySource>());
        var declaration = Assert.Single(await source.GetCapabilitiesAsync());
        Assert.Equal("elsa.api.structured-logs",declaration.CapabilityId);
        Assert.Equal(["custom/logs","custom/sources","custom/stream"],declaration.Links.Select(link => link.Href).Order(StringComparer.Ordinal));
    }

    public static TheoryData<string[]> ExpressionLanguageCompositions => new()
    {
        Array.Empty<string>(),
        new[] { "JavaScript" },
        new[] { "Liquid" },
        new[] { "JavaScript", "Liquid" }
    };

    [Theory]
    [MemberData(nameof(ExpressionLanguageCompositions))]
    public async Task Expression_language_features_compose_their_tooling_providers_independently(string[] languages)
    {
        var services = new ServiceCollection();
        new ExpressionsFeature().ConfigureServices(services);
        if (languages.Contains("JavaScript"))
            new JavaScriptFeature().ConfigureServices(services);
        if (languages.Contains("Liquid"))
            new LiquidExpressionsFeature().ConfigureServices(services);

        using var serviceProvider = services.BuildServiceProvider();
        var toolingProviders = serviceProvider.GetServices<IExpressionToolingProvider>().ToList();
        var resolver = serviceProvider.GetRequiredService<IExpressionToolingProviderResolver>();

        Assert.Equal(languages, toolingProviders.Select(provider => provider.ExpressionType).Order(StringComparer.Ordinal));
        foreach (var language in new[] { "JavaScript", "Liquid" })
        {
            if (languages.Contains(language))
                Assert.Same(Assert.Single(toolingProviders, provider => provider.ExpressionType == language), resolver.Find(language));
            else
                Assert.Null(resolver.Find(language));
        }
    }
}
