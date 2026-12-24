using CShells;
using CShells.AspNetCore.Configuration;
using CShells.AspNetCore.Extensions;
using CShells.DependencyInjection;
using CShells.FastEndpoints.Features;
using CShells.Features;
using CShells.Lifecycle;
using Elsa.Activities.Design.Api;
using Elsa.Activities.Design.Api.Authorization;
using Elsa.Activities.Design.Api.Commands;
using Elsa.Activities.Design.Api.Models;
using Elsa.Activities.Design.Api.Requests;
using Elsa.Activities.Design.Api.Services;
using Elsa.Activities.Design.Core.Models;
using Elsa.Activities.Graph.Design;
using Elsa.Api.AspNetCore;
using Elsa.Api.Capabilities;
using Elsa.Api.Capabilities.Models;
using Elsa.Api.Compatibility.Testing.Baselines;
using Elsa.Api.Compatibility.Testing.Manifests;
using Elsa.Api.Compatibility.Testing.Security;
using Elsa.Diagnostics.StructuredLogs;
using Elsa.Diagnostics.StructuredLogs.Endpoints;
using Elsa.Expressions;
using Elsa.Expressions.Api;
using Elsa.Foundation.Identity;
using Elsa.Foundation.Identity.Core.Authorization;
using Elsa.Foundation.Identity.Extensions;
using Elsa.Mediator;
using Elsa.Mediator.Core.Contracts;
using Elsa.Studio.Preferences.Api;
using Elsa.Studio.Preferences.Core;
using Elsa.Workflows.Design.Api;
using Elsa.Workflows.Design.Api.Models;
using Elsa.Workflows.Design.Core.Contracts;
using Elsa.Workflows.Design.Core.Services;
using Elsa.Workflows.Publishing.Api;
using Elsa.Workflows.Publishing.Core.Models;
using Elsa.Workflows.Runtime.KernelApi;
using Elsa.Workflows.Runtime.KernelHost;
using Elsa.ActorFoundation.Hosting;
using Kernel.Foundation.Contracts;
using FastEndpoints;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Primitives;
using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using Xunit;
using static Elsa.Architecture.Tests.RepoPaths;

namespace Elsa.Architecture.Tests;

public sealed class DomainManagementApiCompositionTests
{
    private const string ActivitiesDesignOwner = "Elsa.Activities.Design.Api";

    private static readonly string[] ExpectedCapabilities =
    [
        "elsa.api.activity-design",
        "elsa.api.expressions",
        "elsa.api.publishing",
        "elsa.api.runtime",
        "elsa.api.structured-logs",
        "elsa.api.workflow-design"
    ];

    private static IEnumerable<string> ExpectedCapabilitiesWithDataSelection =>
        ExpectedCapabilities.Append("elsa.api.activity-data-selection").Order(StringComparer.Ordinal);

    private static readonly EndpointIdentity ActivityDataContextRoute =
        new("/design/activities/drafts/{draftId}/activity-data/context", "POST");

    private static readonly EndpointIdentity ActivityCandidateValidationRoute =
        new("/design/activities/drafts/{draftId}/candidate-validation", "POST");

    private static readonly EndpointIdentity[] ExpectedActivitiesDesignRoutes =
    [
        new("/design/activities/availability/settings", "GET"),
        new("/design/activities/availability/diagnostics", "GET"),
        new("/design/activities/availability/settings", "PUT"),
        new("/design/activities/authoring-capabilities", "GET"),
        new("/design/activities/catalog", "GET"),
        new("/design/activities/definitions", "POST"),
        new("/design/activities/definitions/{definitionId}/fork-previews", "POST"),
        new("/design/activities/definitions", "GET"),
        new("/design/activities/definitions/{definitionId}", "GET"),
        new("/design/activities/definitions/{definitionId}", "PATCH"),
        new("/design/activities/definitions/{definitionId}", "DELETE"),
        new("/design/activities/definitions/{definitionId}/restore", "POST"),
        new("/design/activities/definitions/{definitionId}/recommendation", "PUT"),
        new("/design/activities/definitions/picker", "GET"),
        new("/design/activities/definitions/{definitionId}/drafts", "GET"),
        new("/design/activities/definitions/{definitionId}/drafts", "POST"),
        new("/design/activities/definitions/{definitionId}/versions", "GET"),
        new("/design/activities/drafts/{draftId}", "GET"),
        new("/design/activities/drafts/{draftId}", "PUT"),
        new("/design/activities/drafts/{draftId}/presentation", "PATCH"),
        new("/design/activities/drafts/{draftId}/conflict-copies", "POST"),
        new("/design/activities/drafts/{draftId}/validate", "POST"),
        new("/design/activities/drafts/{draftId}/migrate-provider", "POST"),
        new("/design/activities/drafts/{draftId}/contract-proposals", "POST"),
        new("/design/activities/drafts/{draftId}/contract-proposals/apply", "POST"),
        new("/design/activities/drafts/{draftId}", "DELETE"),
        new("/design/activities/drafts/{draftId}/diff", "POST"),
        new("/design/activities/fork-candidates/{candidateId}/apply", "POST"),
        new("/design/activities/forks/{idempotencyKey}", "GET"),
        new("/design/activities/versions/{versionId}/dependencies", "GET"),
        new("/design/activities/versions/{versionId}/export", "GET"),
        new("/design/activities/versions/{fromVersionId}/diff/{toVersionId}", "GET"),
        new("/design/activities/versions/{versionId}", "GET"),
        new("/design/activities/versions/{versionId}/retire", "POST"),
        new("/design/activities/versions/{versionId}/restore", "POST"),
        new("/design/activities/versions/{versionId}/revoke", "POST"),
        new("/design/activities/versions/{versionId}/candidate-validation", "POST"),
        new("/design/activities/upgrade-plans", "POST"),
        new("/design/activities/upgrade-plans/{planId}", "GET"),
        new("/design/activities/upgrade-plans/{planId}/apply", "POST"),
        new("/design/activities/upgrade-plans/{planId}/receipts/{receiptId}", "GET"),
        new("/design/activities/upgrade-plans/{planId}/refresh", "POST")
    ];

