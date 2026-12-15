using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Elsa.Api.AspNetCore;
using Elsa.Api.Capabilities.Contracts;
using Elsa.Api.Capabilities.Models;
using Elsa.Foundation.Identity.Authorization;
using Elsa.Foundation.Identity.Core.Authorization;
using Elsa.Workflows.Runtime.Api.Authorization;
using Elsa.Workflows.Runtime.Api.Capabilities;
using Elsa.Workflows.Runtime.KernelHost;
using Kernel.Foundation.Contracts;
using Kernel.Native;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Elsa.Workflows.Runtime.KernelApi;

internal sealed class KernelParkRecovery(KernelRunReader runs, KernelRuns foundation, KernelOperatorIngress operators,
    NormalizedPrincipalValidator principals, IPermissionAuthorizationService authorization, TimeProvider clock)
{
    internal const string Route = "runtime/workflows/instances/{workflowExecutionId}/recovery";
    private static readonly TimeSpan Budget = TimeSpan.FromSeconds(5);
    private static readonly JsonSerializerOptions ReplyJson = new(JsonSerializerDefaults.Web);
    private readonly TimeProvider _clock = clock;

    internal sealed record Selection(string? Token, string? OperationId = null, string? Reason = null);
    internal sealed record ActivityRetry(string ActivityId, string ActivityExecutionId, string IncidentId, string Token);
    internal sealed record RecoveryView(string Status, DateTimeOffset? ParkedAt = null, string? Token = null)
    {
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public IReadOnlyList<ActivityRetry>? ActivityRetries { get; init; }
    }

    internal static void Map(IEndpointRouteBuilder routes)
    {
        routes.MapGet(Route, static (string workflowExecutionId, HttpContext context) =>
                WithRecoveryAsync(context, (recovery, token) => recovery.ReadAsync(workflowExecutionId, context, token)))
            .WithOwner(WorkflowsRuntimeKernelRetainedApiFeature.RouteOwner)
            .WithAuthoringModel(EndpointAuthoringModels.MinimalApi)
            .RequirePermission(WorkflowRuntimePermissions.WorkflowRuntimeManage)
            .WithName("ReadWorkflowRunRecovery")
            .Produces<RecoveryView>();
        routes.MapPost(Route, static (string workflowExecutionId, Selection selection, HttpContext context) =>
                WithRecoveryAsync(context, (recovery, token) => recovery.ResumeAsync(workflowExecutionId, selection, context, token)))
            .WithOwner(WorkflowsRuntimeKernelRetainedApiFeature.RouteOwner)
            .WithAuthoringModel(EndpointAuthoringModels.MinimalApi)
            .RequirePermission(WorkflowRuntimePermissions.WorkflowRuntimeManage)
            .WithName("RecoverWorkflowRun")
            .Produces(StatusCodes.Status202Accepted);
    }

    private static async Task<IResult> WithRecoveryAsync(HttpContext context,
        Func<KernelParkRecovery, CancellationToken, Task<IResult>> action)
    {
        context.Response.Headers.CacheControl = "no-store";
        if (context.RequestServices.GetService<KernelParkRecovery>() is not { } recovery) return Results.NotFound();
        using var deadline = new CancellationTokenSource(Budget, recovery._clock);
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted, deadline.Token);
        try { return await action(recovery, budget.Token); }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested && !context.RequestAborted.IsCancellationRequested)
        { return Results.StatusCode(StatusCodes.Status503ServiceUnavailable); }
        catch (TimeoutException) { return Results.StatusCode(StatusCodes.Status503ServiceUnavailable); }
    }

    private async Task<IResult> ReadAsync(string workflowExecutionId, HttpContext context, CancellationToken token)
    {
        var view = await ReadAuthorizedAsync(workflowExecutionId, context, token);
        if (view is null) return Results.NotFound();
        if (view.Park is not { } park)
        {
            var retries = await ReadActivityRetriesAsync(view.Header, token);
            return Results.Ok(new RecoveryView("NotParked") { ActivityRetries = retries.Count > 0 ? retries : null });
        }
        var at = DateTimeOffset.FromUnixTimeMilliseconds(park.At);
        return Results.Ok(view.Header.Status == ActorStatus.Faulted && park.OpenResolution is null && view.Selection is { } selection
            ? new RecoveryView("Available", at, selection)
            : new RecoveryView("Unavailable", at));
    }

    private async Task<IResult> ResumeAsync(string workflowExecutionId, Selection selection, HttpContext context, CancellationToken token)
    {
        var view = await ReadAuthorizedAsync(workflowExecutionId, context, token);
        if (view is null) return Results.NotFound();
        if (view.Header.Status == ActorStatus.Running && view.Park is null)
            return await RetryActivityAsync(view.Header, selection, context, token);
        if (view is not { Header.Status: ActorStatus.Faulted, Park: { OpenResolution: null }, Selection: not null } ||
            selection.Token is not { Length: > 0 and <= 1024 } selected) return Results.Conflict();

        var binding = foundation.Tenant;
        var actor = view.Header.Ref;
        var ingress = await operators.Open((scope, target, operation) =>
            scope.Tenant == binding.Tenant && target == actor && operation == Kinds.Recover, token);
        // Each submission checks the presented mark. An earlier command's receipt cannot acknowledge a new Park.
        var admission = await ingress.SendAsync(binding, new Target.Ref(actor), Guid.NewGuid().ToString("N"), Kinds.Recover,
            JsonSerializer.Serialize(new OperatorCommand(selected, ExpectedTarget: actor)), cancellationToken: token);
        if (admission.Outcome is AdmissionOutcome.Accepted or AdmissionOutcome.Duplicate) return Results.Accepted();
        if (admission.Reason is RefusalReason.RateLimited or RefusalReason.NodeBusy or RefusalReason.InboxFull)
        {
            if (admission.RetryAfter is { } retry)
                context.Response.Headers.RetryAfter = Math.Max(1, Math.Ceiling(retry.TotalSeconds)).ToString(CultureInfo.InvariantCulture);
            return Results.StatusCode(admission.Reason == RefusalReason.RateLimited
                ? StatusCodes.Status429TooManyRequests
                : StatusCodes.Status503ServiceUnavailable);
        }
        return Results.Conflict();
    }

    private async Task<IResult> RetryActivityAsync(ActorHeader header, Selection selection, HttpContext context, CancellationToken token)
    {
        if (selection.Token is not { Length: 64 } mark || selection.OperationId is not { Length: > 0 and <= 128 } operation ||
            selection.Reason is not { Length: > 0 and <= 1024 } reason)
            return Results.Conflict(new { status = "InvalidActivityRetrySelection" });
        var retries = await ReadActivityRetriesAsync(header, token);
        if (retries.SingleOrDefault(item => StringComparer.Ordinal.Equals(item.Token, mark)) is not { } selected)
            return Results.Conflict(new { status = "StaleActivityRetrySelection" });

        var binding = foundation.Tenant;
        var actor = header.Ref;
        var ingress = await operators.Open((scope, target, kind) =>
            scope.Tenant == binding.Tenant && target == actor && kind == NativeRetry.Kind, token);
        var request = new NativeRetry(operation, selected.ActivityExecutionId, selected.IncidentId, reason) { RequireSelective = true };
        var reply = await ingress.RequestAsync(binding, new Target.Ref(actor), Guid.NewGuid().ToString("N"), NativeRetry.Kind,
            JsonSerializer.Serialize(request), null, new(null, await operators.ReadClock(token) + (long)Budget.TotalMilliseconds), token);
        if (reply.RefusalReason is RefusalReason.RateLimited or RefusalReason.NodeBusy or RefusalReason.InboxFull)
        {
            if (reply.RetryAfter is { } retry)
                context.Response.Headers.RetryAfter = Math.Max(1, Math.Ceiling(retry.TotalSeconds)).ToString(CultureInfo.InvariantCulture);
            return Results.StatusCode(reply.RefusalReason == RefusalReason.RateLimited
                ? StatusCodes.Status429TooManyRequests
                : StatusCodes.Status503ServiceUnavailable);
        }
        if (reply.Error is "timeout" or "lost") return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
        if (reply.Error is not null) return Results.Conflict(new { status = "ActivityRetryAdmissionRefused" });
        var outcome = ReadRetryDecision(reply.Item);
        if (outcome?.Id != operation) return Results.Conflict(new { status = "ActivityRetryReceiptUnavailable" });
        return outcome.Result is "Accepted" or "Duplicate"
            ? Results.Accepted()
            : Results.Conflict(new { status = outcome.Result });
    }

    private static NativeRetryResult? ReadRetryDecision(object? item)
    {
        try
        {
            return item switch
            {
                NativeRetryResult result => result,
                JsonElement { ValueKind: JsonValueKind.Object } json => json.Deserialize<NativeRetryResult>(ReplyJson),
                System.Text.Json.Nodes.JsonObject json => json.Deserialize<NativeRetryResult>(ReplyJson),
                _ => null
            };
        }
        catch (JsonException) { return null; }
    }

    private async Task<IReadOnlyList<ActivityRetry>> ReadActivityRetriesAsync(ActorHeader header, CancellationToken token)
    {
        if (header.Status != ActorStatus.Running ||
            await foundation.ReadCommittedStateAsync(header.Ref, token) is not { Status: ActorStatus.Running, State: { } state } checkpoint ||
            Kernel.WorkflowActor.WorkflowActor.DescribeRun(header)?.Model != NativeExecutionModel.ModelKey ||
            JsonSerializer.Deserialize<NativeState>(state) is not { } native)
            return [];

        return [.. native.Frames.Values.Where(frame => frame.SelectiveRetry && frame.Intervention is not null)
            .OrderBy(frame => frame.Id.Length).ThenBy(frame => frame.Id, StringComparer.Ordinal)
            .Select(frame => new ActivityRetry(frame.Node, frame.Id, frame.Intervention!.Id,
                ActivityRetryToken(header.Ref, frame.Id, frame.Intervention.Id)))];
    }

    private static string ActivityRetryToken(ActorRef actor, string frameId, string incidentId) =>
        Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new[] { actor.Id, frameId, incidentId })));

    private async Task<ActorView?> ReadAuthorizedAsync(string workflowExecutionId, HttpContext context, CancellationToken token)
    {
        if (KernelRunOperatorCaller.Read(context.User, principals) is not { } caller || !caller.Matches(foundation.Tenant) ||
            await runs.GetAsync(workflowExecutionId, token) is not { View: { } view, IsolatedReads: null } run) return null;
        var permission = new PermissionEvaluationContext(caller.Principal, WorkflowRuntimePermissions.WorkflowRuntimeManage, caller.Tenant, run.State);
        return (await authorization.AuthorizeAsync(permission, token)).Succeeded ? view : null;
    }
}

internal sealed class KernelParkRecoveryCapabilitySource : IApiCapabilitySource
{
    public ValueTask<IReadOnlyCollection<ApiCapabilityDeclaration>> GetCapabilitiesAsync(CancellationToken cancellationToken = default) =>
        ValueTask.FromResult<IReadOnlyCollection<ApiCapabilityDeclaration>>([
            new(RuntimeApiCapabilities.CapabilityId, 1,
                [new("workflow-instance-recovery", KernelParkRecovery.Route, templated: true)],
                $"{WorkflowsRuntimeKernelRetainedApiFeature.RouteOwner}.Recovery")]);
}
