using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Elsa.Api.AspNetCore;
using Elsa.Api.Capabilities.Contracts;
using Elsa.Api.Capabilities.Models;
using Elsa.Foundation.Identity.Authorization;
using Elsa.Foundation.Identity.Core.Authorization;
using Elsa.Primitives.Exceptions;
using Elsa.Serialization.Core;
using Elsa.Workflows.Runtime.Api.Authorization;
using Elsa.Workflows.Runtime.Api.Runs;
using Elsa.Workflows.Runtime.Core.Exceptions;
using Elsa.Workflows.Engine.Serving;
using Elsa.Actors.Core;
using Elsa.Workflows.Engine.Core;
using Elsa.Workflows.Engine.Model;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Elsa.Workflows.Runtime.Api;

internal sealed class EngineParkRecovery(EngineRunReader runs, EngineRuns foundation, EngineOperatorIngress operators,
    NormalizedPrincipalValidator principals, IPermissionAuthorizationService authorization, WorkflowRunOperationAudit audit, TimeProvider clock,
    EngineRecoveryIterationPaths? iterationPaths = null)
{
    internal const string Route = "runtime/workflows/instances/{workflowExecutionId}/recovery";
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

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public bool CanResume { get; init; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public IReadOnlyList<ActivityRetry>? ActivityRetries { get; init; }
    }

    internal static void Map(IEndpointRouteBuilder routes)
    {
        routes.MapGet(Route, static (string workflowExecutionId, HttpContext context) =>
                WithRecoveryAsync(context, (recovery, token) => recovery.ReadAsync(workflowExecutionId, context, token)))
            .WithOwner(WorkflowsRuntimeApiFeature.FeatureName)
            .WithAuthoringModel(EndpointAuthoringModels.MinimalApi)
            .RequirePermission(WorkflowRuntimePermissions.WorkflowRuntimeManage)
            .WithName("ReadWorkflowRunRecovery")
            .Produces<RecoveryView>();
        routes.MapPost(Route, static (string workflowExecutionId, Selection selection, HttpContext context) =>
                WithRecoveryAsync(context, (recovery, token) => recovery.RecoverAsync(workflowExecutionId, selection, context, token)))
            .WithOwner(WorkflowsRuntimeApiFeature.FeatureName)
            .WithAuthoringModel(EndpointAuthoringModels.MinimalApi)
            .RequirePermission(WorkflowRuntimePermissions.WorkflowRuntimeManage)
            .WithName("RecoverWorkflowRun")
            .Produces(StatusCodes.Status202Accepted);
    }

    private static async Task<IResult> WithRecoveryAsync(HttpContext context,
        Func<EngineParkRecovery, CancellationToken, Task<IResult>> action)
    {
        context.Response.Headers.CacheControl = "no-store";
        if (context.RequestServices.GetService<EngineParkRecovery>() is not { } recovery) return Results.NotFound();
        return await EngineRequestBudget.RunAsync(context, recovery._clock, token => action(recovery, token));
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
                CanRetry = await CanRecoverAsync(operators, foundation.Tenant, view.Header.Ref, selection, RecoverMode.Retry, token),
                CanResume = await CanRecoverAsync(operators, foundation.Tenant, view.Header.Ref, selection, RecoverMode.Resume, token)
            }
            : new RecoveryView("Unavailable", at));
    }

    internal static ValueTask<bool> CanRecoverAsync(EngineOperatorIngress ingress, BoundScope scope, ActorRef actor,
        string selection, RecoverMode mode, CancellationToken token) =>
        ingress.CanRecover?.Invoke(scope, actor, selection, mode, token) ?? ValueTask.FromResult(false);

    private async Task<IResult> RecoverAsync(string workflowExecutionId, Selection selection, HttpContext context, CancellationToken token)
    {
        if (await ReadAuthorizedAsync(workflowExecutionId, context, token) is not { } run) return Results.NotFound();
        var view = run.View;
        if (selection.Mode is null && selection.RetryToken is null &&
            (selection.OperationId is not null || selection.Reason is not null ||
             view.Header.Status == ActorStatus.Running && view.Park is null))
            return await RetryActivityAsync(run, selection, context, token);
        if (view is not { Header.Status: ActorStatus.Faulted, Park: { OpenResolution: null }, Selection: not null } ||
            selection.ParkCommand(view.Header.Ref) is not { } command) return Results.Conflict();
        if (!await CanRecoverAsync(operators, foundation.Tenant, view.Header.Ref, command.Selection!, command.Mode, token)) return Results.Conflict();

        var binding = foundation.Tenant;
        var actor = view.Header.Ref;
        var ingress = await operators.Open((scope, target, operation) =>
            scope.Tenant == binding.Tenant && target == actor && operation == Kinds.Recover, token);
        // Each submission checks the presented mark. An earlier command's receipt cannot acknowledge a new Park.
        var admission = await ingress.SendAsync(binding, new Target.Ref(actor), Guid.NewGuid().ToString("N"), Kinds.Recover,
            JsonSerializer.Serialize(command), cancellationToken: token);
        if (admission.Outcome is AdmissionOutcome.Accepted or AdmissionOutcome.Duplicate) return Results.Accepted();
        if (IsBusy(admission))
        {
            if (admission.RetryAfter is { } retry)
                context.Response.Headers.RetryAfter = Math.Max(1, Math.Ceiling(retry.TotalSeconds)).ToString(CultureInfo.InvariantCulture);
            return Results.StatusCode(admission.Reason == RefusalReason.RateLimited
                ? StatusCodes.Status429TooManyRequests
                : StatusCodes.Status503ServiceUnavailable);
        }
        return Results.Conflict();
    }

    private async Task<IResult> RetryActivityAsync(EngineRunReader.Run run, Selection selection, HttpContext context, CancellationToken token)
    {
        if (selection.Token is not { Length: 64 } mark || selection.OperationId is not { Length: > 0 and <= 128 } operation ||
            selection.Reason is not { Length: > 0 and <= 1024 } reason)
            return Results.Conflict(new { status = "InvalidActivityRetrySelection" });
        var header = run.View.Header;
        var actor = header.Ref;
        var checkpoint = await ReadNativeCheckpointAsync(header, token);
        if (checkpoint?.State.Retries?.GetValueOrDefault(operation) is { } prior)
            return prior.Request.Reason == reason &&
                ActivityRetryToken(actor, prior.Request.Source, prior.Request.Incident) == mark
                ? Results.Accepted()
                : Results.Conflict(new { status = "ActivityRetryOperationConflict" });
        if (checkpoint is not { Status: ActorStatus.Running, Parked: false } ||
            ReadActivityRetries(actor, checkpoint.State).SingleOrDefault(item => item.Token == mark) is not { } selected)
            return Results.Conflict(new { status = "StaleActivityRetrySelection" });

        var request = new NativeRetry(operation, selected.ActivityExecutionId, selected.IncidentId, reason);
        var admission = await SendRetryAsync(await OpenRetriesAsync(token), run, request, operation, token);
        if (IsBusy(admission))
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

    internal Task<IIngress> OpenRetriesAsync(CancellationToken token) =>
        operators.Open((scope, _, kind) => scope.Tenant == foundation.Tenant.Tenant && kind == NativeRetry.Kind, token);

    /// <summary>Whether the host turned the message down for the moment, so that the same one can be sent again.</summary>
    internal static bool IsBusy(Admission admission) =>
        admission.Reason is RefusalReason.RateLimited or RefusalReason.NodeBusy or RefusalReason.InboxFull;

    /// <summary>Asks the run to retry one held activity. The run may do so from here on, also when the caller doesn't wait for it.</summary>
    /// <param name="operationId">The id that the caller gave the request, for the audit.</param>
    internal async Task<Admission> SendRetryAsync(IIngress ingress, EngineRunReader.Run run, NativeRetry request, string operationId,
        CancellationToken token)
    {
        var actor = run.View.Header.Ref;
        // Once sent, a retry is seen through to its audit event, also when the caller leaves or the time is over.
        token.ThrowIfCancellationRequested();
        // Every repeat of this retry has the same message id, so only the first is admitted.
        var id = JsonHashInput.Hash(new[] { ActivityRetryToken(actor, request.Source, request.Incident), request.Id });
        var admission = await ingress.SendAsync(foundation.Tenant, new Target.Ref(actor), id, NativeRetry.Kind,
            JsonSerializer.Serialize(request), cancellationToken: CancellationToken.None);
        if (admission.Outcome == AdmissionOutcome.Accepted)
            await audit.ActivityRetryAcceptedAsync(run.State, request.Source, operationId);
        return admission;
    }

    internal sealed record NativeCheckpoint(NativeState State, ActorStatus Status, bool Parked);

    internal async Task<NativeCheckpoint?> ReadNativeCheckpointAsync(ActorHeader header, CancellationToken token) =>
        Elsa.Workflows.Engine.Model.WorkflowActors.WorkflowActor.DescribeRun(header)?.Model == NativeExecutionModel.ModelKey &&
        await foundation.ReadCommittedStateAsync(header.Ref, token) is { State: { } state } checkpoint &&
        JsonSerializer.Deserialize<NativeState>(state) is { } native
            ? new NativeCheckpoint(native, checkpoint.Status, checkpoint.Parked)
            : null;

    private async Task<IReadOnlyList<ActivityRetry>> ReadActivityRetriesAsync(EngineRunReader.Run run, CancellationToken token)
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
        catch (Exception error) when (DatabaseFailures.IsTemporary(error))
        {
            token.ThrowIfCancellationRequested();
            return retries;
        }
    }

    private static ActivityRetry[] ReadActivityRetries(ActorRef actor, NativeState state) =>
        [.. HeldFrames(state).Select(frame => new ActivityRetry(frame.Node, frame.Id, frame.Intervention!.Id,
                ActivityRetryToken(actor, frame.Id, frame.Intervention.Id)))];

    /// <summary>The failed activities that wait for a retry, oldest first.</summary>
    internal static IEnumerable<Frame> HeldFrames(NativeState state) =>
        state.Frames.Values.Where(frame => frame.SelectiveRetry && frame.Intervention is not null)
            .OrderBy(frame => frame.Id.Length).ThenBy(frame => frame.Id, StringComparer.Ordinal);

    private static string ActivityRetryToken(ActorRef actor, string frameId, string incidentId) =>
        JsonHashInput.Hash(new[] { actor.Id, frameId, incidentId });

    /// <summary>The run, when the caller may manage it. A test run is never found here.</summary>
    internal async Task<EngineRunReader.Run?> ReadAuthorizedAsync(string workflowExecutionId, HttpContext context, CancellationToken token)
    {
        if (EngineRunOperatorCaller.Read(context.User, principals) is not { } caller || !caller.Matches(foundation.Tenant) ||
            await runs.GetAsync(workflowExecutionId, token) is not { IsolatedReads: null } run) return null;
        var permission = new PermissionEvaluationContext(caller.Principal, WorkflowRuntimePermissions.WorkflowRuntimeManage, caller.Tenant, run.State);
        return (await authorization.AuthorizeAsync(permission, token)).Succeeded ? run : null;
    }
}

internal sealed class EngineParkRecoveryCapabilitySource : IApiCapabilitySource
{
    public ValueTask<IReadOnlyCollection<ApiCapabilityDeclaration>> GetCapabilitiesAsync(CancellationToken cancellationToken = default) =>
        ValueTask.FromResult<IReadOnlyCollection<ApiCapabilityDeclaration>>([
            new(WorkflowsRuntimeApiFeature.CapabilityId, 1,
                [new("workflow-instance-recovery", EngineParkRecovery.Route, templated: true), new("workflow-instances-retry", EngineRunsRetry.Route)],
                $"{WorkflowsRuntimeApiFeature.FeatureName}.Recovery")]);
}