    private static readonly EndpointIdentity[] ExpectedPublishingRoutes =
    [
        new("/publishing/activities", "GET"),
        new("/publishing/activities/{activityId}/construct", "GET"),
        new("/publishing/incident-strategies", "GET"),
        new("/publishing/value-conversion/profiles", "GET"),
        new("/publishing/workflows/{versionId:regex(^(?!drafts$).+$)}/preflight", "POST"),
        new("/publishing/workflows/preflight", "POST"),
        new("/publishing/workflows/{definitionId}/slots/{slotName}", "DELETE"),
        new("/publishing/workflows/{definitionId}/slots/{slotName}/restore", "POST"),
        new("/publishing/workflows/{definitionId}/slots/{slotName}/unpublish/{expectedRevision}", "POST"),
        new("/publishing/publications/{publicationId}", "GET"),
        new("/publishing/workflows/{definitionId}/policy", "GET"),
        new("/publishing/workflows/{definitionId}/policy", "PUT"),
        new("/publishing/workflows/{versionId:regex(^(?!drafts$).+$)}/publish", "POST"),
        new("/publishing/workflows/{versionId:regex(^(?!drafts$).+$)}/executable-export", "GET"),
        new("/publishing/workflows/{versionId:regex(^(?!drafts$).+$)}/test-runs", "POST"),
        new("/publishing/workflows/drafts/test-runs", "POST"),
        new("/publishing/workflows/drafts/test-run-options", "POST"),
        new("/publishing/workflow-test-runs/{testRunId}", "GET"),
        new("/publishing/workflow-test-runs/{testRunId}/stop", "POST"),
        new("/publishing/workflow-test-runs/{testRunId}/waits", "GET"),
        new("/publishing/workflow-test-runs/{testRunId}/events", "POST"),
        new("/publishing/preflight", "POST"),
        new("/design/activities/drafts/{draftId}/publication-preflight", "POST"),
        new("/design/activities/drafts/{draftId}/publish", "POST"),
        new("/design/activities/publications/{idempotencyKey}", "GET"),
        new("/publishing/activity-drafts/{draftId}/test-runs", "POST"),
        new("/publishing/activity-test-runs/{testRunId}", "GET"),
        new("/publishing/activity-drafts/{draftId}/test-runs/idempotency/{idempotencyKey}", "GET"),
        new("/publishing/activity-test-runs/{testRunId}/cancel", "POST"),
        new("/publishing/activity-versions/{versionId}/test-runs", "POST"),
        new("/publishing/activity-versions/{versionId}/test-runs/idempotency/{idempotencyKey}", "GET")
    ];

