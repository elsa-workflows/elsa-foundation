using Elsa.Activities.Design.Api.Contracts;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Security.Claims;
using System.Text.Json;
using Elsa.Activities.Design.Api;
using Elsa.Activities.Design.Api.Models;
using Elsa.Activities.Design.Api.Requests;
using Elsa.Activities.Design.Api.Services;
using Elsa.Activities.Design.Core.Contracts;
using Elsa.AI.Api;
using Elsa.AI.Core;
using Elsa.AI.Core.Context;
using Elsa.AI.Core.Policy;
using Elsa.AI.Core.Proposals;
using Elsa.AI.Core.Providers;
using Elsa.AI.Core.Sessions;
using Elsa.AI.Core.Tools;
using Elsa.AI.Core.Turns;
using Elsa.AI.Workflows;
using Elsa.Api.AspNetCore;
using Elsa.Events;
using Elsa.Foundation.Identity.Authorization;
using Elsa.Foundation.Identity.Core.Authorization;
using Elsa.Foundation.Identity.Extensions;
using Elsa.Primitives.Exceptions;
using Elsa.Testing;
using Elsa.Tasks.Core;
using Elsa.AI.Workflows.Drafts;
using Elsa.Workflows.Design.Api;
using Elsa.Workflows.Design.Api.Endpoints.Definitions;
using Elsa.Workflows.Design.Api.Models;
using Elsa.Workflows.Design.Core.Contracts;
using Elsa.Workflows.Design.Core.Exceptions;
using Elsa.Workflows.Design.Persistence.Core.Contracts;
using Elsa.Workflows.Design.Persistence.Core.Entities;
using Elsa.Workflows.Design.Persistence.Core.Filters;
using Elsa.Workflows.Design.Persistence.Core.Models;
using Elsa.Workflows.Design.Persistence.Core.Stores;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Elsa.AI.Tests;

/// <summary>In-process native endpoint/permission composition. No listener, database or live provider.</summary>
public sealed class WorkflowAssistantNativeAuthorityTests
{
    [Theory]
    [InlineData("definition")]
    [InlineData("folder")]
    public async Task Owning_GET_read_refusal_also_withholds_initial_workflow_context(string deniedResource)
    {
        using var fixture = await Fixture.CreateAsync();
        fixture.Policy.Deny = deniedResource;
        Assert.Equal(StatusCodes.Status403Forbidden, await fixture.OwningGetAsync());

        var collected = await fixture.CollectAsync();

        Assert.False(collected.Succeeded);
        Assert.DoesNotContain(collected.Value?.Attachments ?? [], item => item.ContentType == "workflow.definition");
        Assert.Equal(0, fixture.Provider.Calls);
    }

    [Theory]
    [InlineData("definition")]
    [InlineData("folder")]
    public async Task Owning_GET_refusal_after_message_acceptance_prevents_provider_entry(string deniedResource)
    {
        using var fixture = await Fixture.CreateAsync();
        await fixture.AcceptAsync();
        fixture.Policy.Deny = deniedResource;
        Assert.Equal(StatusCodes.Status403Forbidden, await fixture.OwningGetAsync());

        var events = await fixture.StreamAsync();

        Assert.Equal(0, fixture.Provider.Calls);
        Assert.Contains(events, item => item.Kind == AssistantStreamEventKind.Error);
        Assert.DoesNotContain(events, item => item.Kind == AssistantStreamEventKind.MessageDelta);
    }

    [Theory]
    [InlineData("definition")]
    [InlineData("folder")]
    public async Task Owning_GET_refusal_withholds_previously_authorized_resource_derived_history(string deniedResource)
    {
        using var fixture = await Fixture.CreateAsync();
        await fixture.AcceptAsync();
        var original = await fixture.StreamAsync();
        Assert.Contains(original, item => item.Kind == AssistantStreamEventKind.MessageDelta);
        Assert.Equal(1, fixture.Provider.Calls);
        await fixture.Sessions.AddMessageAsync(fixture.Session.Id, new(AssistantMessageRole.User, "Continue explaining the earlier graph.",
            AssistantMessageStatus.Pending, null, [], []));
        fixture.Policy.Deny = deniedResource;
        Assert.Equal(StatusCodes.Status403Forbidden, await fixture.OwningGetAsync());

        var events = await fixture.StreamAsync();

        Assert.Equal(1, fixture.Provider.Calls);
        Assert.Contains(events, item => item.Kind == AssistantStreamEventKind.Error);
        Assert.DoesNotContain(events, item => item.Kind == AssistantStreamEventKind.MessageDelta);
    }

