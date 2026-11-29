using Elsa.Workflows.Runtime.Inspection.Core;
using Elsa.Api.AspNetCore;
using Elsa.Foundation.Identity.Core.Authorization;
using Elsa.Foundation.Identity.Authorization;
using Elsa.Foundation.Identity.Extensions;
using Elsa.Workflows.Runtime.Api;
using Elsa.Workflows.Runtime.Api.Contracts;
using Elsa.Workflows.Runtime.Api.Handlers;
using Elsa.Workflows.Runtime.Api.Models;
using Elsa.Workflows.Runtime.Api.Services;
using Elsa.Workflows.Runtime.Api.Requests;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Exceptions;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Core.Options;
using Elsa.Workflows.Runtime.Services.Executables;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using MinimalEndpoints;
using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Xunit;

namespace Elsa.Workflows.Runtime.Api.Tests;

/// <summary>Direct Minimal API regression coverage for the high-risk behavior formerly exercised through endpoint classes.</summary>
public sealed class RuntimeMinimalApiBehaviorTests
{
    private const string ExecutePath = "/runtime/workflows/executables/artifact-1/execute";
    private const string ActivityPath = "/runtime/workflows/instances/wf-1/activity-executions/ae-1";
    private const string DescendantsPath = ActivityPath + "/descendants";
    private const string LayoutPath = ActivityPath + "/layout";
    private const string ValuePayloadPath = ActivityPath + "/value-evidence/value-1/payload";
    private const string ActivationSlotPath = "/runtime/workflows/activation-slots/definition-1/default";

    [Theory]
    [InlineData(PersistenceMode.Durable)]
    [InlineData(PersistenceMode.Balanced)]
    [InlineData(PersistenceMode.Ephemeral)]
    public async Task Persistence_mode_read_reports_the_configured_host_default(PersistenceMode mode)
    {
        await using var host = await StartAsync(_ => null, services =>
            services.AddSingleton(new PersistenceModeOptions { Mode = mode }));
        using var response = await host.Client.GetAsync("/runtime/workflows/persistence-mode");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(mode.ToString(), json.RootElement.GetProperty("persistenceMode").GetString());
        var endpoint = host.FindEndpoint("runtime/workflows/persistence-mode");
        var policy = Assert.Single(endpoint.Metadata.GetOrderedMetadata<Microsoft.AspNetCore.Authorization.IAuthorizeData>());
        var parsed = new PermissionPolicyCodec().Parse(policy.Policy!);
        Assert.Equal(PermissionKey.Normalize(Elsa.Workflows.Runtime.Api.Authorization.WorkflowRuntimePermissions.WorkflowRuntimeRead),
            Assert.Single(Assert.IsType<PermissionPolicyDescriptor>(parsed.Descriptor).Permissions));
        var link = Assert.Single(Elsa.Workflows.Runtime.Api.Capabilities.RuntimeApiCapabilities.StaticDeclaration.Links,
            item => item.Rel == "runtime-persistence-mode");
        Assert.Equal("runtime/workflows/persistence-mode", link.Href);
        Assert.False(link.Templated);
    }

