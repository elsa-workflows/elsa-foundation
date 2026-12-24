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
    NormalizedPrincipalValidator principals, IPermissionAuthorizationService authorization, TimeProvider clock,
    KernelRecoveryIterationPaths? iterationPaths = null)
{
    internal const string Route = "runtime/workflows/instances/{workflowExecutionId}/recovery";
    private static readonly TimeSpan Budget = TimeSpan.FromSeconds(5);
    private readonly TimeProvider _clock = clock;

    // Keep the legacy token out of Retry requests. An older host that ignores the new fields
    // must reject the request rather than silently accepting it as a Resume.
    internal sealed record Selection(string? Token, string? OperationId = null, string? Reason = null,
        string? Mode = null, string? RetryToken = null)
    {
        internal OperatorCommand? ParkCommand(ActorRef actor) => this switch
        {
            { OperationId: not null } or { Reason: not null } => null,
            { Mode: "Retry", Token: null, RetryToken: { Length: > 0 and <= 1024 } mark } =>
                new(mark, RecoverMode.Retry, ExpectedTarget: actor),
            { Mode: null or "Resume", Token: { Length: > 0 and <= 1024 } mark, RetryToken: null } =>
                new(mark, RecoverMode.Resume, ExpectedTarget: actor),
            _ => null
        };
    }
    internal sealed record ActivityRetry(string ActivityId, string ActivityExecutionId, string IncidentId, string Token)
    {
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public IReadOnlyList<RecoveryIterationPosition>? IterationPath { get; init; }
    }
    internal sealed record RecoveryView(string Status, DateTimeOffset? ParkedAt = null, string? Token = null)
    {
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public bool CanRetry { get; init; }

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
                WithRecoveryAsync(context, (recovery, token) => recovery.RecoverAsync(workflowExecutionId, selection, context, token)))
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
        catch (Exception error) when (error is TimeoutException or System.Data.Common.DbException { IsTransient: true })
        { return Results.StatusCode(StatusCodes.Status503ServiceUnavailable); }
    }

    private async Task<IResult> ReadAsync(string workflowExecutionId, HttpContext context, CancellationToken token)
    {
        var run = await ReadAuthorizedAsync(workflowExecutionId, context, token);
        if (run is null) return Results.NotFound();
        var view = run.View;
        if (view.Park is not { } park)
        {
            var retries = await ReadActivityRetriesAsync(run, token);
            return Results.Ok(new RecoveryView("NotParked") { ActivityRetries = retries.Count > 0 ? retries : null });
        }
        var at = DateTimeOffset.FromUnixTimeMilliseconds(park.At);
        return Results.Ok(view.Header.Status == ActorStatus.Faulted && park.OpenResolution is null && view.Selection is { } selection
            ? new RecoveryView("Available", at, selection)
            {
                CanRetry = await CanRetryAsync(operators, foundation.Tenant, view.Header.Ref, selection, token)
            }
            : new RecoveryView("Unavailable", at));
    }

    internal static ValueTask<bool> CanRetryAsync(KernelOperatorIngress ingress, BoundScope scope, ActorRef actor,
        string selection, CancellationToken token) =>
        ingress.CanRetryDelivery?.Invoke(scope, actor, selection, token) ?? ValueTask.FromResult(false);

    private async Task<IResult> RecoverAsync(string workflowExecutionId, Selection selection, HttpContext context, CancellationToken token)
    {
        var view = (await ReadAuthorizedAsync(workflowExecutionId, context, token))?.View;
        if (view is null) return Results.NotFound();
        if (selection.Mode is null && selection.RetryToken is null &&
            (selection.OperationId is not null || selection.Reason is not null ||
             view.Header.Status == ActorStatus.Running && view.Park is null))
            return await RetryActivityAsync(view.Header, selection, context, token);
        if (view is not { Header.Status: ActorStatus.Faulted, Park: { OpenResolution: null }, Selection: not null } ||
            selection.ParkCommand(view.Header.Ref) is not { } command) return Results.Conflict();
        if (command.Mode == RecoverMode.Retry &&
            !await CanRetryAsync(operators, foundation.Tenant, view.Header.Ref, command.Selection!, token))
            return Results.Conflict();

        var binding = foundation.Tenant;
        var actor = view.Header.Ref;
        var ingress = await operators.Open((scope, target, operation) =>
            scope.Tenant == binding.Tenant && target == actor && operation == Kinds.Recover, token);
        // Each submission checks the presented mark. An earlier command's receipt cannot acknowledge a new Park.
        var admission = await ingress.SendAsync(binding, new Target.Ref(actor), Guid.NewGuid().ToString("N"), Kinds.Recover,
            JsonSerializer.Serialize(command), cancellationToken: token);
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
        var actor = header.Ref;
        var checkpoint = await ReadNativeCheckpointAsync(header, token);
        if (checkpoint?.State.Retries?.GetValueOrDefault(operation) is { } prior)
            return prior.Request.RequireSelective && prior.Request.Reason == reason &&
                ActivityRetryToken(actor, prior.Request.Source, prior.Request.Incident) == mark
                ? Results.Accepted()
                : Results.Conflict(new { status = "ActivityRetryOperationConflict" });
        if (checkpoint is not { Status: ActorStatus.Running, Parked: false } ||
            ReadActivityRetries(actor, checkpoint.State).SingleOrDefault(item => item.Token == mark) is not { } selected)
            return Results.Conflict(new { status = "StaleActivityRetrySelection" });

        var binding = foundation.Tenant;
        var ingress = await operators.Open((scope, target, kind) =>
            scope.Tenant == binding.Tenant && target == actor && kind == NativeRetry.Kind, token);
        var request = new NativeRetry(operation, selected.ActivityExecutionId, selected.IncidentId, reason) { RequireSelective = true };
        var admission = await ingress.SendAsync(binding, new Target.Ref(actor), Guid.NewGuid().ToString("N"), NativeRetry.Kind,
            JsonSerializer.Serialize(request), cancellationToken: token);
        if (admission.Reason is RefusalReason.RateLimited or RefusalReason.NodeBusy or RefusalReason.InboxFull)
        {
            if (admission.RetryAfter is { } retry)
                context.Response.Headers.RetryAfter = Math.Max(1, Math.Ceiling(retry.TotalSeconds)).ToString(CultureInfo.InvariantCulture);
            return Results.StatusCode(admission.Reason == RefusalReason.RateLimited
                ? StatusCodes.Status429TooManyRequests
                : StatusCodes.Status503ServiceUnavailable);
        }
        if (admission.Outcome == AdmissionOutcome.Refused)
            return Results.Conflict(new { status = "ActivityRetryAdmissionRefused" });

        // A delivery admission alone does not establish that the actor accepted the selected incident.
        while (true)
        {
            checkpoint = await ReadNativeCheckpointAsync(header, token);
            if (checkpoint?.State.Retries?.GetValueOrDefault(operation) is { } recorded)
                return recorded.Request == request
                    ? Results.Accepted()
                    : Results.Conflict(new { status = "ActivityRetryOperationConflict" });
            if (checkpoint is not { Status: ActorStatus.Running, Parked: false } ||
                checkpoint.State.Frames.GetValueOrDefault(request.Source)?.Intervention?.Id != request.Incident)
                return Results.Conflict(new { status = "StaleActivityRetrySelection" });
            await Task.Delay(TimeSpan.FromMilliseconds(100), _clock, token);
        }
    }

    private sealed record NativeCheckpoint(NativeState State, ActorStatus Status, bool Parked);

    private async Task<NativeCheckpoint?> ReadNativeCheckpointAsync(ActorHeader header, CancellationToken token) =>
        Kernel.WorkflowActor.WorkflowActor.DescribeRun(header)?.Model == NativeExecutionModel.ModelKey &&
        await foundation.ReadCommittedStateAsync(header.Ref, token) is { State: { } state } checkpoint &&
        JsonSerializer.Deserialize<NativeState>(state) is { } native
            ? new NativeCheckpoint(native, checkpoint.Status, checkpoint.Parked)
            : null;

    private async Task<IReadOnlyList<ActivityRetry>> ReadActivityRetriesAsync(KernelRunReader.Run run, CancellationToken token)
    {
        var header = run.View.Header;
        if (header.Status != ActorStatus.Running ||
            await ReadNativeCheckpointAsync(header, token) is not { Status: ActorStatus.Running, Parked: false } checkpoint)
            return [];

        var retries = ReadActivityRetries(header.Ref, checkpoint.State);
        if (retries.Length == 0 || iterationPaths is null || !checkpoint.State.InterventionEnabled)
            return retries;

        // The checkpoint read does not carry its material identity. Migration refuses an intervention-enabled
        // checkpoint, so a matching header after this read rules out a material change between authorization and inspection.
        try
        {
            var current = await foundation.GetAsync(header.Ref, token);
            return current.Run is { View: { Header.Status: ActorStatus.Running, Park: null } view } &&
                view.Header.TypeData == header.TypeData
                ? iterationPaths.Project(run, checkpoint.State, retries)
                : retries;
        }
        catch (Exception error) when (error is TimeoutException or System.Data.Common.DbException { IsTransient: true })
        {
            token.ThrowIfCancellationRequested();
            return retries;
        }
    }

    private static ActivityRetry[] ReadActivityRetries(ActorRef actor, NativeState state) =>
        [.. state.Frames.Values.Where(frame => frame.SelectiveRetry && frame.Intervention is not null)
            .OrderBy(frame => frame.Id.Length).ThenBy(frame => frame.Id, StringComparer.Ordinal)
            .Select(frame => new ActivityRetry(frame.Node, frame.Id, frame.Intervention!.Id,
                ActivityRetryToken(actor, frame.Id, frame.Intervention.Id)))];

    private static string ActivityRetryToken(ActorRef actor, string frameId, string incidentId) =>
        Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new[] { actor.Id, frameId, incidentId })));

    private async Task<KernelRunReader.Run?> ReadAuthorizedAsync(string workflowExecutionId, HttpContext context, CancellationToken token)
    {
        if (KernelRunOperatorCaller.Read(context.User, principals) is not { } caller || !caller.Matches(foundation.Tenant) ||
            await runs.GetAsync(workflowExecutionId, token) is not { IsolatedReads: null } run) return null;
        var permission = new PermissionEvaluationContext(caller.Principal, WorkflowRuntimePermissions.WorkflowRuntimeManage, caller.Tenant, run.State);
        return (await authorization.AuthorizeAsync(permission, token)).Succeeded ? run : null;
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