    [Theory]
    [InlineData("definition", false, false)]
    [InlineData("folder", false, false)]
    [InlineData("definition", true, false)]
    [InlineData("folder", true, false)]
    [InlineData("definition", false, true)]
    [InlineData("folder", false, true)]
    public async Task Owning_GET_refusal_withholds_genuine_read_results_even_without_a_context_attachment(string deniedResource, bool historical, bool continuation)
    {
        using var fixture = await Fixture.CreateAsync();
        var context = await fixture.CollectAsync();
        Assert.True(context.Succeeded, context.Error?.Message);
        var invocation = new AssistantToolInvocation("native-read", WorkflowReadGraphTool.ToolName, fixture.Session.Id, "actor",
            new Dictionary<string, object?>(), context.Value!.Attachments) { TenantId = "tenant", TurnId = "read-turn" };
        var dispatch = await fixture.Services.GetRequiredService<IAssistantToolInvoker>().DispatchAsync(invocation, fixture.Session.Policy);
        Assert.Equal(AssistantToolDispatchOutcome.Executed, dispatch.Outcome);
        var result = Assert.IsType<AssistantToolResult>(dispatch.Result);
        var originalResult = JsonSerializer.Serialize(result);
        fixture.Policy.Deny = deniedResource;
        Assert.Equal(StatusCodes.Status403Forbidden, await fixture.OwningGetAsync());

        var admission = await fixture.Source.AdmitDisclosureAsync(new(fixture.Session.Id, [], [result], continuation) { IsHistorical = historical });

        Assert.Contains(admission.Diagnostics, item => item.Required);
        Assert.Empty(admission.Attachments);
        Assert.Equal(originalResult, JsonSerializer.Serialize(result));
        Assert.Equal(0, fixture.Provider.Calls);
    }

    [Theory]
    [InlineData("definition")]
    [InlineData("folder")]
    public async Task Owning_GET_refusal_after_approval_prevents_an_executable_local_working_state_request(string deniedResource)
    {
        using var fixture = await Fixture.CreateAsync();
        var proposal = await fixture.PrepareAndApproveAsync();
        fixture.Policy.Deny = deniedResource;
        Assert.Equal(StatusCodes.Status403Forbidden, await fixture.OwningGetAsync());

        var execution = await fixture.Proposals.ExecuteAsync(proposal.Id, "actor", proposal.BaseRevision);

        Assert.False(execution.Succeeded);
        Assert.Null(execution.Value?.ClientInvocation);
        Assert.False(execution.Value?.Executed ?? false);
        Assert.Equal(0, fixture.Definitions.Writes);
    }

    [Fact]
    public async Task Visible_definition_retains_dirty_snapshot_and_reaches_provider_and_reviewed_local_dispatch()
    {
        using var fixture = await Fixture.CreateAsync();
        Assert.Equal(StatusCodes.Status200OK, await fixture.OwningGetAsync());
        var context = await fixture.CollectAsync();
        Assert.True(context.Succeeded, context.Error?.Message);
        Assert.Equal("dirty-revision", Assert.Single(context.Value!.Attachments, item => item.ContentType == "workflow.definition").Target?.Revision);
        await fixture.AcceptAsync();
        Assert.Contains(await fixture.StreamAsync(), item => item.Kind == AssistantStreamEventKind.MessageDelta);
        Assert.Equal(1, fixture.Provider.Calls);
        var proposal = await fixture.PrepareAndApproveAsync();

        var execution = await fixture.Proposals.ExecuteAsync(proposal.Id, "actor", proposal.BaseRevision);

        Assert.True(execution.Succeeded, execution.Error?.Message);
        Assert.Equal("awaiting-client", execution.Value?.Status);
        Assert.NotNull(execution.Value?.ClientInvocation);
        Assert.Equal("dirty-revision", execution.Value?.ClientInvocation?.Target?.Revision);
        Assert.Equal(0, fixture.Definitions.Writes);
        Assert.True(fixture.Policy.TypedResourceChecks > 0);
    }

    [Fact]
    public async Task A_typed_management_refusal_is_rechecked_after_approval_even_when_native_read_stays_allowed()
    {
        using var fixture = await Fixture.CreateAsync();
        var proposal = await fixture.PrepareAndApproveAsync();
        fixture.Policy.Deny = "manage";
        Assert.Equal(StatusCodes.Status200OK, await fixture.OwningGetAsync());
        var native = await fixture.Services.GetRequiredService<IPermissionAuthorizationService>().AuthorizeAsync(new(
            fixture.Services.GetRequiredService<IHttpContextAccessor>().HttpContext!.User, "workflows/design:manage", "tenant", new WorkflowLibraryResource(DefinitionId: "wf-1")));
        Assert.False(native.Succeeded);

        var execution = await fixture.Proposals.ExecuteAsync(proposal.Id, "actor", proposal.BaseRevision);

        Assert.False(execution.Succeeded);
        Assert.Null(execution.Value?.ClientInvocation);
        Assert.Equal(0, fixture.Definitions.Writes);
    }