    [Fact]
    public async Task Activity_collection_pages_exact_matches_and_binds_cursor_to_query_and_access()
    {
        var workflows = new Elsa.Workflows.Runtime.Services.Executions.InMemoryWorkflowExecutionStateStore();
        var inspections = new Elsa.Workflows.Runtime.Services.ActivityExecutions.InMemoryActivityExecutionInspectionStore();
        var authorization = new BrowserAuthorization();
        var now = DateTimeOffset.UnixEpoch;
        await workflows.SaveAsync(new WorkflowExecutionState("wf-1", new WorkflowExecutableIdentity("artifact", "definition", "version", "1", "hash"),
            WorkflowExecutionStatus.Completed, null, now, now, now, now, null, null, "tenant-a", new Dictionary<string, string>()));
        foreach (var id in new[] { "ae-2", "ae-1" })
        {
            await inspections.SaveAsync(new ActivityExecutionInspectionProjection(id, "wf-1", "node", "authored", "Custom.Activity", "1",
                ActivityExecutionStatus.Completed, null, 1, now, now, now, null, null, now,
                ActivitySchedulingProvenance.From("wf-1", null, null, null, null, null, null, "test"), ["Done"], [], [], [],
                new Dictionary<string, string> { ["private"] = "must-not-leak" }));
        }
        var codec = new Elsa.Workflows.Runtime.Services.Recovery.HmacRuntimeRecoveryContinuationCodec(Options.Create(new RuntimeRecoveryContinuationOptions
        { SigningKey = "browser-test-signing-key-at-least-32-bytes" }));
        await using var host = await StartAsync(_ => DispatchView(WorkflowExecutionCommandDispatchStatus.Accepted), services =>
        {
            services.AddSingleton<IWorkflowExecutionStateStore>(workflows);
            services.AddSingleton<IActivityExecutionInspectionStore>(inspections);
            services.AddSingleton<IActivityInspectionContextAsync>(authorization);
            services.AddSingleton<IRuntimeRecoveryContinuationCodec>(codec);
        });
        const string path = "/runtime/workflows/instances/wf-1/activity-executions?executableNodeId=node&limit=1";
        using var response = await host.Client.GetAsync(path);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var text = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain("must-not-leak", text, StringComparison.Ordinal);
        using var json = JsonDocument.Parse(text);
        Assert.Equal(2, json.RootElement.GetProperty("totalCount").GetInt64());
        Assert.Equal(2, json.RootElement.GetProperty("items")[0].GetProperty("position").GetInt64());
        Assert.Equal("ae-2", json.RootElement.GetProperty("items")[0].GetProperty("execution").GetProperty("activityExecutionId").GetString());
        var cursor = Uri.EscapeDataString(json.RootElement.GetProperty("previousCursor").GetString()!);
        using (var binding = JsonDocument.Parse(codec.DecodeJson("elsa-runtime-activity-execution-browser-v1", Uri.UnescapeDataString(cursor))))
            Assert.True(binding.RootElement.GetProperty("Binding").GetString() == "F44327AC9306EF927BDB79B10E1AE80B4079A54339E618F857E1B14CC7939090",
                "Activity browser binding [wf-1,node,null,null,1,tenant-a,browser-test,structure-only]: First-stable hash freeze requires an explicit identity/migration decision.");
        using var earlier = await host.Client.GetAsync(path + "&cursor=" + cursor);
        Assert.Equal(HttpStatusCode.OK, earlier.StatusCode);
        using var earlierJson = JsonDocument.Parse(await earlier.Content.ReadAsStringAsync());
        Assert.Equal("ae-1", earlierJson.RootElement.GetProperty("items")[0].GetProperty("execution").GetProperty("activityExecutionId").GetString());
        using var changedQuery = await host.Client.GetAsync(path + "&parentActivityExecutionId=other&cursor=" + cursor);
        Assert.Equal(HttpStatusCode.BadRequest, changedQuery.StatusCode);
        authorization.Profile = "changed";
        using var changedAccess = await host.Client.GetAsync(path + "&cursor=" + cursor);
        Assert.Equal(HttpStatusCode.BadRequest, changedAccess.StatusCode);
        authorization.TenantScope = "tenant-b";
        using var otherTenant = await host.Client.GetAsync(path);
        Assert.Equal(HttpStatusCode.NotFound, otherTenant.StatusCode);
        authorization.TenantScope = "tenant-a";
        authorization.Allowed = false;
        using var denied = await host.Client.GetAsync(path);
        Assert.Equal(HttpStatusCode.NotFound, denied.StatusCode);
        Assert.DoesNotContain("ae-2", await denied.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    private sealed class BrowserAuthorization : IActivityInspectionContextAsync
    {
        public string TenantScope { get; set; } = "tenant-a";
        public string AuditSubject => "browser-test";
        public string RequestCorrelationId => "test";
        public string Profile { get; set; } = "structure-only";
        public bool Allowed { get; set; } = true;
        public ValueTask<string> GetAuthorizationProfileAsync(CancellationToken cancellationToken = default) => ValueTask.FromResult(Profile);
        public ValueTask<bool> CanInspectStructureAsync(WorkflowExecutionState workflowExecution, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(Allowed && workflowExecution.TenantId == TenantScope);
        public ValueTask<bool> CanInspectSensitiveValuesAsync(WorkflowExecutionState workflowExecution, CancellationToken cancellationToken = default) => ValueTask.FromResult(false);
        public ValueTask<bool> CanResolveSensitiveValuePayloadsAsync(WorkflowExecutionState workflowExecution, CancellationToken cancellationToken = default) => ValueTask.FromResult(false);
    }

    [Theory]
    [InlineData(WorkflowExecutionCommandDispatchStatus.Accepted, HttpStatusCode.OK)]
    [InlineData(WorkflowExecutionCommandDispatchStatus.AcceptedButFaulted, HttpStatusCode.OK)]
    [InlineData(WorkflowExecutionCommandDispatchStatus.Duplicate, HttpStatusCode.OK)]
    [InlineData(WorkflowExecutionCommandDispatchStatus.Deferred, HttpStatusCode.OK)]
    [InlineData(WorkflowExecutionCommandDispatchStatus.Rejected, HttpStatusCode.Conflict)]
    public async Task Execute_maps_each_dispatch_status_to_its_honest_http_status(
        WorkflowExecutionCommandDispatchStatus dispatchStatus,
        HttpStatusCode expectedStatus)
    {
        await using var host = await StartAsync(_ => DispatchView(dispatchStatus));

        using var response = await host.Client.PostAsJsonAsync(ExecutePath, new { });

        Assert.Equal(expectedStatus, response.StatusCode);
    }

    [Fact]
    public async Task Activation_slot_reads_use_the_runtime_authority_and_render_missing_slots_as_404()
    {
        var authority = new InMemoryWorkflowActivationAuthority();
        await authority.TryActivateAsync(new WorkflowActivationSlotRequest(
            "definition-1",
            "default",
            "activation-1",
            WorkflowActivationSource.ArtifactReconciliation("source-1"),
            0,
            DateTimeOffset.UnixEpoch));
        await using var host = await StartAsync(
            _ => DispatchView(WorkflowExecutionCommandDispatchStatus.Accepted),
            services =>
            {
                services.AddSingleton<IWorkflowActivationAuthority>(authority);
                services.Configure<ActivationChannelOptions>(options =>
                {
                    options.AllowAdHocChannels = false;
                    options.Channels = [new() { Name = "default", DisplayName = "Production", Description = "Normal traffic" }];
                });
            });

        using var list = await host.Client.GetAsync("/runtime/workflows/activation-slots/definition-1");
        using var detail = await host.Client.GetAsync(ActivationSlotPath);
        using var missing = await host.Client.GetAsync("/runtime/workflows/activation-slots/definition-1/missing");

        Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        Assert.Equal(HttpStatusCode.OK, detail.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        var listBody = await list.Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(listBody.GetProperty("allowAdHocChannels").GetBoolean());
        Assert.Equal("Production", Assert.Single(listBody.GetProperty("channels").EnumerateArray())
            .GetProperty("displayName").GetString());
        var detailBody = await detail.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("activation-1", detailBody.GetProperty("activeActivationId").GetString());
        Assert.Equal("artifact-reconciliation", detailBody.GetProperty("sourceKind").GetString());
        Assert.Equal("Normal traffic", detailBody.GetProperty("channel").GetProperty("description").GetString());
    }

    [Theory]
    [InlineData("/runtime/workflows/instances")]
    [InlineData("/runtime/workflows/instances/page")]
    public async Task Instance_list_routes_bind_and_describe_the_incident_health_query(string path)
    {
        ListWorkflowInstances? capturedRequest = null;
        await using var host = await StartAsync(
            _ => null,
            services => services.AddSingleton<IWorkflowInstanceListService>(
                new RecordingWorkflowInstanceListService(request => capturedRequest = request)));

        using var response = await host.Client.GetAsync($"{path}?incidentHealth=blocking");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("blocking", capturedRequest?.IncidentHealth);
        var healthParameter = Assert.Single(host.FindEndpoint(path).Metadata
            .GetOrderedMetadata<EndpointParameterMetadata>()
            .Where(parameter => parameter.Name == nameof(ListWorkflowInstances.IncidentHealth)));
        Assert.Equal(EndpointBindingSource.Query, healthParameter.Source);
        Assert.Equal(typeof(IncidentHealth), healthParameter.Type);
        Assert.False(healthParameter.Required);
    }

    [Theory]
    [InlineData("/runtime/workflows/instances", "incidentHealth=unknown")]
    [InlineData("/runtime/workflows/instances/page", "incidentHealth=unknown")]
    [InlineData("/runtime/workflows/instances", "incidentHealth=active&incidentHealth=blocking")]
    [InlineData("/runtime/workflows/instances/page", "incidentHealth=active&incidentHealth=blocking")]
    public async Task Instance_list_health_query_is_not_silently_ignored_when_invalid(string path, string query)
    {
        ListWorkflowInstances? capturedRequest = null;
        await using var host = await StartAsync(
            _ => null,
            services => services.AddSingleton<IWorkflowInstanceListService>(
                new RecordingWorkflowInstanceListService(request =>
                {
                    capturedRequest = request;
                    if (request.IncidentHealth is not (null or "active" or "blocking" or "none"))
                        throw new ArgumentException("Invalid incident health filter.", nameof(request.IncidentHealth));
                })));

        using var response = await host.Client.GetAsync($"{path}?{query}");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(query.Contains('&') ? "active,blocking" : "unknown", capturedRequest?.IncidentHealth);
    }

    /// <remarks>
    /// These five operations declare <see cref="EndpointBodyMode.RequiredWithContentTypeAndPayload"/>,
    /// whose whole reason for existing is this case: a literal-null payload is answered at the media
    /// gate as a bare 415, not as the 400 problem document every other required mode produces.
    /// <para>
    /// The coverage used to live in the in-tree framework's own suite, which went away when the
    /// framework moved to MinimalEndpoints. Without a test here, the five endpoints depend on a
    /// package behaviour that nothing in this repository checks, and a future package change could
    /// move them from 415 to 400 silently.
    /// </para>
    /// </remarks>
    /// <remarks>
    /// Two of the five, not all five: the other three require <c>WorkflowRuntimeManage</c>, and this
    /// harness's principal holds <c>WorkflowRuntimeExecute</c> only, so authorization would answer
    /// before the binder ever reached the media gate. All five declare the same body mode, so these
    /// two pin the behaviour that matters.
    /// </remarks>
    [Theory]
    [InlineData("POST", "/runtime/workflows/executables/artifact-1/execute")]
    [InlineData("POST", "/runtime/workflows/stimuli")]
    public async Task A_literal_null_payload_is_a_bare_415_and_not_a_problem_document(string method, string path)
    {
        await using var host = await StartAsync(_ => DispatchView(WorkflowExecutionCommandDispatchStatus.Accepted));

        using var request = new HttpRequestMessage(new HttpMethod(method), path)
        {
            Content = new StringContent("null", Encoding.UTF8, "application/json")
        };
        using var response = await host.Client.SendAsync(request);

        Assert.Equal(HttpStatusCode.UnsupportedMediaType, response.StatusCode);
        Assert.Empty(await response.Content.ReadAsStringAsync());
    }

    /// <summary>The boundary the gate must not widen past: a malformed body is still a 400.</summary>
    [Fact]
    public async Task A_malformed_payload_is_still_a_problem_document_and_not_swept_into_the_media_gate()
    {
        await using var host = await StartAsync(_ => DispatchView(WorkflowExecutionCommandDispatchStatus.Accepted));

        using var request = new HttpRequestMessage(HttpMethod.Post, ExecutePath)
        {
            Content = new StringContent("{", Encoding.UTF8, "application/json")
        };
        using var response = await host.Client.SendAsync(request);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.NotEmpty(await response.Content.ReadAsStringAsync());
    }

    [Theory]
    [InlineData(typeof(WorkflowExecutableNotFoundException), HttpStatusCode.BadRequest)]
    [InlineData(typeof(WorkflowExecutableReferenceRejectedException), HttpStatusCode.Conflict)]
    [InlineData(typeof(WorkflowExecutableStartRejectedException), HttpStatusCode.BadRequest)]
    [InlineData(typeof(ArgumentException), HttpStatusCode.BadRequest)]
    [InlineData(typeof(InvalidOperationException), HttpStatusCode.InternalServerError)]
    public async Task Execute_maps_expected_failures_to_problem_details_without_disclosing_unexpected_errors(
        Type exceptionType,
        HttpStatusCode expectedStatus)
    {
        const string secret = "storage-secret-must-not-cross-the-boundary";
        Exception exception = exceptionType == typeof(WorkflowExecutableNotFoundException)
            ? new WorkflowExecutableNotFoundException("artifact-1")
            : exceptionType == typeof(WorkflowExecutableReferenceRejectedException)
                ? new WorkflowExecutableReferenceRejectedException("artifact-1", WorkflowExecutableReferenceScope.Published, WorkflowExecutableReferenceRejectionReason.SelectionNotFound)
                : exceptionType == typeof(WorkflowExecutableStartRejectedException)
                    ? new WorkflowExecutableStartRejectedException(WorkflowExecutableStartRejectionCategory.Input, "runtime.input.missing-required", "Required workflow input 'count' was not supplied.")
                : exceptionType == typeof(ArgumentException)
                    ? new ArgumentException("invalid execute request", "sourceReferenceId")
                    : new InvalidOperationException(secret);
        await using var host = await StartAsync(_ => throw exception);

        using var response = await host.Client.PostAsJsonAsync(ExecutePath, new { });
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(expectedStatus, response.StatusCode);
        if (expectedStatus == HttpStatusCode.InternalServerError)
            Assert.DoesNotContain(secret, body, StringComparison.Ordinal);
        else
            Assert.Contains("runtime-request", body, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(WorkflowExecutableStartRejectionCategory.Input, HttpStatusCode.BadRequest)]
    [InlineData(WorkflowExecutableStartRejectionCategory.Policy, HttpStatusCode.InternalServerError)]
    [InlineData(WorkflowExecutableStartRejectionCategory.Authority, HttpStatusCode.InternalServerError)]
    public async Task Execute_maps_only_an_input_contract_start_rejection_to_bad_request(
        WorkflowExecutableStartRejectionCategory category,
        HttpStatusCode expectedStatus)
    {
        await using var host = await StartAsync(_ => throw new WorkflowExecutableStartRejectedException(category, "reason", "Start refused."));

        using var response = await host.Client.PostAsJsonAsync(ExecutePath, new { });

        Assert.Equal(expectedStatus, response.StatusCode);
    }

    [Theory]
    [InlineData("someOtherParam")]
    [InlineData("artifactId")]
    [InlineData(null)]
    public async Task Execute_argument_exceptions_use_the_same_non_disclosing_problem_details_shape(string? parameterName)
    {
        await using var host = await StartAsync(_ => throw new ArgumentException("Invalid execute request.", parameterName));

        using var response = await host.Client.PostAsJsonAsync(ExecutePath, new { });
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(new[] { "type", "title", "status", "detail", "errors" }, body.EnumerateObject().Select(property => property.Name));
        Assert.Equal("https://elsa.dev/problems/runtime-request", body.GetProperty("type").GetString());
        Assert.Equal("Runtime request failed", body.GetProperty("title").GetString());
        Assert.Equal(400, body.GetProperty("status").GetInt32());
        Assert.Equal("Invalid execute request.", body.GetProperty("detail").GetString());
        Assert.Equal(JsonValueKind.Null, body.GetProperty("errors").ValueKind);
        if (parameterName is not null)
            Assert.DoesNotContain(parameterName, body.GetRawText(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Execute_rethrows_cancellation_and_does_not_convert_it_to_a_problem()
    {
        var cancellation = new OperationCanceledException("request canceled");
        await using var host = await StartAsync(_ => throw cancellation);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => host.Client.PostAsJsonAsync(ExecutePath, new { }));
    }

    [Fact]
    public async Task Execute_mapped_delegate_rethrows_the_same_cancellation_instance()
    {
        var cancellation = new OperationCanceledException("request canceled");
        await using var host = await StartAsync(_ => throw cancellation);

        var exception = await Assert.ThrowsAsync<OperationCanceledException>(() => host.InvokeMappedAsync(
            "runtime/workflows/executables/{artifactId}/execute",
            context =>
            {
                context.Request.RouteValues["artifactId"] = "artifact-1";
                context.Request.ContentType = "application/json";
                context.Request.Body = new MemoryStream(System.Text.Encoding.UTF8.GetBytes("{}"));
            }));

        Assert.Same(cancellation, exception);
    }

    [Fact]
    public async Task Execute_source_reference_validation_preserves_400_and_409_dispositions()
    {
        await using (var invalidHost = await StartAsync(request => request is ExecuteWorkflow { SourceReferenceId: " " }
            ? throw new ArgumentException("Source reference ID cannot be blank when provided.", "sourceReferenceId")
            : DispatchView(WorkflowExecutionCommandDispatchStatus.Accepted)))
        {
            using var response = await invalidHost.Client.PostAsJsonAsync(ExecutePath, new { sourceReferenceId = " " });
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }

        await using var rejectedHost = await StartAsync(_ => throw new WorkflowExecutableReferenceRejectedException(
            "artifact-1",
            WorkflowExecutableReferenceScope.Published,
            WorkflowExecutableReferenceRejectionReason.SelectionNotFound));
        using var rejected = await rejectedHost.Client.PostAsJsonAsync(ExecutePath, new { sourceReferenceId = "missing-ref" });
        Assert.Equal(HttpStatusCode.Conflict, rejected.StatusCode);
    }

    [Fact]
    public async Task Malformed_execute_body_returns_400_without_invoking_the_start_seam()
    {
        var calls = 0;
        await using var host = await StartAsync(_ =>
        {
            calls++;
            return DispatchView(WorkflowExecutionCommandDispatchStatus.Accepted);
        });
        using var request = new HttpRequestMessage(HttpMethod.Post, ExecutePath)
        {
            Content = new StringContent("{malformed", System.Text.Encoding.UTF8, "application/json")
        };

        using var response = await host.Client.SendAsync(request);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(0, calls);
    }

    [Fact]
    public async Task Missing_activity_execution_uses_the_canonical_404_problem_on_all_inspection_routes()
    {
        await using var host = await StartAsync(request => request switch
        {
            GetActivityExecution => null,
            GetActivityExecutionDescendants => null,
            GetActivityExecutionLayout => null,
            GetActivityExecutionValuePayload => ActivityExecutionValuePayloadReadResult.NotFound(),
            _ => throw new InvalidOperationException("unexpected request")
        });

        foreach (var path in new[] { ActivityPath, DescendantsPath, LayoutPath, ValuePayloadPath })
        {
            using var response = await host.Client.GetAsync(path);
            var body = await AssertActivityProblemAsync(response, HttpStatusCode.NotFound, "activity.execution.not-found");
            Assert.Equal(path, body.GetProperty("instance").GetString());
        }
    }

    [Fact]
    public async Task Activity_problem_details_are_exact_at_the_mapped_delegate_boundary()
    {
        await using var host = await StartAsync(_ => null);

        var context = await host.InvokeMappedAsync(
            "runtime/workflows/instances/{workflowExecutionId}/activity-executions/{activityExecutionId}",
            configured =>
            {
                configured.Request.RouteValues["workflowExecutionId"] = "wf-1";
                configured.Request.RouteValues["activityExecutionId"] = "ae-1";
                configured.Request.Path = ActivityPath;
                configured.TraceIdentifier = "trace-runtime-inspection";
            });
        using var document = JsonDocument.Parse(((MemoryStream)context.Response.Body).ToArray());
        var body = document.RootElement;

        Assert.Equal(HttpStatusCode.NotFound, (HttpStatusCode)context.Response.StatusCode);
        Assert.Equal("application/problem+json", context.Response.ContentType);
        Assert.Equal(new[] { "type", "title", "status", "detail", "instance", "errorCode", "traceId", "diagnostics", "cursor" }, body.EnumerateObject().Select(property => property.Name));
        Assert.Equal("https://elsa.dev/problems/activity-execution-not-found", body.GetProperty("type").GetString());
        Assert.Equal("Activity execution not found", body.GetProperty("title").GetString());
        Assert.Equal(404, body.GetProperty("status").GetInt32());
        Assert.Equal("The requested activity execution was not found.", body.GetProperty("detail").GetString());
        Assert.Equal(ActivityPath, body.GetProperty("instance").GetString());
        Assert.Equal("activity.execution.not-found", body.GetProperty("errorCode").GetString());
        Assert.Equal("trace-runtime-inspection", body.GetProperty("traceId").GetString());
        Assert.Empty(body.GetProperty("diagnostics").EnumerateArray());
        Assert.Equal(JsonValueKind.Null, body.GetProperty("cursor").ValueKind);
    }

    [Theory]
    [InlineData(ActivityExecutionHierarchyCursorFailure.Invalid, HttpStatusCode.BadRequest, "activity.request.invalid")]
    [InlineData(ActivityExecutionHierarchyCursorFailure.BindingMismatch, HttpStatusCode.Conflict, "activity.cursor.binding-mismatch")]
    [InlineData(ActivityExecutionHierarchyCursorFailure.Expired, HttpStatusCode.Gone, "activity.cursor.expired")]
    public async Task Descendant_cursor_failures_preserve_safe_problem_details(
        ActivityExecutionHierarchyCursorFailure failure,
        HttpStatusCode expectedStatus,
        string expectedCode)
    {
        var metadata = failure == ActivityExecutionHierarchyCursorFailure.Invalid
            ? null
            : new ActivityExecutionCursorFailureMetadata(
                "activity-execution-hierarchy",
                ActivityExecutionCursorBindingState.Matched,
                ActivityExecutionCursorBindingState.Matched,
                failure == ActivityExecutionHierarchyCursorFailure.BindingMismatch
                    ? ActivityExecutionCursorBindingState.Mismatched
                    : ActivityExecutionCursorBindingState.Matched,
                true,
                "restart-from-first-page");
        await using var host = await StartAsync(_ => throw new ActivityExecutionHierarchyCursorException(
            failure,
            "provider message must not define the wire contract",
            metadata: metadata));

        using var response = await host.Client.GetAsync(DescendantsPath);
        var body = await AssertActivityProblemAsync(
            response,
            expectedStatus,
            expectedCode,
            failure == ActivityExecutionHierarchyCursorFailure.Invalid ? "Invalid activity execution cursor" : null);

        Assert.DoesNotContain("provider message", body.GetRawText(), StringComparison.Ordinal);
        if (metadata is not null)
        {
            var cursor = body.GetProperty("cursor");
            Assert.Equal(metadata.CursorClass, cursor.GetProperty("cursorClass").GetString());
            Assert.True(cursor.GetProperty("recoverable").GetBoolean());
            Assert.Equal(metadata.RecoveryAction, cursor.GetProperty("recoveryAction").GetString());
        }
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden, ActivityExecutionValuePayloadReadOutcome.Denied, "activity.value-payload.forbidden")]
    [InlineData(HttpStatusCode.Conflict, ActivityExecutionValuePayloadReadOutcome.Unavailable, "activity.value-payload.unavailable")]
    public async Task Value_payload_denial_and_unavailability_preserve_their_distinct_problem_codes(
        HttpStatusCode expectedStatus,
        ActivityExecutionValuePayloadReadOutcome outcome,
        string expectedCode)
    {
        await using var host = await StartAsync(_ => new ActivityExecutionValuePayloadReadResult(outcome, null));

        using var response = await host.Client.GetAsync(ValuePayloadPath);

        await AssertActivityProblemAsync(response, expectedStatus, expectedCode);
    }

    [Fact]
    public async Task Value_payload_plain_format_reaches_the_reader_and_an_incomplete_snapshot_is_a_409_snapshotIncomplete()
    {
        // Spec 1249: the format query value binds to the read, and an incomplete snapshot answers with its own code.
        string? seenFormat = "unset";
        await using var host = await StartAsync(request =>
        {
            seenFormat = ((GetActivityExecutionValuePayload)request).Format;
            return ActivityExecutionValuePayloadReadResult.Incomplete();
        });

        using var response = await host.Client.GetAsync(ValuePayloadPath + "?format=plain");

        Assert.Equal("plain", seenFormat);
        await AssertActivityProblemAsync(response, HttpStatusCode.Conflict, "snapshotIncomplete", "Captured value is not complete");
    }

    [Theory]
    [InlineData("?format=plain", "plain", HttpStatusCode.NotFound)]
    [InlineData("", null, HttpStatusCode.NotFound)]
    public async Task Instance_read_binds_the_format_query_value(string query, string? expected, HttpStatusCode status)
    {
        var details = new RecordingInstanceDetails();
        await using var host = await StartAsync(_ => null, services => services.AddSingleton<IWorkflowInstanceDetailsService>(details));

        using var response = await host.Client.GetAsync("/runtime/workflows/instances/wf-1" + query);

        Assert.Equal(status, response.StatusCode);
        Assert.Equal(expected, Assert.Single(details.Requests).Format);
    }

    [Fact]
    public async Task Instance_read_refuses_an_unknown_format_before_any_read()
    {
        await using var host = await StartAsync(_ => null);

        using var response = await host.Client.GetAsync("/runtime/workflows/instances/missing?format=xml");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    private sealed class RecordingInstanceDetails : IWorkflowInstanceDetailsService
    {
        public List<GetWorkflowInstance> Requests { get; } = [];

        public Task<WorkflowInstanceDetailsView?> GetAsync(GetWorkflowInstance request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            return Task.FromResult<WorkflowInstanceDetailsView?>(null);
        }
    }

    [Fact]
    public async Task Value_payload_unknown_format_is_a_400()
    {
        await using var host = await StartAsync(_ => ActivityExecutionValuePayloadReadResult.Incomplete());

        using var response = await host.Client.GetAsync(ValuePayloadPath + "?format=xml");

        await AssertActivityProblemAsync(response, HttpStatusCode.BadRequest, "activity.request.invalid");
    }

    [Fact]
    public async Task Value_payload_resolution_returns_the_captured_json_and_rethrows_cancellation()
    {
        var value = new ActivityExecutionValuePayloadView("value-1", "Payload", JsonSerializer.SerializeToElement(new { answer = 42 }));
        await using (var host = await StartAsync(_ => ActivityExecutionValuePayloadReadResult.Resolved(value)))
        {
            using var response = await host.Client.GetAsync(ValuePayloadPath);
            var body = await response.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal("value-1", body.GetProperty("evidenceId").GetString());
            Assert.Equal("Payload", body.GetProperty("captureMode").GetString());
            Assert.Equal(42, body.GetProperty("payload").GetProperty("answer").GetInt32());
        }

        var cancellation = new OperationCanceledException("request canceled");
        await using var canceledHost = await StartAsync(_ => throw cancellation);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => canceledHost.Client.GetAsync(ValuePayloadPath));
    }

    [Fact]
    public async Task Value_payload_mapped_delegate_rethrows_the_same_cancellation_instance()
    {
        var cancellation = new OperationCanceledException("request canceled");
        await using var host = await StartAsync(_ => throw cancellation);

        var exception = await Assert.ThrowsAsync<OperationCanceledException>(() => host.InvokeMappedAsync(
            "runtime/workflows/instances/{workflowExecutionId}/activity-executions/{activityExecutionId}/value-evidence/{evidenceId}/payload",
            context =>
            {
                context.Request.RouteValues["workflowExecutionId"] = "wf-1";
                context.Request.RouteValues["activityExecutionId"] = "ae-1";
                context.Request.RouteValues["evidenceId"] = "value-1";
            }));

        Assert.Same(cancellation, exception);
    }

    [Fact]
    public async Task Activity_inspection_unexpected_failures_are_non_disclosing_and_invalid_requests_are_400()
    {
        await using (var invalidHost = await StartAsync(_ => throw new ArgumentException("invalid inspection request")))
        {
            foreach (var path in new[] { ActivityPath, DescendantsPath, LayoutPath, ValuePayloadPath })
            {
                using var response = await invalidHost.Client.GetAsync(path);
                await AssertActivityProblemAsync(response, HttpStatusCode.BadRequest, "activity.request.invalid");
            }
        }

        const string secret = "inspection-storage-secret";
        await using var unexpectedHost = await StartAsync(_ => throw new InvalidOperationException(secret));
        foreach (var path in new[] { ActivityPath, DescendantsPath, LayoutPath, ValuePayloadPath })
        {
            using var response = await unexpectedHost.Client.GetAsync(path);
            var body = await AssertActivityProblemAsync(response, HttpStatusCode.InternalServerError, "activity.operation.failed");
            Assert.DoesNotContain(secret, body.GetRawText(), StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task Layout_without_a_sidecar_returns_the_automatic_layout_view()
    {
        var view = new ActivityExecutionLayoutView("wf-1", "ae-1", "artifact-1", "", "Automatic", [], "sha256:historical-template", [], [], []);
        await using var host = await StartAsync(_ => view);

        using var response = await host.Client.GetAsync(LayoutPath);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Automatic", body.GetProperty("selection").GetString());
        Assert.Empty(body.GetProperty("nodes").EnumerateArray());
        Assert.Empty(body.GetProperty("connections").EnumerateArray());
    }

    private static async Task<JsonElement> AssertActivityProblemAsync(
        HttpResponseMessage response,
        HttpStatusCode status,
        string code,
        string? expectedTitle = null)
    {
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(status, response.StatusCode);
        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("nosniff", Assert.Single(response.Headers.GetValues("X-Content-Type-Options")));
        Assert.Equal(
            new[] { "type", "title", "status", "detail", "instance", "errorCode", "traceId", "diagnostics", "cursor" },
            body.EnumerateObject().Select(property => property.Name));
        Assert.Equal(code, body.GetProperty("errorCode").GetString());
        Assert.Equal($"https://elsa.dev/problems/{code.Replace('.', '-')}", body.GetProperty("type").GetString());
        Assert.Equal(expectedTitle ?? code switch
        {
            "activity.execution.not-found" => "Activity execution not found",
            "activity.request.invalid" => "Invalid activity execution request",
            "activity.cursor.binding-mismatch" => "Activity execution cursor does not match",
            "activity.cursor.expired" => "Activity execution cursor expired",
            "activity.value-payload.forbidden" => "Activity execution value payload resolution denied",
            "activity.value-payload.unavailable" => "Activity execution value payload unavailable",
            "activity.operation.failed" => "Activity execution inspection failed",
            _ => throw new Xunit.Sdk.XunitException($"Unexpected activity error code '{code}'.")
        }, body.GetProperty("title").GetString());
        Assert.Equal((int)status, body.GetProperty("status").GetInt32());
        Assert.NotEmpty(body.GetProperty("traceId").GetString() ?? string.Empty);
        Assert.Equal(JsonValueKind.Array, body.GetProperty("diagnostics").ValueKind);
        return body;
    }

    private static WorkflowExecutionStartDispatchView DispatchView(WorkflowExecutionCommandDispatchStatus status) =>
        new("wfexec-1", "artifact-1", "1.0.0", "hash-1", status.ToString(), "envelope-1", "agent-1", "in-process", status == WorkflowExecutionCommandDispatchStatus.Accepted ? null : "reason");

    private static async Task<BehaviorHost> StartAsync(
        Func<object, object?> behavior,
        Action<IServiceCollection>? configureServices = null)
    {
        var builder = WebApplication.CreateBuilder();
        builder.Services.AddElsaEndpoints();
        builder.WebHost.UseTestServer();
        builder.Services.AddAuthentication("RuntimeBehavior")
            .AddScheme<AuthenticationSchemeOptions, AllowAuthenticationHandler>("RuntimeBehavior", _ => { });
        builder.Services.AddFoundationIdentityAbstractions(options =>
            options.NormalizedAuthenticationTypes = new HashSet<string>(StringComparer.Ordinal) { "RuntimeBehavior" });
        builder.Services.AddAuthorization();
        var seams = new BehaviorSeams(behavior);
        builder.Services.AddSingleton<IWorkflowExecutionStartService>(seams);
        builder.Services.AddSingleton<IActivityExecutionInspectionService>(seams);
        builder.Services.AddSingleton<IActivityExecutionDescendantsReader>(seams);
        builder.Services.AddSingleton<IActivityExecutionLayoutReader>(seams);
        builder.Services.AddSingleton<IActivityExecutionValuePayloadReader>(seams);
        configureServices?.Invoke(builder.Services);
        // The owner's failure shapes are DI-provided services, so the host composes the feature
        // exactly like the replay oracle does; the behavior seams above win the TryAdd registrations.
        new WorkflowsRuntimeApiFeature().ConfigureServices(builder.Services);
        var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        WorkflowsRuntimeApi.MapWorkflowsRuntimeApi(app);
        await app.StartAsync();
        return new(app, app.GetTestClient());
    }

    private sealed class BehaviorHost(WebApplication app, HttpClient client) : IAsyncDisposable
    {
        public HttpClient Client { get; } = client;

        public RouteEndpoint FindEndpoint(string route) => app.Services.GetRequiredService<EndpointDataSource>().Endpoints
            .OfType<RouteEndpoint>()
            .Single(candidate => candidate.RoutePattern.RawText?.TrimStart('/') == route.TrimStart('/'));

        public async Task<DefaultHttpContext> InvokeMappedAsync(string route, Action<DefaultHttpContext> configure)
        {
            var endpoint = FindEndpoint(route);
            var context = new DefaultHttpContext { RequestServices = app.Services };
            context.Response.Body = new MemoryStream();
            configure(context);
            await endpoint.RequestDelegate!(context);
            return context;
        }

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await app.DisposeAsync();
        }
    }

    private sealed class RecordingWorkflowInstanceListService(Action<ListWorkflowInstances> observe) : IWorkflowInstanceListService
    {
        public Task<WorkflowInstanceListView> ListAsync(ListWorkflowInstances request, CancellationToken cancellationToken)
        {
            observe(request);
            return Task.FromResult(new WorkflowInstanceListView([], null, false, 0, 0));
        }
    }

    private sealed class BehaviorSeams(Func<object, object?> behavior) :
        IWorkflowExecutionStartService,
        IActivityExecutionInspectionService,
        IActivityExecutionDescendantsReader,
        IActivityExecutionLayoutReader,
        IActivityExecutionValuePayloadReader
    {
        public Task<WorkflowExecutionStartDispatchView> ExecuteAsync(ExecuteWorkflow request, CancellationToken cancellationToken) =>
            Task.FromResult((WorkflowExecutionStartDispatchView)behavior(request)!);

        public Task<ActivityExecutionInspectionView?> GetAsync(GetActivityExecution request, CancellationToken cancellationToken) =>
            Task.FromResult((ActivityExecutionInspectionView?)behavior(request));

        public Task<ActivityExecutionHierarchyPageView?> ReadAsync(GetActivityExecutionDescendants request, CancellationToken cancellationToken) =>
            Task.FromResult((ActivityExecutionHierarchyPageView?)behavior(request));

        public Task<ActivityExecutionLayoutView?> ReadAsync(GetActivityExecutionLayout request, CancellationToken cancellationToken) =>
            Task.FromResult((ActivityExecutionLayoutView?)behavior(request));

        public ValueTask<ActivityExecutionValuePayloadReadResult> ReadAsync(
            string workflowExecutionId,
            string activityExecutionId,
            string evidenceId,
            ValueFormat format,
            CancellationToken cancellationToken = default) =>
            ValueTask.FromResult((ActivityExecutionValuePayloadReadResult)behavior(
                new GetActivityExecutionValuePayload(workflowExecutionId, activityExecutionId, evidenceId, format == ValueFormat.Plain ? ValueFormats.PlainName : null))!);
    }

    private sealed class AllowAuthenticationHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync() =>
            Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(
                new ClaimsPrincipal(new ClaimsIdentity(
                    [
                        new Claim(ClaimTypes.NameIdentifier, "operator-1"),
                        new Claim(IdentityClaimTypes.Permission, "workflows/runtime:read"),
                        new Claim(IdentityClaimTypes.Permission, "workflows/runtime:execute"),
                        new Claim(IdentityClaimTypes.Normalized, "v1")
                    ],
                    Scheme.Name)),
                Scheme.Name)));
    }
}
