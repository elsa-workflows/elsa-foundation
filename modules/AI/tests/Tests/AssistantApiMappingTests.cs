using Elsa.AI.Api;
using Elsa.AI.Api.Authorization;
using Elsa.AI.Core.Audit;
using Elsa.AI.Core.Context;
using Elsa.AI.Core.Policy;
using Elsa.AI.Core.Sessions;
using Elsa.AI.Workflows;
using Elsa.Api.AspNetCore;
using Elsa.Foundation.Identity.Authorization;
using Elsa.Foundation.Identity.Core.Authorization;
using Elsa.Testing;
using Elsa.AI.Workflows.Drafts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using System.Security.Claims;
using System.Text.Json;

namespace Elsa.AI.Tests;

public sealed class AssistantApiMappingTests
{
    [Fact]
    public async Task Posting_a_stored_context_identity_selects_only_its_exact_case()
    {
        using var root = AssistantTestServices.Create(services =>
        {
            services.AddRouting().AddAssistantEndpoints();
            new AssistantWorkflowsFeature().ConfigureServices(services);
        });
        using var scope = root.CreateScope();
        var sessions = scope.ServiceProvider.GetRequiredService<IAssistantSessionService>();
        var session = await sessions.CreateAsync(new("tenant-1", "actor-1", "conversation-1", "test", "explain", null, AssistantPolicy.Default, new Dictionary<string, string>()));
        AssistantContextAttachment Attachment(string id, string intent) => new(id, "workflow.request", "wf-1", "Request", "workflow.request",
            AssistantContextSensitivity.Internal, "request", "Request metadata", JsonSerializer.SerializeToElement(new { requestKind = "workflow-definition", referenceId = "wf-1", intent }), new Dictionary<string, string>())
        { ModuleId = WorkflowAssistantSnapshot.ModuleId, SchemaVersion = "1" };
        await sessions.AddContextAsync(session.Id, [Attachment("ContextA", "selected"), Attachment("Contexta", "unselected")]);
        Assert.Equal(2, (await sessions.ListContextAsync(session.Id)).Count);
        var app = new TestEndpointRouteBuilder(scope.ServiceProvider);
        AssistantApi.MapAssistantApi(app);
        var endpoint = Assert.Single(app.DataSources.SelectMany(source => source.Endpoints), endpoint => endpoint.Metadata.GetMetadata<EndpointNameMetadata>()?.EndpointName == "ElsaAIApiEndpointsPostMessage");
        var body = JsonSerializer.SerializeToUtf8Bytes(new { content = "Explain selected request", contextAttachmentIds = new[] { "ContextA" }, requestId = "exact-context-selection" });
        var context = new DefaultHttpContext { RequestServices = scope.ServiceProvider, User = new ClaimsPrincipal(new ClaimsIdentity([
            new Claim(ClaimTypes.NameIdentifier, "actor-1"), new Claim("elsa.identity.tenant_id", "tenant-1")], "test")) };
        context.Request.RouteValues["sessionId"] = session.Id;
        context.Request.ContentType = "application/json";
        context.Request.Body = new MemoryStream(body);
        context.Request.ContentLength = body.Length;
        context.Response.Body = new MemoryStream();

        await endpoint.RequestDelegate!(context);

        Assert.Equal(StatusCodes.Status200OK, context.Response.StatusCode);
        var message = Assert.Single(await sessions.ListMessagesAsync(session.Id));
        var selected = Assert.Single(message.Context, attachment => attachment.ContentType == "workflow.request");
        Assert.Equal("selected", Assert.IsType<JsonElement>(selected.Content).GetProperty("intent").GetString());
    }