    [Fact]
    public async Task Absent_owner_authority_fails_closed_for_native_details_context_and_tool_dispatch()
    {
        using var fixture = await Fixture.CreateAsync(services => services.RemoveAll<IWorkflowDefinitionAuthorizer>());

        Assert.Equal(StatusCodes.Status403Forbidden, await fixture.OwningGetAsync());
        Assert.False((await fixture.CollectAsync()).Succeeded);
        var read = Assert.Single(await fixture.Services.GetRequiredService<IAssistantToolRegistry>().ListAsync(),
            item => item.Descriptor.Name == WorkflowReadGraphTool.ToolName);
        Assert.False((await Assert.IsAssignableFrom<IAssistantToolAuthorization>(read).AuthorizeAsync("actor", "tenant",
            new(WorkflowAssistantSnapshot.ModuleId, "workflow-definition", "wf-1", "dirty-revision"))).Allowed);
    }

    [Fact]
    public async Task Duplicate_owner_authority_fails_startup_and_cannot_choose_an_allowing_implementation()
    {
        using var fixture = await Fixture.CreateAsync(services => services.AddSingleton<IWorkflowDefinitionAuthorizer>(new AllowOwner()));
        var registrations = fixture.Services.GetRequiredService<IServiceCollection>();
        var registration = Assert.Single(registrations, item => item.ServiceType == typeof(IStartupTask)
            && (item.ImplementationInstance?.GetType().Name == "WorkflowDefinitionAuthorizationStartupTask"
                || item.ImplementationType?.Name == "WorkflowDefinitionAuthorizationStartupTask"));
        var startup = registration.ImplementationInstance is IStartupTask instance ? instance
            : Assert.IsAssignableFrom<IStartupTask>(ActivatorUtilities.CreateInstance(fixture.Services, registration.ImplementationType!));

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => startup.ExecuteAsync(CancellationToken.None));