    [Fact]
    public async Task Custom_host_exposes_representative_domain_journeys_without_Elsa_Server()
    {
        await using var host = await CustomManagementHost.StartAsync(includeExpressions: true);

        Assert.DoesNotContain(
            typeof(DomainManagementApiCompositionTests).Assembly.GetReferencedAssemblies(),
            reference => string.Equals(reference.Name, "Elsa.Workbench.Host", StringComparison.Ordinal));

        await host.AssertJourneyAsync(HttpMethod.Get, "/design/workflows/definitions");
        await host.AssertJourneyAsync(HttpMethod.Get, "/design/activities/catalog");
        await host.AssertJourneyAsync(HttpMethod.Get, "/expressions/descriptors");
        await host.AssertJourneyAsync(HttpMethod.Post, "/publishing/workflows/version-1/publish", new { });
        await host.AssertJourneyAsync(HttpMethod.Get, "/runtime/workflows/executables");

        // The response types are internal to the expressions API; Studio reads this JSON, and so does the journey.
        using var expressions = JsonDocument.Parse(await host.Client.GetStringAsync("/expressions/descriptors"));
        var items = expressions.RootElement.GetProperty("items").EnumerateArray().ToArray();
        Assert.Equal(new[] { "Input", "Literal", "Object", "Variable" }, items.Select(x => x.GetProperty("type").GetString()));
        Assert.Equal(new[] { "reference", "literal", "structured", "reference" }, items.Select(x => x.GetProperty("editingMode").GetString()));

        var capabilities = await host.Client.GetFromJsonAsync<ApiCapabilitiesDocument>("/capabilities");
        Assert.NotNull(capabilities);
        Assert.Equal(ExpectedCapabilitiesWithDataSelection, capabilities.Capabilities.Select(x => x.Id).Order(StringComparer.Ordinal));
        var dataSelection = Assert.Single(capabilities.Capabilities, capability => capability.Id == "elsa.api.activity-data-selection");
        Assert.Equal("1", dataSelection.ContractVersion);
        Assert.Equal(new[] { "activity-data-context", "workflow-data-context" }, dataSelection.Links.Select(link => link.Rel).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task Representative_host_manifest_is_stable_reviewed_and_permission_owned()
    {
        await using var host = await CustomManagementHost.StartAsync(includeExpressions: true, allowAnonymous: false);

        var captures = Enumerable.Range(0, 10)
            .Select(_ => new EndpointManifestBuilder(host.EndpointDataSources).BuildJson())
            .ToArray();
        Assert.Single(captures.Distinct(StringComparer.Ordinal));

        var baselinePath = Path.Join(RepoRoot, "essentials", "tests", "Architecture", "Tests", "Baselines", "endpoint-manifest.json");
        // Git keeps this JSON baseline without a mandated final line ending; compare the
        // serialized document while ignoring only that transport detail.
        Assert.Equal(BaselineFile.Read(baselinePath).TrimEnd(), captures[0].TrimEnd());

        var manifest = new EndpointManifestBuilder(host.EndpointDataSources).Build();
        var permissions = new PermissionOwnershipValidator(host.Services.GetServices<IPermissionContributor>())
            .Validate(manifest.Entries);
        Assert.True(permissions.IsValid, string.Join(Environment.NewLine, permissions.Issues.Select(issue =>
            $"{issue.Code}: {issue.Endpoint}: {issue.Message}")));
    }

    [Fact]
    public async Task Combined_host_maps_activities_design_and_publishing_exactly_once_alongside_migrated_owners()
    {
        await using var host = await CustomManagementHost.StartAsync(includeExpressions: true, allowAnonymous: false);

        var manifest = new EndpointManifestBuilder(host.EndpointDataSources).Build();
        var activities = manifest.Entries
            .Where(entry => string.Equals(entry.Owner, ActivitiesDesignOwner, StringComparison.Ordinal))
            .ToArray();
        var identities = activities.SelectMany(entry => entry.Identities).ToArray();
        var publishing = manifest.Entries
            .Where(entry => string.Equals(entry.Owner, "Elsa.Workflows.Publishing.Api", StringComparison.Ordinal))
            .ToArray();
        var publishingIdentities = publishing.SelectMany(entry => entry.Identities).ToArray();

        // Retain the reviewed legacy inventory; classify the context and candidate operations explicitly.
        Assert.Equal(42, ExpectedActivitiesDesignRoutes.Length);
        var expectedActivities = ExpectedActivitiesDesignRoutes.Append(ActivityDataContextRoute).Append(ActivityCandidateValidationRoute).ToArray();
        Assert.Equal(expectedActivities.Length, activities.Length);
        Assert.Equal(expectedActivities.Length, identities.Length);
        Assert.Equal(
            expectedActivities.OrderBy(identity => identity.ToString(), StringComparer.Ordinal),
            identities.OrderBy(identity => identity.ToString(), StringComparer.Ordinal));
        Assert.Equal(expectedActivities.Length, identities.Distinct().Count());
        Assert.All(activities, entry =>
        {
            Assert.Equal("Minimal API", entry.AuthoringModel);
            Assert.Equal(EndpointOwnerKind.Module, entry.OwnerKind);
            Assert.StartsWith("ElsaActivitiesDesignApiEndpoints", entry.SourceIdentity, StringComparison.Ordinal);
            Assert.NotNull(entry.SecurityDisposition);
        });

        Assert.Equal(ExpectedPublishingRoutes.Length, publishing.Length);
        Assert.Equal(ExpectedPublishingRoutes.Length, publishingIdentities.Length);
        Assert.Equal(
            ExpectedPublishingRoutes.OrderBy(identity => identity.ToString(), StringComparer.Ordinal),
            publishingIdentities.OrderBy(identity => identity.ToString(), StringComparer.Ordinal));
        Assert.Equal(ExpectedPublishingRoutes.Length, publishingIdentities.Distinct().Count());
        Assert.All(publishing, entry =>
        {
            Assert.Equal("Minimal API", entry.AuthoringModel);
            Assert.Equal(EndpointOwnerKind.Module, entry.OwnerKind);
            Assert.StartsWith("ElsaWorkflowsPublishingApiEndpoints", entry.SourceIdentity, StringComparison.Ordinal);
            Assert.NotNull(entry.SecurityDisposition);
        });

        Assert.Contains(manifest.Entries, entry =>
            entry.Owner == "Elsa.Workflows.Design.Api" && entry.AuthoringModel == "Minimal API");
        Assert.Contains(manifest.Entries, entry =>
            entry.Owner == "Elsa.Workflows.Runtime.Api" && entry.AuthoringModel == "Minimal API");
        Assert.Contains(manifest.Entries, entry =>
            entry.Owner == "Elsa.Expressions.Api" && entry.AuthoringModel == "Minimal API");
        Assert.Contains(manifest.Entries, entry =>
            entry.Owner == "Elsa.Workflows.Publishing.Api" && entry.AuthoringModel == "Minimal API");

        await host.AssertJourneyAsync(HttpMethod.Get, "/design/activities/catalog");
        await host.AssertJourneyAsync(HttpMethod.Get, "/design/activities/availability/diagnostics");
        await host.AssertJourneyAsync(HttpMethod.Get, "/design/activities/authoring-capabilities");
        await host.AssertJourneyAsync(HttpMethod.Get, "/design/workflows/definitions");
        await host.AssertJourneyAsync(HttpMethod.Post, "/publishing/workflows/version-1/publish", new { });
    }

    [Fact]
    public async Task Omitted_domain_has_neither_routes_nor_capability_while_installed_domains_remain_available()
    {
        await using var host = await CustomManagementHost.StartAsync(includeExpressions: false);

        await host.AssertJourneyAsync(HttpMethod.Get, "/design/workflows/definitions");
        await host.AssertJourneyAsync(HttpMethod.Get, "/design/activities/catalog");
        await host.AssertJourneyAsync(HttpMethod.Post, "/publishing/workflows/version-1/publish", new { });
        await host.AssertJourneyAsync(HttpMethod.Get, "/runtime/workflows/executables");

        var omittedRoute = await host.Client.SendAsync(new HttpRequestMessage(HttpMethod.Options, "/expressions/descriptors"));
        Assert.Equal(HttpStatusCode.NotFound, omittedRoute.StatusCode);

        var capabilities = await host.Client.GetFromJsonAsync<ApiCapabilitiesDocument>("/capabilities");
        Assert.NotNull(capabilities);
        Assert.Equal(
            ExpectedCapabilitiesWithDataSelection.Where(x => x != "elsa.api.expressions"),
            capabilities.Capabilities.Select(x => x.Id).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task Activity_availability_diagnostics_is_retrievable_without_request_input()
    {
        await using var host = await CustomManagementHost.StartAsync(includeExpressions: false);

        var diagnostics = await host.Client.GetFromJsonAsync<ActivityAvailabilityDiagnostics>(
            "/design/activities/availability/diagnostics");

        Assert.NotNull(diagnostics);
        Assert.Empty(diagnostics.Items);
        Assert.Empty(diagnostics.Sets);
    }

    [Fact]
    public async Task Stock_server_shell_advertises_one_graph_design_provider_through_authoring_capabilities()
    {
        var enabledFeatures = new HashSet<string>(StringComparer.Ordinal)
        {
            "ActivitiesDesignApi",
            "ActivitiesGraphDesign",
            "ApiCapabilities",
            "Expressions",
            "FoundationIdentityAbstractions",
            "Mediator",
            "WorkflowsPublishingApi",
            "WorkflowDesignValidations"
        };
        var overrides = StockServerFeatureNames()
            .Where(feature => !enabledFeatures.Contains(feature))
            .ToDictionary(
                feature => $"CShells:Shells:default:Features:{feature}",
                _ => (string?)"false",
                StringComparer.Ordinal);
        overrides["CShells:Shells:default:Features:DomainManagementTestAuthentication"] = "true";

        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            EnvironmentName = Environments.Development
        });
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        builder.Configuration
            .AddJsonFile(StockServerConfigurationPath)
            .AddInMemoryCollection(overrides);
        builder.Services.AddAuthorization();
        builder.Services.Configure<FoundationIdentityOptions>(options =>
            options.NormalizedAuthenticationTypes = new HashSet<string>(["test"], StringComparer.Ordinal));
        builder.Services.AddCShellsAspNetCore(shells => shells
            .WithAssemblies(
                typeof(FastEndpointsFeature).Assembly,
                typeof(FoundationIdentityAbstractionsFeature).Assembly,
                typeof(ActivitiesDesignApiFeature).Assembly,
                typeof(GraphActivitiesDesignFeature).Assembly,
                // The publish engine split moved the workflow-publish feature out of
                // WorkflowsPublishingApi into the endpoint-free WorkflowsPublishing engine, which both
                // WorkflowsPublishingApi and GraphActivitiesDesign now DependsOn. Seed the engine and its
                // Events feature assembly so shell composition can discover it.
                typeof(Elsa.Workflows.Publishing.WorkflowsPublishingFeature).Assembly,
                typeof(Elsa.Events.EventsFeature).Assembly,
                // The production Workbench catalog already includes this assembly. This reduced
                // fixture must also discover the mandatory shared authority required by both owners.
                typeof(Elsa.Workflows.Design.Validations.WorkflowDesignValidationsFeature).Assembly,
                typeof(ExpressionsFeature).Assembly,
                typeof(MediatorFeature).Assembly,
                typeof(DomainManagementApiCompositionTests).Assembly)
            .WithAuthenticationAndAuthorization()
            .WithConfigurationProvider(builder.Configuration)
            .WithWebRouting(options => options.EnablePathRouting = true));

        await using var app = builder.Build();
        app.Use(async (context, next) =>
        {
            context.User = new ClaimsPrincipal(new ClaimsIdentity(
                [
                    new Claim(IdentityClaimTypes.Normalized, "v1"),
                    new Claim(IdentityClaimTypes.TenantId, "tenant-a"),
                    new Claim(IdentityClaimTypes.Permission, ActivityDesignPermissions.Read),
                    new Claim(IdentityClaimTypes.Permission, HttpContextActivityDesignAuthorizationContext.AuthorPermission)
                ],
                "test"));
            await next(context);
        });
        app.MapShells();
        app.UseAuthentication();
        app.UseAuthorization();
        await app.StartAsync();

        var registry = app.Services.GetRequiredService<IShellRegistry>();
        var shell = await registry.GetOrActivateAsync("default");
        var shellSettings = shell.ServiceProvider.GetRequiredService<ShellSettings>();
        Assert.DoesNotContain("FastEndpoints", shellSettings.EnabledFeatures);
        Assert.Contains("DomainManagementTestAuthentication", shellSettings.EnabledFeatures);
        Assert.Contains("ActivitiesDesignApi", shellSettings.EnabledFeatures);
        Assert.Contains("ActivitiesGraphDesign", shellSettings.EnabledFeatures);
        Assert.Contains("WorkflowDesignValidations", shellSettings.EnabledFeatures);
        var routePatterns = app.Services.GetServices<EndpointDataSource>()
            .Concat(shell.ServiceProvider.GetServices<EndpointDataSource>())
            .SelectMany(source => source.Endpoints)
            .OfType<RouteEndpoint>()
            .Select(endpoint => endpoint.RoutePattern.RawText)
            .Where(pattern => pattern is not null)
            .ToArray();
        Assert.Contains(
            "/design/activities/authoring-capabilities",
            routePatterns,
            StringComparer.Ordinal);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.First()) };
        var response = await client.GetAsync("/design/activities/authoring-capabilities");
        var responseBody = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, $"Authoring capabilities returned {(int)response.StatusCode}: {responseBody}");
        var capabilities = JsonSerializer.Deserialize<ActivityAuthoringCapabilitiesView>(responseBody, new JsonSerializerOptions(JsonSerializerDefaults.Web));