    [Theory]
    [InlineData("MISSING-CONTEXT-SECRET-9137")]
    [InlineData("contexta")]
    public async Task Missing_requested_stored_context_refuses_the_whole_prompt_before_collection(string missingId)
    {
        using var root = AssistantTestServices.Create(services =>
        {
            services.AddRouting().AddAssistantEndpoints();
            new AssistantWorkflowsFeature().ConfigureServices(services);
        });
        using var scope = root.CreateScope();
        var sessions = scope.ServiceProvider.GetRequiredService<IAssistantSessionService>();
        var session = await sessions.CreateAsync(new("tenant-1", "actor-1", "conversation-1", "test", "explain", null, AssistantPolicy.Default, new Dictionary<string, string>()));
        await sessions.AddContextAsync(session.Id, [new("ContextA", "workflow.request", "wf-1", "Request", "workflow.request",
            AssistantContextSensitivity.Internal, "request", "Request metadata", JsonSerializer.SerializeToElement(new { requestKind = "workflow-definition", referenceId = "wf-1", intent = "selected" }), new Dictionary<string, string>())
        { ModuleId = WorkflowAssistantSnapshot.ModuleId, SchemaVersion = "1" }]);
        var app = new TestEndpointRouteBuilder(scope.ServiceProvider);
        AssistantApi.MapAssistantApi(app);
        var endpoint = Assert.Single(app.DataSources.SelectMany(source => source.Endpoints), endpoint => endpoint.Metadata.GetMetadata<EndpointNameMetadata>()?.EndpointName == "ElsaAIApiEndpointsPostMessage");
        var body = JsonSerializer.SerializeToUtf8Bytes(new { content = "Explain selected request", contextAttachmentIds = new[] { "ContextA", missingId }, requestId = "missing-context-selection" });
        var context = new DefaultHttpContext { RequestServices = scope.ServiceProvider, User = new ClaimsPrincipal(new ClaimsIdentity([
            new Claim(ClaimTypes.NameIdentifier, "actor-1"), new Claim("elsa.identity.tenant_id", "tenant-1")], "test")) };
        context.Request.RouteValues["sessionId"] = session.Id;
        context.Request.ContentType = "application/json";
        context.Request.Body = new MemoryStream(body);
        context.Request.ContentLength = body.Length;
        context.Response.Body = new MemoryStream();

        await endpoint.RequestDelegate!(context);

        Assert.Equal(StatusCodes.Status409Conflict, context.Response.StatusCode);
        context.Response.Body.Position = 0;
        using var response = await JsonDocument.ParseAsync(context.Response.Body);
        Assert.Equal("assistant.context.required_unavailable", response.RootElement.GetProperty("error").GetProperty("code").GetString());
        Assert.DoesNotContain(missingId, response.RootElement.GetRawText());
        Assert.Empty(await sessions.ListMessagesAsync(session.Id));
        Assert.Single(await sessions.ListContextAsync(session.Id));
        Assert.DoesNotContain(await scope.ServiceProvider.GetRequiredService<IAssistantAuditReader>().ListAsync(session.Id),
            item => item.Kind is AssistantAuditEventKind.ContextCollected or AssistantAuditEventKind.ToolInvoked or AssistantAuditEventKind.ProposalCreated);
    }

    [Fact]
    public void Maps_exactly_seventeen_named_operations()
    {
        using var services = new ServiceCollection().AddRouting().AddAssistantEndpoints().BuildServiceProvider();
        var app = new TestEndpointRouteBuilder(services);

        AssistantApi.MapAssistantApi(app);

        var names = app.DataSources
            .SelectMany(x => x.Endpoints)
            .Select(x => x.Metadata.GetMetadata<EndpointNameMetadata>()?.EndpointName)
            .Where(x => x is not null)
            .OrderBy(x => x)
            .ToArray();

        Assert.Equal(17, names.Length);
        Assert.All(names, name => Assert.StartsWith("ElsaAIApiEndpoints", name, StringComparison.Ordinal));
    }

    [Fact]
    public void Every_route_declares_owner_minimal_authoring_and_exactly_one_permission_disposition()
    {
        using var services = new ServiceCollection().AddRouting().AddAssistantEndpoints().BuildServiceProvider();
        var app = new TestEndpointRouteBuilder(services);
        AssistantApi.MapAssistantApi(app);

        var permissions = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["ElsaAIApiEndpointsBootstrap"] = AssistantPermissionKeys.Use,
            ["ElsaAIApiEndpointsCreateSession"] = AssistantPermissionKeys.Use,
            ["ElsaAIApiEndpointsGetSession"] = AssistantPermissionKeys.Use,
            ["ElsaAIApiEndpointsChangeAutonomy"] = AssistantPermissionKeys.Use,
            ["ElsaAIApiEndpointsPostMessage"] = AssistantPermissionKeys.Use,
            ["ElsaAIApiEndpointsCancelTurn"] = AssistantPermissionKeys.Use,
            ["ElsaAIApiEndpointsStreamSession"] = AssistantPermissionKeys.Use,
            ["ElsaAIApiEndpointsFeedback"] = AssistantPermissionKeys.Use,
            ["ElsaAIApiEndpointsApproveProposal"] = AssistantPermissionKeys.Proposals,
            ["ElsaAIApiEndpointsDenyProposal"] = AssistantPermissionKeys.Proposals,
            ["ElsaAIApiEndpointsExecuteProposal"] = AssistantPermissionKeys.Proposals,
            ["ElsaAIApiEndpointsAcknowledgeClientInvocation"] = AssistantPermissionKeys.Proposals,
            ["ElsaAIApiEndpointsAudit"] = AssistantPermissionKeys.Audit,
            ["ElsaAIApiEndpointsListSessions"] = AssistantPermissionKeys.Use,
            ["ElsaAIApiEndpointsListSessionProposals"] = AssistantPermissionKeys.Use,
            ["ElsaAIApiEndpointsWithdrawMessage"] = AssistantPermissionKeys.Use,
            ["ElsaAIApiEndpointsResolveClientInvocation"] = AssistantPermissionKeys.Proposals
        };
        var codec = new PermissionPolicyCodec();