        Assert.Contains(nameof(IWorkflowDefinitionAuthorizer), error.Message);
        Assert.Contains("multiple registrations", error.Message);
        Assert.Equal(StatusCodes.Status403Forbidden, await fixture.OwningGetAsync());
        Assert.False((await fixture.CollectAsync()).Succeeded);
    }

    [Fact]
    public async Task A_missing_native_definition_keeps_GET_404_and_cannot_authorize_a_browser_supplied_graph()
    {
        using var fixture = await Fixture.CreateAsync();
        fixture.Definitions.Exists = false;
        Assert.Equal(StatusCodes.Status404NotFound, await fixture.OwningGetAsync());
        var nativeReads = fixture.Definitions.GetReads;

        var context = await fixture.CollectAsync();

        Assert.False(context.Succeeded);
        Assert.Equal(nativeReads, fixture.Definitions.GetReads);
        Assert.True(fixture.Definitions.Finds > 0);
        Assert.Equal(0, fixture.Provider.Calls);
    }

    [Fact]
    public async Task Metadata_from_another_tenant_cannot_authorize_the_browser_supplied_working_state()
    {
        using var fixture = await Fixture.CreateAsync();
        fixture.Definitions.Tenant = "another-tenant";

        Assert.Equal(StatusCodes.Status403Forbidden, await fixture.OwningGetAsync());
        Assert.False((await fixture.CollectAsync()).Succeeded);
        Assert.Equal(0, fixture.Provider.Calls);
    }

    [Fact]
    public async Task Installed_guidance_cannot_supply_concrete_resource_authority_to_workflow_tools()
    {
        using var fixture = await Fixture.CreateAsync();
        var read = Assert.Single(await fixture.Services.GetRequiredService<IAssistantToolRegistry>().ListAsync(),
            item => item.Descriptor.Name == WorkflowReadGraphTool.ToolName);

        var decision = await Assert.IsAssignableFrom<IAssistantToolAuthorization>(read).AuthorizeAsync("actor", "tenant", null);

        Assert.False(decision.Allowed);
    }

    [Fact]
    public async Task Unexpected_owner_reader_failures_are_not_downgraded_to_an_allowing_resource_decision()
    {
        using var fixture = await Fixture.CreateAsync(services => services.Replace(
            ServiceDescriptor.Scoped<IWorkflowDefinitionDetailsReader>(_ => new FailingReader())));

        var error = await Assert.ThrowsAsync<WorkflowDefinitionAuthorizationException>(() => fixture.Services
            .GetRequiredService<IWorkflowDefinitionAuthorizer>().CanReadAsync("wf-1").AsTask());

        Assert.Equal("Owned reader is unavailable.", Assert.IsType<InvalidOperationException>(error.InnerException).Message);
        Assert.Equal("wf-1", error.DefinitionId);
        Assert.Equal("read", error.Operation);
        Assert.DoesNotContain("Owned reader is unavailable.", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Null_tenant_metadata_does_not_become_visible_to_a_tenant_reader_through_source_ownership(bool sourceOwned)
    {
        using var fixture = await Fixture.CreateAsync();
        fixture.Definitions.Tenant = null;
        fixture.Definitions.SourceOwned = sourceOwned;

        Assert.Equal(StatusCodes.Status403Forbidden, await fixture.OwningGetAsync());
        Assert.False((await fixture.CollectAsync()).Succeeded);
        Assert.Equal(0, fixture.Provider.Calls);
    }

    [Fact]
    public async Task Source_owned_metadata_in_the_current_tenant_retains_its_native_read_authority()
    {
        using var fixture = await Fixture.CreateAsync();
        fixture.Definitions.SourceOwned = true;
        Assert.Equal(StatusCodes.Status200OK, await fixture.OwningGetAsync());

        var context = await fixture.CollectAsync();

        Assert.True(context.Succeeded, context.Error?.Message);
        Assert.Equal("dirty-revision", Assert.Single(context.Value!.Attachments, item => item.ContentType == "workflow.definition").Target?.Revision);
    }

    private static readonly string[] LegacyPlaceholders =
    [
        "IWorkflowAgentContextProvider", "IWorkflowActivityCatalogProvider", "DefaultWorkflowActivityCatalogProvider",
        "IWorkflowRevisionProvider", "DefaultWorkflowRevisionProvider", "IWorkflowChangePermissionEvaluator",
        "DenyAllWorkflowChangePermissionEvaluator", "IWorkflowChangeProposalService", "DefaultWorkflowChangeProposalService",
        "IWorkflowGraphOperationBatchRiskClassifier", "DefaultWorkflowGraphOperationBatchRiskClassifier",
        "IWorkflowAuthoringAuditService", "DefaultWorkflowAuthoringAuditService", "WorkflowAgentContext", "WorkflowAgentPermissionSummary"
    ];

    [Fact]
    public async Task Composed_host_has_no_placeholder_and_reads_catalog_and_permissions_from_the_owning_services()
    {
        using var fixture = await Fixture.CreateAsync();
        var registrations = fixture.Services.GetRequiredService<IServiceCollection>();

        // SC-003: no supported path can fall back to a placeholder, because none is shipped or composed.
        Assert.DoesNotContain(typeof(AssistantWorkflowsFeature).Assembly.GetTypes(), type => LegacyPlaceholders.Contains(type.Name));
        Assert.DoesNotContain(registrations, item => LegacyPlaceholders.Contains(item.ServiceType.Name)
            || LegacyPlaceholders.Contains(item.ImplementationType?.Name) || LegacyPlaceholders.Contains(item.ImplementationInstance?.GetType().Name));
        Assert.Equal("HttpActivityAuthoringCatalog", Assert.Single(registrations, item => item.ServiceType == typeof(IActivityAuthoringCatalog)).ImplementationType?.Name);
        Assert.Equal("HttpWorkflowDefinitionAuthorizer", Assert.Single(registrations, item => item.ServiceType == typeof(IWorkflowDefinitionAuthorizer)).ImplementationType?.Name);

        var context = await fixture.CollectAsync();

        Assert.True(context.Succeeded, context.Error?.Message);
        // The designer's own answer for the same actor: the catalog route's wire projection, not the contract the assistant reads.
        var (status, designer) = await fixture.DesignerCatalogAsync();
        Assert.Equal(StatusCodes.Status200OK, status);
        var catalog = Assert.IsType<JsonElement>(Assert.Single(context.Value!.Attachments, item => item.ContentType == "workflow.catalog").Content);
        static object Inputs(JsonElement entry) => string.Join("|", entry.GetProperty("inputs").EnumerateArray().Select(input =>
            $"{input.GetProperty("referenceKey").GetString()}:{input.GetProperty("name").GetString()}:{input.GetProperty("type").GetString()}:" +
            $"{input.GetProperty("isRequired").GetBoolean()}:{input.GetProperty("isSensitive").GetBoolean()}:{input.GetProperty("isCredential").GetBoolean()}"));
        static (string, bool, string, string?, object) Row(JsonElement entry) => (entry.GetProperty("activityVersionId").GetString()!,
            entry.GetProperty("available").GetBoolean(), entry.GetProperty("version").GetString()!,
            entry.GetProperty("availabilityReason").ValueKind == JsonValueKind.Null ? null : entry.GetProperty("availabilityReason").GetString(), Inputs(entry));
        Assert.Equal(designer.GetProperty("activities").EnumerateArray().Select(Row), catalog.GetProperty("entries").EnumerateArray().Select(Row));
        Assert.Contains(catalog.GetProperty("entries").EnumerateArray(), entry => Inputs(entry).ToString()!.Contains(":True:True"));
        var authorizer = fixture.Services.GetRequiredService<IWorkflowDefinitionAuthorizer>();
        Assert.True(await authorizer.CanManageAsync("wf-1"));
        var permissions = Assert.IsType<JsonElement>(Assert.Single(context.Value.Attachments, item => item.ContentType == "workflow.permissions").Content);
        Assert.Equal("allowed", permissions.GetProperty("manage").GetString());
        Assert.Equal(0, fixture.Provider.Calls);
    }

    [Fact]
    public async Task A_read_only_actor_gets_explanation_without_a_change_tool_as_the_native_owner_decides()
    {
        using var fixture = await Fixture.CreateAsync();
        fixture.Policy.Deny = "manage";
        var authorizer = fixture.Services.GetRequiredService<IWorkflowDefinitionAuthorizer>();
        Assert.True(await authorizer.CanReadAsync("wf-1"));
        Assert.False(await authorizer.CanManageAsync("wf-1"));

        var context = await fixture.CollectAsync();

        Assert.True(context.Succeeded, context.Error?.Message);
        Assert.Contains(context.Value!.Attachments, item => item.ContentType == "workflow.definition");
        var permissions = Assert.IsType<JsonElement>(Assert.Single(context.Value.Attachments, item => item.ContentType == "workflow.permissions").Content);
        Assert.Equal("allowed", permissions.GetProperty("read").GetString());
        Assert.Equal("denied", permissions.GetProperty("manage").GetString());
        Assert.Equal([WorkflowReadGraphTool.ToolName], permissions.GetProperty("tools").EnumerateArray().Select(item => item.GetString()));
    }

    [Fact]
    public async Task An_actor_without_activity_design_read_gets_no_catalog_entries()
    {
        using var fixture = await Fixture.CreateAsync(permissions: ["workflows/design:manage"]);

        var context = await fixture.CollectAsync();

        Assert.True(context.Succeeded, context.Error?.Message);
        var catalog = Assert.IsType<JsonElement>(Assert.Single(context.Value!.Attachments, item => item.ContentType == "workflow.catalog").Content);
        Assert.Equal("denied", catalog.GetProperty("status").GetString());
        Assert.Equal(0, catalog.GetProperty("entries").GetArrayLength());
        Assert.Equal(0, fixture.Catalog.Reads);
    }

    private sealed class Fixture : IDisposable
    {
        private readonly ServiceProvider root;
        private readonly IServiceScope scope;
        internal IServiceProvider Services
        {
            get
            {
                var provider = scope.ServiceProvider;
                var accessor = provider.GetRequiredService<IHttpContextAccessor>();
                // Each direct in-process operation supplies its own request boundary. AsyncLocal
                // assignment in a completed async GET helper must not stand in for its caller's request.
                if (accessor.HttpContext is null)
                    accessor.HttpContext = new DefaultHttpContext { RequestServices = provider, User = principal };
                return provider;
            }
        }
        internal TypedPolicy Policy { get; } = new();
        internal DefinitionStore Definitions { get; } = new();
        internal ObservationProvider Provider { get; } = new();
        internal AssistantSession Session { get; private set; } = null!;
        internal IAssistantSessionService Sessions => Services.GetRequiredService<IAssistantSessionService>();
        internal IAssistantProposalService Proposals => Services.GetRequiredService<IAssistantProposalService>();
        internal DefaultWorkflowAssistantContextProvider Source => Services.GetServices<IAssistantContextProvider>().OfType<DefaultWorkflowAssistantContextProvider>().Single();
        internal CatalogReader Catalog { get; } = new();
        private readonly ClaimsPrincipal principal;

        private Fixture(Action<IServiceCollection>? configure, string[] permissions)
        {
            principal = new(new ClaimsIdentity([
                new Claim(ClaimTypes.NameIdentifier, "actor"), new Claim(IdentityClaimTypes.Normalized, "v1"),
                new Claim(IdentityClaimTypes.TenantId, "tenant"),
                ..permissions.Select(permission => new Claim(IdentityClaimTypes.Permission, permission))], "WorkflowNativeAuthority"));
            var services = new ServiceCollection();
            services.AddLogging();
            services.AddRouting().AddElsaEndpoints();
            new EventsFeature().ConfigureServices(services);
            services.AddAssistant();
            services.AddFoundationIdentityAbstractions(options => options.NormalizedAuthenticationTypes = new HashSet<string>(["WorkflowNativeAuthority"], StringComparer.Ordinal));
            new WorkflowsDesignApiFeature().ConfigureServices(services);
            // The real actor-gated catalog contract over the designer's catalog read; only the stores behind the read are a fixture.
            services.AddScoped<IActivityAuthoringCatalogReader>(_ => Catalog);
            new ActivitiesDesignApiFeature().ConfigureServices(services);
            services.AddAssistantApi();
            new AssistantWorkflowsFeature().ConfigureServices(services);
            services.AddSingleton<IPermissionResourceHandler>(Policy);
            services.AddSingleton<IWorkflowLibraryVisibilityPolicy>(new Visibility());
            services.AddSingleton<IWorkflowDefinitionStore>(Definitions);
            services.AddSingleton<IWorkflowDefinitionVersionStore>(EmptyStore<IWorkflowDefinitionVersionStore>.Create());
            services.AddSingleton<IWorkflowDefinitionDraftStore>(EmptyStore<IWorkflowDefinitionDraftStore>.Create());
            services.AddSingleton<IWorkflowLibraryStore>(EmptyStore<IWorkflowLibraryStore>.Create());
            services.AddSingleton<IAssistantProvider>(Provider);
            configure?.Invoke(services);
            // Only the selected endpoint is activated. Other API routes retain their ordinary
            // registrations without requiring unrelated authoring/runtime fixtures here.
            root = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
            scope = root.CreateScope();
            SetContext(new DefaultHttpContext());
            Assert.IsType<PermissionAuthorizationService>(Services.GetRequiredService<IPermissionAuthorizationService>());
        }

        internal static async Task<Fixture> CreateAsync(Action<IServiceCollection>? configure = null, string[]? permissions = null)
        {
            var fixture = new Fixture(configure, permissions ?? ["workflows/design:manage", "activities/design:read"]);
            fixture.Session = await fixture.Sessions.CreateAsync(new("tenant", "actor", "conversation", fixture.Provider.ProviderId,
                "build", null, AssistantPolicy.Default, new Dictionary<string, string>()));
            return fixture;
        }

        private void SetContext(HttpContext context)
        {
            context.RequestServices = scope.ServiceProvider;
            context.User = principal;
            scope.ServiceProvider.GetRequiredService<IHttpContextAccessor>().HttpContext = context;
        }

        internal async Task<int> OwningGetAsync()
        {
            var routes = new TestEndpointRouteBuilder(Services);
            WorkflowsDesignApi.MapWorkflowsDesignApi(routes);
            var endpoint = routes.DataSources.SelectMany(source => source.Endpoints).OfType<RouteEndpoint>().Single(item =>
                item.RoutePattern.RawText?.EndsWith("/definitions/{definitionId}", StringComparison.Ordinal) == true
                && item.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods.Contains("GET") == true);
            var context = new DefaultHttpContext();
            SetContext(context);
            context.SetEndpoint(endpoint);
            context.Request.Method = "GET";
            context.Request.Path = "/design/workflows/definitions/wf-1";
            context.Request.RouteValues["definitionId"] = "wf-1";
            context.Response.Body = new MemoryStream();
            await endpoint.RequestDelegate!(context);
            return context.Response.StatusCode;
        }

        internal async Task<(int Status, JsonElement Body)> DesignerCatalogAsync()
        {
            var routes = new TestEndpointRouteBuilder(Services);
            new ActivitiesDesignApiFeature().MapEndpoints(routes, null);
            var endpoint = routes.DataSources.SelectMany(source => source.Endpoints).OfType<RouteEndpoint>().Single(item =>
                item.RoutePattern.RawText?.TrimStart('/').Equals("design/activities/catalog", StringComparison.Ordinal) == true
                && item.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods.Contains("GET") == true);
            var context = new DefaultHttpContext();
            SetContext(context);
            context.SetEndpoint(endpoint);
            context.Request.Method = "GET";
            context.Request.Path = "/design/activities/catalog";
            context.Request.QueryString = new QueryString("?availability=all");
            context.Response.Body = new MemoryStream();
            await endpoint.RequestDelegate!(context);
            context.Response.Body.Position = 0;
            using var document = await JsonDocument.ParseAsync(context.Response.Body);
            return (context.Response.StatusCode, document.RootElement.Clone());
        }

        internal Task<AssistantResult<AssistantContextContribution>> CollectAsync() => Services.GetRequiredService<IAssistantContextCollector>()
            .CollectAsync(Session.Policy, WorkflowAssistantTests.Request(Snapshot()) with { SessionId = Session.Id });

        private static AssistantContextAttachment Snapshot() => WorkflowAssistantTests.Snapshot() with
        {
            Target = new(WorkflowAssistantSnapshot.ModuleId, "workflow-definition", "wf-1", "dirty-revision"),
            Content = JsonSerializer.SerializeToElement(new
            {
                workflowDefinitionId = "wf-1", draftId = "draft-1", revision = "dirty-revision", selectedNodeId = "node-1",
                activities = new[] { new { id = "node-1", type = "Elsa.WriteLine", displayName = "Unsaved private graph" } },
                connections = Array.Empty<object>(), positions = new[] { new { nodeId = "node-1", x = 10, y = 20 } }
            })
        };

        internal async Task AcceptAsync()
        {
            var context = await CollectAsync();
            Assert.True(context.Succeeded, context.Error?.Message);
            await Sessions.AddMessageAsync(Session.Id, new(AssistantMessageRole.User, "Explain the unsaved graph.", AssistantMessageStatus.Pending,
                null, context.Value!.Attachments.Select(item => item.Id).ToArray(), context.Value.Attachments));
        }

        internal async Task<List<AssistantStreamEvent>> StreamAsync()
        {
            var events = new List<AssistantStreamEvent>();
            using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await foreach (var item in Services.GetRequiredService<IAssistantStreamingService>().StreamAsync(Session.Id, cancellation.Token)) events.Add(item);
            return events;
        }

        internal async Task<AssistantActionProposal> PrepareAndApproveAsync()
        {
            var context = await CollectAsync();
            Assert.True(context.Succeeded, context.Error?.Message);
            var dispatch = await Services.GetRequiredService<IAssistantToolInvoker>().DispatchAsync(new("native-write", "workflow_set_designer_position",
                Session.Id, "actor", new Dictionary<string, object?> { ["activityId"] = "node-1", ["x"] = 50, ["y"] = 60 }, context.Value!.Attachments)
            { TenantId = "tenant", TurnId = "write-turn", Client = Snapshot().Client }, Session.Policy);
            Assert.Equal(AssistantToolDispatchOutcome.ProposalCreated, dispatch.Outcome);
            var proposal = Assert.IsType<AssistantActionProposal>(dispatch.Proposal);
            var approved = await Proposals.ApproveAsync(proposal.Id, "actor", proposal.BaseRevision);
            Assert.True(approved.Succeeded, approved.Error?.Message);
            return Assert.IsType<AssistantActionProposal>(approved.Value);
        }

        public void Dispose() { scope.ServiceProvider.GetRequiredService<IHttpContextAccessor>().HttpContext = null; scope.Dispose(); root.Dispose(); }
    }

    /// <summary>The designer's catalog read over fixture rows; the gate and Core mapping in front of it are the real ones.</summary>
    private sealed class CatalogReader : IActivityAuthoringCatalogReader
    {
        internal int Reads;
        public Task<ActivityAuthoringCatalogView> ListAsync(ListActivityAuthoringCatalog request, CancellationToken cancellationToken)
        {
            Reads++;
            Assert.Equal(ActivityCatalogAvailability.All, request.Availability);
            return Task.FromResult(new ActivityAuthoringCatalogView([Entry("write-line-v1", true, [Input("Text", false), Input("ApiKey", true)]),
                Entry("restricted-v2", false, [])]));
        }

        private static ActivityInputDescriptorView Input(string name, bool credential) => new(name, name, "String",
            Elsa.Primitives.Models.CollectionKind.Single, name, null, 0, null, true, credential, true, null, null, null, null,
            IsSensitive: credential, IsCredential: credential);

        private static ActivityAuthoringDescriptorView Entry(string versionId, bool available, IReadOnlyCollection<ActivityInputDescriptorView> inputs) => new(versionId, "Acme." + versionId, "1.0.0",
            versionId, "Acme", null, "Activity", available, available ? null : "Excluded by the effective activity availability policy.", inputs, [], [], null,
            new("activity", versionId, new Dictionary<string, Elsa.Activities.Design.Core.Models.ActivityArgumentValue>(),
                new Dictionary<string, Elsa.Activities.Design.Core.Models.ActivityArgumentValue>(), null));
    }

    private sealed class TypedPolicy : IPermissionResourceHandler
    {
        internal string? Deny;
        internal int TypedResourceChecks;
        public ValueTask<PermissionEvaluationResult?> EvaluateAsync(PermissionEvaluationContext context, CancellationToken cancellationToken = default)
        {
            if (context.Resource is not WorkflowLibraryResource resource) return ValueTask.FromResult<PermissionEvaluationResult?>(null);
            TypedResourceChecks++;
            return ValueTask.FromResult<PermissionEvaluationResult?>(Deny == "definition" && resource.DefinitionId == "wf-1"
                || Deny == "folder" && resource.FolderId == "finance"
                || Deny == "manage" && resource.DefinitionId == "wf-1" && context.Permission == "workflows/design:manage" ? PermissionEvaluationResult.Denied() : null);
        }
    }

    private sealed class Visibility : IWorkflowLibraryVisibilityPolicy
    {
        public ValueTask<WorkflowLibraryReadScope> GetScopeAsync(ClaimsPrincipal principal, CancellationToken cancellationToken = default)
            => ValueTask.FromResult(new WorkflowLibraryReadScope("native-policy-v1", DeniedDefinitionIds: ["hidden"]));
    }

    private sealed class DefinitionStore : IWorkflowDefinitionStore
    {
        internal bool Exists = true;
        internal string? Tenant = "tenant";
        internal bool SourceOwned;
        internal int GetReads, Finds;
        internal int Writes => 0; // This port has no writes; client dispatch does not persist a workflow.
        public Task<WorkflowDefinition> GetAsync(string id, CancellationToken cancellationToken = default)
        {
            GetReads++;
            return Task.FromResult(Exists ? Metadata(id) : throw new EntityNotFoundException("The workflow definition was not found."));
        }
        public Task<WorkflowDefinition?> FindByIdAsync(string id, CancellationToken cancellationToken = default)
        {
            Finds++;
            return Task.FromResult<WorkflowDefinition?>(Exists && id == "wf-1" ? Metadata(id) : null);
        }
        private WorkflowDefinition Metadata(string id) => new() { Id = id, Name = "Persisted workflow metadata", TenantId = Tenant, IsSourceOwned = SourceOwned };
        public Task<IReadOnlyList<WorkflowDefinition>> ListAsync(WorkflowDefinitionFilter filter, CancellationToken cancellationToken = default)
            => throw new NotSupportedException("No workflow inventory is needed for one-resource authority.");
    }

    private sealed class AllowOwner : IWorkflowDefinitionAuthorizer
    {
        public ValueTask<bool> CanReadAsync(string definitionId, CancellationToken cancellationToken = default) => ValueTask.FromResult(true);
        public ValueTask<bool> CanManageAsync(string definitionId, CancellationToken cancellationToken = default) => ValueTask.FromResult(true);
    }

    private sealed class FailingReader : IWorkflowDefinitionDetailsReader
    {
        public Task AuthorizeReadAsync(string definitionId, CancellationToken cancellationToken)
            => throw new InvalidOperationException("Owned reader is unavailable.");
        public Task<WorkflowDefinitionDetailsView> ReadAsync(string definitionId, CancellationToken cancellationToken)
            => throw new InvalidOperationException("Owned reader is unavailable.");
    }

    /// <summary>Read-only owner-store data, never an authorization substitute.</summary>
    public class EmptyStore<T> : DispatchProxy where T : class
    {
        internal static T Create() => DispatchProxy.Create<T, EmptyStore<T>>();
        protected override object? Invoke(MethodInfo? method, object?[]? arguments) => method?.Name switch
        {
            nameof(IWorkflowLibraryStore.GetOrganizationAsync) => Task.FromResult<WorkflowOrganization?>(new("wf-1", "invoices",
                [new("finance", null, "Finance", "finance", DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch, "folder-1")], [], "organization-1")),
            nameof(IWorkflowDefinitionVersionStore.ListByDefinitionAsync) => Task.FromResult<IReadOnlyList<WorkflowDefinitionVersion>>([]),
            nameof(IWorkflowDefinitionDraftStore.FindByWorkflowDefinitionIdAsync) => Task.FromResult<WorkflowDefinitionDraft?>(null),
            _ => throw new NotSupportedException("The authority check must not read authored content or inventory: " + method?.Name)
        };
    }

    private sealed class ObservationProvider : IAssistantProvider
    {
        private readonly DeterministicAssistantProvider inner = new();
        internal int Calls;
        public string ProviderId => inner.ProviderId;
        public Task<AssistantProviderSession> CreateSessionAsync(AssistantSession session, CancellationToken cancellationToken = default) => inner.CreateSessionAsync(session, cancellationToken);
        public Task<AssistantToolApprovalResult> ApproveToolAsync(AssistantProviderToolApprovalRequest request, CancellationToken cancellationToken = default) => inner.ApproveToolAsync(request, cancellationToken);
        public Task<AssistantProviderDiagnostics> GetDiagnosticsAsync(CancellationToken cancellationToken = default) => inner.GetDiagnosticsAsync(cancellationToken);
        public async IAsyncEnumerable<AssistantStreamEvent> ContinueTurnAsync(AssistantTurnContext context, [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await Task.CompletedTask;
            Calls++;
            yield return new(Guid.NewGuid().ToString("N"), AssistantStreamEventKind.MessageDelta, "Resource-derived graph explanation.", null, null, DateTimeOffset.UtcNow);
            yield return new(Guid.NewGuid().ToString("N"), AssistantStreamEventKind.Completed, null, null, null, DateTimeOffset.UtcNow);
        }
    }
}