        Assert.NotNull(capabilities);
        var provider = Assert.Single(capabilities.Providers);
        Assert.Equal("elsa.activity-graph", provider.ProviderKey);
        Assert.Equal("Activity Graph", provider.DisplayName);
        Assert.Equal(["1", "2"], provider.ManifestSchemas.Select(x => x.SchemaVersion).Order(StringComparer.Ordinal));
        Assert.All(provider.ManifestSchemas, schema => Assert.True(schema.IsAuthorable));
        Assert.Empty(provider.RequiredOutcomes);
    }

    private static IReadOnlyCollection<string> StockServerFeatureNames()
    {
        using var document = JsonDocument.Parse(File.ReadAllText(StockServerConfigurationPath));
        return document.RootElement
            .GetProperty("CShells")
            .GetProperty("Shells")
            .GetProperty("default")
            .GetProperty("Features")
            .EnumerateObject()
            .Select(feature => feature.Name)
            .ToArray();
    }

    private static string StockServerConfigurationPath =>
        Path.Combine(RepoRoot, "server/apps", "Elsa.Workbench.Host", "shells.json");

    [ShellFeature(name: "ApiCapabilities")]
    public sealed class ApiCapabilitiesDependencyFeature : IShellFeature
    {
        public void ConfigureServices(IServiceCollection services)
        {
        }
    }

    [ShellFeature(name: "DomainManagementTestAuthentication")]
    public sealed class DomainManagementTestAuthenticationFeature : IShellFeature
    {
        public void ConfigureServices(IServiceCollection services)
        {
            services.AddAuthentication();
            services.AddAuthorization();
        }
    }

    [ShellFeature(name: "WorkflowsPublishingApi")]
    public sealed class WorkflowsPublishingDependencyFeature : IShellFeature
    {
        public void ConfigureServices(IServiceCollection services)
        {
            services.AddScoped<IActivityStructureService, DefaultActivityStructureService>();
        }
    }

    private sealed class CustomManagementHost(WebApplication app, HttpClient client) : IAsyncDisposable
    {
        public HttpClient Client { get; } = client;
        public IServiceProvider Services => app.Services;
        public IReadOnlyList<EndpointDataSource> EndpointDataSources => app.Services.GetServices<EndpointDataSource>()
            .Select(source => new RepresentativeEndpointDataSource(source.Endpoints
                .Where(endpoint => endpoint is not RouteEndpoint route || route.RoutePattern.RawText != "_test_url_cache_")
                .Where(endpoint => endpoint.Metadata.GetMetadata<EndpointOwnershipMetadata>()?.OwnerId != "Elsa.Workflows.Design.Api" ||
                                   endpoint.Metadata.GetMetadata<IEndpointNameMetadata>()?.EndpointName == "ElsaWorkflowsDesignApiEndpointsDefinitionsList")
                .ToArray()))
            .ToArray();

        public static async Task<CustomManagementHost> StartAsync(bool includeExpressions, bool allowAnonymous = true)
        {
            var builder = WebApplication.CreateBuilder();
            builder.Services.AddElsaEndpoints();
            builder.WebHost.UseTestServer();
            builder.Logging.ClearProviders();

            new ApiCapabilitiesFeature().ConfigureServices(builder.Services);
            new ActivitiesDesignApiFeature().ConfigureServices(builder.Services);
            new WorkflowsDesignApiFeature().ConfigureServices(builder.Services);
            new WorkflowsPublishingApiFeature().ConfigureServices(builder.Services);
            var runtimeApi = new WorkflowsRuntimeKernelRetainedApiFeature();
            runtimeApi.ConfigureServices(builder.Services);
            builder.Services.AddSingleton(new KernelRuns(EmbeddedTenant.Bind("default"),
                _ => ValueTask.FromResult<IActorReads>(new EmptyActorReads())));
            runtimeApi.PostConfigureServices(builder.Services);
            new StructuredLogsFeature().ConfigureServices(builder.Services);
            new StudioPreferencesFeature().ConfigureServices(builder.Services);
            new StudioPreferencesApiFeature().ConfigureServices(builder.Services);
            builder.Services.AddFoundationIdentityAbstractions(options =>
                options.NormalizedAuthenticationTypes = new HashSet<string>(StringComparer.Ordinal)
                {
                    "DomainManagementTest"
                });
            builder.Services.AddAuthentication("DomainManagementTest")
                .AddScheme<AuthenticationSchemeOptions, DomainManagementAuthenticationHandler>("DomainManagementTest", _ => { });
            builder.Services.AddAuthorization();

            if (includeExpressions)
            {
                new ExpressionsFeature().ConfigureServices(builder.Services);
                new ExpressionsApiFeature().ConfigureServices(builder.Services);
            }

            builder.Services.AddSingleton<IRequestSender, JourneyRequestSender>();
            // The definitions list endpoint owns its handling and reads these stores directly,
            // so the representative journey needs empty stores rather than a sender fake.
            builder.Services.AddSingleton<Elsa.Workflows.Design.Persistence.Core.Stores.IWorkflowDefinitionStore, EmptyWorkflowDefinitionStore>();
            builder.Services.AddSingleton<Elsa.Workflows.Design.Persistence.Core.Stores.IWorkflowDefinitionListProjectionStore, EmptyWorkflowDefinitionListProjectionStore>();
            // The Runtime executables list endpoint dispatches to the owner's inspection seam
            // since its mediator wrappers retired, so the journey fakes that seam directly.
            builder.Services.AddSingleton<Elsa.Workflows.Runtime.Api.Services.IWorkflowExecutableInspector>(new EmptyRuntimeExecutableInspector());
            // The Activities Design catalog and diagnostics endpoints likewise read their stores
            // through the owner's operation services since the mediator wrappers retired.
            builder.Services.AddSingleton<Elsa.Activities.Design.Persistence.Core.Stores.IActivityDefinitionStore, EmptyActivityDefinitionStore>();
            builder.Services.AddSingleton<Elsa.Activities.Design.Persistence.Core.Stores.IActivityDefinitionVersionStore, EmptyActivityDefinitionVersionStore>();

            var app = builder.Build();
            // Every first-party management owner is now an explicit Minimal API mapper.
            ApiCapabilitiesApi.MapApiCapabilitiesApi(app);
            ActivitiesDesignApi.MapActivitiesDesignApi(app);
            WorkflowsDesignApi.MapWorkflowsDesignApi(app);
            WorkflowsPublishingApi.MapWorkflowsPublishingApi(app);
            runtimeApi.MapEndpoints(app, app.Environment);
            StructuredLogsApi.MapStructuredLogsApi(app);
            StudioPreferencesApi.MapStudioPreferencesApi(app);
            if (includeExpressions)
                new ExpressionsApiFeature().MapEndpoints(app, app.Environment);
            app.Use(async (context, next) =>
            {
                context.User = new ClaimsPrincipal(new ClaimsIdentity(
                    [
                        new Claim(IdentityClaimTypes.Permission, PermissionKey.Wildcard),
                        new Claim(IdentityClaimTypes.Normalized, "v1")
                    ],
                    "DomainManagementTest"));
                await next(context);
            });
            app.UseRouting();
            app.UseAuthentication();
            app.UseAuthorization();
            await app.StartAsync();
            return new CustomManagementHost(app, app.GetTestClient());
        }

        public async Task AssertJourneyAsync(HttpMethod method, string path, object? body = null)
        {
            using var request = new HttpRequestMessage(method, path);
            if (body is not null)
                request.Content = JsonContent.Create(body);
            using var response = await Client.SendAsync(request);

            Assert.True(
                response.IsSuccessStatusCode,
                $"Representative {method} {path} journey returned {(int)response.StatusCode} {response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        }

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await app.DisposeAsync();
        }
    }

    private sealed class RepresentativeEndpointDataSource(IReadOnlyList<Microsoft.AspNetCore.Http.Endpoint> endpoints) : EndpointDataSource
    {
        public override IReadOnlyList<Microsoft.AspNetCore.Http.Endpoint> Endpoints => endpoints;
        public override IChangeToken GetChangeToken() => new CancellationChangeToken(CancellationToken.None);
    }

    private sealed class DomainManagementAuthenticationHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync() =>
            Task.FromResult(AuthenticateResult.NoResult());
    }

    private sealed class JourneyRequestSender(IServiceProvider services) : IRequestSender
    {
        public async Task<T> Send<T>(IRequest<T> request, CancellationToken cancellationToken = default) where T : notnull
        {
            if (request.GetType().Assembly == typeof(ExpressionsApiFeature).Assembly)
                return await HandleWithRegisteredHandler(request, cancellationToken);
            if (request is GetActivityAuthoringCapabilities authoringCapabilities)
            {
                var handler = services.GetRequiredService<
                    IRequestHandler<GetActivityAuthoringCapabilities, ActivityAuthoringCapabilitiesView>>();
                return (T)(object)await handler.Handle(authoringCapabilities, cancellationToken);
            }

            object response = typeof(T) switch
            {
                var type when type == typeof(ActivityAuthoringCatalogView) => new ActivityAuthoringCatalogView([]),
                var type when type == typeof(ActivityAvailabilityDiagnostics) => new ActivityAvailabilityDiagnostics([], []),
                var type when type == typeof(PublishedWorkflowView) => new PublishedWorkflowView(
                    "publication-1", "definition-1", "version-1", "version-1", "artifact-1", "default",
                    PublicationStatusView.Active, "reference-1", DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch,
                    null, "1.0.0", "hash-1", "root-1", 1, true),
                _ => throw new InvalidOperationException($"Unexpected representative journey response type '{typeof(T)}'.")
            };

            return (T)response;
        }

        // The expressions request, its response and its handler are internal to their API, so the journey recognizes the
        // request by its assembly and forwards it to whichever handler the expressions feature registered for it.
        private async Task<T> HandleWithRegisteredHandler<T>(IRequest<T> request, CancellationToken cancellationToken) where T : notnull
        {
            var handlerType = typeof(IRequestHandler<,>).MakeGenericType(request.GetType(), typeof(T));
            var handler = services.GetRequiredService(handlerType);
            return await (Task<T>)handlerType.GetMethod("Handle")!.Invoke(handler, [request, cancellationToken])!;
        }
    }

    private sealed class EmptyActorReads : IActorReads
    {
        public ValueTask<ActorView?> GetAsync(BoundScope scope, ActorRef actor, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult<ActorView?>(null);

        public ValueTask<Page<ActorView>> ListAsync(BoundScope scope, ActorQuery query, PageToken? from = null, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(new Page<ActorView>([], null, 0));

        public ValueTask<Page<JournalEntry>> TailAsync(BoundScope scope, ActorRef actor, PageToken? from = null, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(new Page<JournalEntry>([], null, 0));

        public ValueTask<Page<DeliveryView>> InboxAsync(BoundScope scope, ActorRef actor, PageToken? from = null, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(new Page<DeliveryView>([], null, 0));
    }

    private sealed class EmptyRuntimeExecutableInspector : Elsa.Workflows.Runtime.Api.Services.IWorkflowExecutableInspector
    {
        public Task<Elsa.Workflows.Runtime.Api.Models.WorkflowExecutablesListView> ListAsync(
            Elsa.Workflows.Runtime.Api.Requests.ListWorkflowExecutables request,
            CancellationToken cancellationToken) =>
            Task.FromResult(new Elsa.Workflows.Runtime.Api.Models.WorkflowExecutablesListView([]));

        public Task<Elsa.Workflows.Runtime.Api.Models.WorkflowExecutableDetailsView> GetAsync(
            Elsa.Workflows.Runtime.Api.Requests.GetWorkflowExecutable request,
            CancellationToken cancellationToken) =>
            throw new NotSupportedException("The representative journey lists executables only.");

        public Task<Elsa.Workflows.Runtime.Api.Models.WorkflowExecutableInputSourcesView> GetInputSourcesAsync(
            Elsa.Workflows.Runtime.Api.Requests.GetWorkflowExecutableInputSources request,
            CancellationToken cancellationToken) =>
            throw new NotSupportedException("The representative journey lists executables only.");

        public Task<Elsa.Workflows.Runtime.Api.Models.ExecutableProvenanceView> GetProvenanceAsync(
            Elsa.Workflows.Runtime.Api.Requests.GetWorkflowExecutableProvenance request,
            CancellationToken cancellationToken) =>
            throw new NotSupportedException("The representative journey lists executables only.");
    }

    private sealed class EmptyActivityDefinitionStore : Elsa.Activities.Design.Persistence.Core.Stores.IActivityDefinitionStore
    {
        public Task<Elsa.Activities.Design.Persistence.Core.Entities.ActivityDefinition> GetAsync(string id, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("The representative journeys only list activity definitions.");

        public Task<Elsa.Activities.Design.Persistence.Core.Entities.ActivityDefinition?> FindAsync(Elsa.Activities.Design.Persistence.Core.Filters.ActivityDefinitionFilter filter, CancellationToken cancellationToken = default) =>
            Task.FromResult<Elsa.Activities.Design.Persistence.Core.Entities.ActivityDefinition?>(null);

        public Task<IReadOnlyList<Elsa.Activities.Design.Persistence.Core.Entities.ActivityDefinition>> ListAsync(Elsa.Activities.Design.Persistence.Core.Filters.ActivityDefinitionFilter filter, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<Elsa.Activities.Design.Persistence.Core.Entities.ActivityDefinition>>([]);

        public Task<Elsa.Activities.Design.Persistence.Core.Entities.ActivityDefinition?> FindByIdOrActivityTypeKeyAsync(string id, string activityTypeKey, CancellationToken cancellationToken = default) =>
            Task.FromResult<Elsa.Activities.Design.Persistence.Core.Entities.ActivityDefinition?>(null);

        public Task<bool> ExistsByActivityTypeKeyAsync(string activityTypeKey, CancellationToken cancellationToken = default) =>
            Task.FromResult(false);
    }

    private sealed class EmptyActivityDefinitionVersionStore : Elsa.Activities.Design.Persistence.Core.Stores.IActivityDefinitionVersionStore
    {
        public Task<Elsa.Activities.Design.Persistence.Core.Entities.ActivityDefinitionVersion> GetAsync(string versionId, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("The representative journeys only list activity versions.");

        public Task<Elsa.Activities.Design.Persistence.Core.Entities.ActivityDefinitionVersion> GetWithDefinitionAsync(string versionId, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("The representative journeys only list activity versions.");

        public Task<Elsa.Activities.Design.Persistence.Core.Entities.ActivityDefinitionVersion?> FindByDefinitionAndSortKeyAsync(string definitionId, string semVerSortKey, CancellationToken cancellationToken = default) =>
            Task.FromResult<Elsa.Activities.Design.Persistence.Core.Entities.ActivityDefinitionVersion?>(null);

        public Task<IReadOnlyList<Elsa.Activities.Design.Persistence.Core.Entities.ActivityDefinitionVersion>> ListByDefinitionAsync(string definitionId, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<Elsa.Activities.Design.Persistence.Core.Entities.ActivityDefinitionVersion>>([]);

        public Task<IReadOnlyList<Elsa.Activities.Design.Persistence.Core.Entities.ActivityDefinitionVersion>> ListByDefinitionIdsAsync(IEnumerable<string> definitionIds, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<Elsa.Activities.Design.Persistence.Core.Entities.ActivityDefinitionVersion>>([]);

        public Task<IReadOnlyList<Elsa.Activities.Design.Persistence.Core.Entities.ActivityDefinitionVersion>> ListAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<Elsa.Activities.Design.Persistence.Core.Entities.ActivityDefinitionVersion>>([]);
    }

    private sealed class EmptyWorkflowDefinitionStore : Elsa.Workflows.Design.Persistence.Core.Stores.IWorkflowDefinitionStore
    {
        public Task<Elsa.Workflows.Design.Persistence.Core.Entities.WorkflowDefinition> GetAsync(string id, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("The representative journey only lists definitions.");
        public Task<Elsa.Workflows.Design.Persistence.Core.Entities.WorkflowDefinition?> FindByIdAsync(string id, CancellationToken cancellationToken = default) =>
            Task.FromResult<Elsa.Workflows.Design.Persistence.Core.Entities.WorkflowDefinition?>(null);
        public Task<IReadOnlyList<Elsa.Workflows.Design.Persistence.Core.Entities.WorkflowDefinition>> ListAsync(
            Elsa.Workflows.Design.Persistence.Core.Filters.WorkflowDefinitionFilter filter, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<Elsa.Workflows.Design.Persistence.Core.Entities.WorkflowDefinition>>([]);
    }

    private sealed class EmptyWorkflowDefinitionListProjectionStore : Elsa.Workflows.Design.Persistence.Core.Stores.IWorkflowDefinitionListProjectionStore
    {
        public Task<IReadOnlyList<Elsa.Workflows.Design.Persistence.Core.Models.WorkflowDefinitionListProjection>> ListByDefinitionIdsAsync(
            IReadOnlyCollection<string> workflowDefinitionIds, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<Elsa.Workflows.Design.Persistence.Core.Models.WorkflowDefinitionListProjection>>([]);
    }
}