        var endpoints = app.DataSources.SelectMany(x => x.Endpoints).Cast<RouteEndpoint>().ToArray();
        Assert.Equal(permissions.Count, endpoints.Length);
        foreach (var endpoint in endpoints)
        {
            var operationId = endpoint.Metadata.GetMetadata<EndpointNameMetadata>()?.EndpointName;
            Assert.NotNull(operationId);
            Assert.Equal("Elsa.AI.Api", endpoint.Metadata.GetMetadata<EndpointOwnershipMetadata>()?.OwnerId);
            Assert.Equal(EndpointAuthoringModels.MinimalApi, endpoint.Metadata.GetMetadata<EndpointAuthoringMetadata>()?.Model);

            var dispositions = endpoint.Metadata.GetOrderedMetadata<EndpointSecurityDispositionMetadata>();
            Assert.Single(dispositions);
            Assert.Equal(EndpointSecurityDispositionKind.Permission, dispositions[0].Kind);
            Assert.Equal(codec.Format(PermissionPolicyDescriptor.Single(permissions[operationId!])), dispositions[0].Value);

            var authorization = endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>();
            Assert.Single(authorization);
            Assert.Equal(dispositions[0].Value, authorization[0].Policy);
            Assert.DoesNotContain(endpoint.Metadata, item => item is IAllowAnonymous);
        }
    }

    [Fact]
    public void The_stream_is_documented_as_an_event_stream()
    {
        using var services = new ServiceCollection().AddRouting().AddAssistantEndpoints().BuildServiceProvider();
        var app = new TestEndpointRouteBuilder(services);
        AssistantApi.MapAssistantApi(app);
        var endpoint = Assert.Single(app.DataSources.SelectMany(x => x.Endpoints), x => x.Metadata.GetMetadata<EndpointNameMetadata>()?.EndpointName == "ElsaAIApiEndpointsStreamSession");

        var success = Assert.Single(endpoint.Metadata.GetOrderedMetadata<IProducesResponseTypeMetadata>(), x => x.StatusCode == StatusCodes.Status200OK);

        Assert.Equal(["text/event-stream"], success.ContentTypes);
    }

    [Theory]
    [InlineData("content")]
    [InlineData("message")]
    public async Task A_prompt_in_the_url_is_refused(string member)
    {
        using var root = AssistantTestServices.Create(services => services.AddRouting().AddAssistantEndpoints());
        using var scope = root.CreateScope();
        var sessions = scope.ServiceProvider.GetRequiredService<IAssistantSessionService>();
        var session = await sessions.CreateAsync(new("tenant-1", "actor-1", "conversation-1", "test", "explain", null, AssistantPolicy.Default, new Dictionary<string, string>()));
        var app = new TestEndpointRouteBuilder(scope.ServiceProvider);
        AssistantApi.MapAssistantApi(app);
        var endpoint = Assert.Single(app.DataSources.SelectMany(x => x.Endpoints), x => x.Metadata.GetMetadata<EndpointNameMetadata>()?.EndpointName == "ElsaAIApiEndpointsPostMessage");
        var body = "{}"u8.ToArray();
        var context = new DefaultHttpContext { RequestServices = scope.ServiceProvider, User = new ClaimsPrincipal(new ClaimsIdentity([
            new Claim(ClaimTypes.NameIdentifier, "actor-1"), new Claim("elsa.identity.tenant_id", "tenant-1")], "test")) };
        context.Request.RouteValues["sessionId"] = session.Id;
        context.Request.QueryString = new($"?{member}=hello");
        context.Request.ContentType = "application/json";
        context.Request.Body = new MemoryStream(body);
        context.Request.ContentLength = body.Length;
        context.Response.Body = new MemoryStream();

        await endpoint.RequestDelegate!(context);

        Assert.Equal(StatusCodes.Status400BadRequest, context.Response.StatusCode);
        Assert.Empty(await sessions.ListMessagesAsync(session.Id));
    }
}
