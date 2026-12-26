using Elsa.Api.AspNetCore;
using Elsa.AI.Api.Authorization;
using Elsa.AI.Core;
using Elsa.AI.Core.Audit;
using Elsa.AI.Core.Capabilities;
using Elsa.AI.Core.Context;
using Elsa.AI.Core.Contributions;
using Elsa.AI.Core.Feedback;
using Elsa.AI.Core.Policy;
using Elsa.AI.Core.Proposals;
using Elsa.AI.Core.Providers;
using Elsa.AI.Core.Sessions;
using Elsa.AI.Core.Tools;
using Elsa.AI.Core.Turns;
using MinimalEndpoints;
using Elsa.Foundation.Identity.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using System.Text.Json;

namespace Elsa.AI.Api;

/// <summary>Maps the provider-agnostic Assistant REST and SSE surface using ordinary ASP.NET Core endpoints.</summary>
public static class AssistantApi
{
    private const string OwnerId = "Elsa.AI.Api";
    private const string RoutePrefix = "/_elsa/assistant";

    public static void MapAssistantApi(IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);

        // The assistant operations keep their own reads, writes, failure-carrying response envelopes,
        // and the SSE stream, so every operation stays on the group's raw seam; the group supplies
        // the shared metadata the mapper used to inline per endpoint.
        var api = endpoints.MapEndpointGroup(OwnerId, AssistantJsonContext.WireContext, jsonContentType: "application/json");

        Map(api, "GET", $"{RoutePrefix}/bootstrap", "Bootstrap", AssistantPermissionKeys.Use,
            null, typeof(AssistantApiResponse<AssistantBootstrapResponse>), HandleBootstrapAsync);
        Map(api, "POST", $"{RoutePrefix}/sessions", "CreateSession", AssistantPermissionKeys.Use,
            typeof(AssistantCreateSessionRequest), typeof(AssistantApiResponse<AssistantCreateSessionResponse>), HandleCreateSessionAsync);
        Map(api, "GET", $"{RoutePrefix}/sessions", "ListSessions", AssistantPermissionKeys.Use,
            typeof(AssistantSessionListQueryRequest), typeof(AssistantApiResponse<AssistantSessionListResponse>), HandleListSessionsAsync);
        Map(api, "GET", $"{RoutePrefix}/sessions/{{sessionId}}", "GetSession", AssistantPermissionKeys.Use,
            typeof(AssistantSessionRouteRequest), typeof(AssistantApiResponse<AssistantSessionDetailsResponse>), HandleGetSessionAsync);
        Map(api, "PUT", $"{RoutePrefix}/sessions/{{sessionId}}/autonomy", "ChangeAutonomy", AssistantPermissionKeys.Use,
            typeof(AssistantSessionAutonomyRequest), typeof(AssistantApiResponse<AssistantSessionPolicyResponse>), HandleChangeAutonomyAsync);
        Map(api, "POST", $"{RoutePrefix}/sessions/{{sessionId}}/messages", "PostMessage", AssistantPermissionKeys.Use,
            typeof(AssistantMessageRequest), typeof(AssistantApiResponse<AssistantMessageAcceptedResponse>), HandlePostMessageAsync);
        Map(api, "POST", $"{RoutePrefix}/sessions/{{sessionId}}/messages/{{messageId}}/withdraw", "WithdrawMessage", AssistantPermissionKeys.Use,
            typeof(AssistantSessionRouteRequest), typeof(AssistantApiResponse<AssistantMessageViewModelResponse>), HandleWithdrawMessageAsync);
        Map(api, "GET", $"{RoutePrefix}/sessions/{{sessionId}}/proposals", "ListSessionProposals", AssistantPermissionKeys.Use,
            typeof(AssistantSessionRouteRequest), typeof(AssistantApiResponse<IReadOnlyCollection<AssistantActionProposal>>), HandleListProposalsAsync);
        Map(api, "POST", $"{RoutePrefix}/sessions/{{sessionId}}/turns/{{turnId}}/cancel", "CancelTurn", AssistantPermissionKeys.Use,
            typeof(AssistantTurnCancelRequest), typeof(AssistantApiResponse<AssistantTurnCancelResponse>), HandleCancelTurnAsync);
        Map(api, "GET", $"{RoutePrefix}/sessions/{{sessionId}}/stream", "StreamSession", AssistantPermissionKeys.Use,
            typeof(AssistantSessionRouteRequest), null, HandleStreamSessionAsync, successStatus: StatusCodes.Status204NoContent);
        Map(api, "POST", $"{RoutePrefix}/feedback", "Feedback", AssistantPermissionKeys.Use,
            typeof(AssistantFeedbackApiRequest), typeof(AssistantApiResponse<AssistantFeedback>), HandleFeedbackAsync);
        Map(api, "POST", $"{RoutePrefix}/proposals/{{proposalId}}/approve", "ApproveProposal", AssistantPermissionKeys.Proposals,
            typeof(AssistantProposalDecisionRequest), typeof(AssistantApiResponse<AssistantActionProposal>), HandleApproveProposalAsync);
        Map(api, "POST", $"{RoutePrefix}/proposals/{{proposalId}}/deny", "DenyProposal", AssistantPermissionKeys.Proposals,
            typeof(AssistantProposalDecisionRequest), typeof(AssistantApiResponse<AssistantActionProposal>), HandleDenyProposalAsync);
        Map(api, "POST", $"{RoutePrefix}/proposals/{{proposalId}}/execute", "ExecuteProposal", AssistantPermissionKeys.Proposals,
            typeof(AssistantProposalDecisionRequest), typeof(AssistantApiResponse<AssistantProposalExecutionResult>), HandleExecuteProposalAsync);
        Map(api, "POST", $"{RoutePrefix}/sessions/{{sessionId}}/client-invocations/{{invocationId}}/acknowledgements", "AcknowledgeClientInvocation", AssistantPermissionKeys.Proposals,
            typeof(AssistantClientAcknowledgement), typeof(AssistantApiResponse<AssistantProposalExecutionResult>), HandleClientAcknowledgementAsync);
        Map(api, "POST", $"{RoutePrefix}/sessions/{{sessionId}}/client-invocations/{{invocationId}}/resolution", "ResolveClientInvocation", AssistantPermissionKeys.Proposals,
            typeof(AssistantClientInvocationResolutionRequest), typeof(AssistantApiResponse<AssistantActionProposal>), HandleClientResolutionAsync);
        Map(api, "GET", $"{RoutePrefix}/audit", "Audit", AssistantPermissionKeys.Audit,
            typeof(AssistantAuditQueryRequest), typeof(AssistantApiResponse<IReadOnlyCollection<AssistantAuditEvent>>), HandleAuditAsync);
    }

    private static void Map(
        EndpointGroup api,
        string method,
        string pattern,
        string operation,
        string permission,
        Type? requestType,
        Type? responseType,
        Func<HttpContext, Task> dispatch,
        int successStatus = StatusCodes.Status200OK)
    {
        var builder = api.MapUnboundOperation(method, pattern, operation, responseType, successStatus, null, context => DispatchAsync(context, dispatch))
            .RequirePermission(permission);
        if (requestType is not null)
        {
            // The published documents accept any media type on the route- and query-bound reads,
            // exactly as the hand-written mapper declared them.
            builder.WithMetadata(new AcceptsMetadata(
                requestType == typeof(AssistantSessionRouteRequest) || requestType == typeof(AssistantAuditQueryRequest) || requestType == typeof(AssistantSessionListQueryRequest)
                    ? ["*/*", "application/json"]
                    : ["application/json"], requestType, false));
        }
    }

    /// <summary>
    /// Any route on a session another process owns answers 409 assistant.session.owned_elsewhere with a retry hint; a session
    /// this process lost during the call answers 409 assistant.session.ownership_lost; a session whose recorded state is
    /// unreadable or fails verification answers 409 assistant.session.unavailable_state with its reason. Nothing was applied in
    /// any case. Session authorization runs on the plain owner columns first, so only the owner reaches these outcomes.
    /// </summary>
    private static async Task DispatchAsync(HttpContext context, Func<HttpContext, Task> dispatch)
    {
        try { await dispatch(context); }
        catch (Exception failure) when (AssistantSessionOwnershipException.Find(failure) is { } ownership && !context.Response.HasStarted)
        {
            if (RetryAfterSeconds(context, ownership) is { } seconds)
                context.Response.Headers.RetryAfter = seconds.ToString(System.Globalization.CultureInfo.InvariantCulture);
            await WriteAsync(context, AssistantApiResponse<AssistantSessionPolicyResponse>.Failure(OwnershipError(ownership)),
                AssistantJsonContext.WireContext.AssistantApiResponseAssistantSessionPolicyResponse, StatusCodes.Status409Conflict);
        }
        catch (Exception failure) when (AssistantSessionUnavailableException.Find(failure) is { } unavailable && !context.Response.HasStarted)
        {
            await WriteAsync(context, AssistantApiResponse<AssistantSessionPolicyResponse>.Failure(UnavailableError(unavailable)),
                AssistantJsonContext.WireContext.AssistantApiResponseAssistantSessionPolicyResponse, StatusCodes.Status409Conflict);
        }
    }

    private static AssistantError OwnershipError(AssistantSessionOwnershipException ownership) => new(ownership.Code, ownership.Message, StatusCodes.Status409Conflict);

    private static AssistantError UnavailableError(AssistantSessionUnavailableException unavailable)
        => new(AssistantSessionUnavailableException.Code, unavailable.Message, StatusCodes.Status409Conflict);

    private static long? RetryAfterSeconds(HttpContext context, AssistantSessionOwnershipException ownership)
    {
        if (ownership.RetryAt is not { } retryAt) return null;
        var now = (context.RequestServices.GetService<TimeProvider>() ?? TimeProvider.System).GetUtcNow();
        return Math.Max(1, (long)Math.Ceiling((retryAt - now).TotalSeconds));
    }

    private static async Task HandleBootstrapAsync(HttpContext context)
    {
        var providers = context.RequestServices.GetRequiredService<IAssistantProviderRegistry>();
        var capabilities = context.RequestServices.GetRequiredService<IAssistantCapabilityCatalog>();
        var evaluator = context.RequestServices.GetRequiredService<IAssistantPolicyEvaluator>();
        var diagnostics = providers.Active is null ? null : await providers.Active.GetDiagnosticsAsync(context.RequestAborted);
        var availability = await evaluator.EvaluateAvailabilityAsync(AssistantPolicy.Default, context.RequestAborted);
        var listed = (await capabilities.ListAsync(context.RequestAborted)).ToList();
        var enabled = availability.Allowed && diagnostics?.IsAvailable == true;
        var modes = enabled ? BuildModes(listed) : [];
        var response = new AssistantBootstrapResponse(
            enabled,
            diagnostics?.IsAvailable == true ? "available" : "unavailable",
            modes,
            listed.Select(x => x.ToResponse()).ToList(),
            diagnostics?.ToResponse(),
            new(AssistantPolicy.Default.ContextVisibility,
                AssistantPolicy.Default.AutonomyMode.ToContractString(),
                AssistantPolicy.Default.MaxAutonomyMode.ToContractString(),
                AssistantPolicy.Default.AllowedAutonomyModes.Select(x => x.ToContractString()).ToList(),
                AssistantPolicy.Default.RetentionLabel))
        {
            Recovery = DescribeRecovery(context)
        };
        await WriteAsync(context, AssistantApiResponse<AssistantBootstrapResponse>.Success(response), AssistantJsonContext.WireContext.AssistantApiResponseAssistantBootstrapResponse);
    }

    /// <summary>
    /// The composition's durable-recovery support. A composition whose lifecycle services cannot be resolved reports
    /// unsupported, as the activation report does, so bootstrap still answers with its diagnostics.
    /// </summary>
    private static string DescribeRecovery(HttpContext context)
    {
        try { return context.RequestServices.GetService<IAssistantRecoverySupport>()?.Describe() ?? AssistantRecoveryModes.Unsupported; }
        catch (Exception failure) when (failure is not OperationCanceledException)
        {
            context.RequestServices.GetService<ILoggerFactory>()?.CreateLogger(OwnerId)
                .LogDebug("Durable assistant recovery support could not be evaluated ({FailureType}).", failure.GetType().Name);
            return AssistantRecoveryModes.Unsupported;
        }
    }

    private static async Task HandleCreateSessionAsync(HttpContext context)
    {
        var request = await ReadAsync(context, AssistantJsonContext.WireContext.AssistantCreateSessionRequest);
        if (request is null)
            return;
        if (request.Workspace is { Length: > AssistantSessionCreateRequest.MaxWorkspaceLength } || request.ContinuedFrom is { Length: > AssistantSessionCreateRequest.MaxContinuedFromLength })
        {
            await WriteAsync(context, AssistantApiResponse<AssistantCreateSessionResponse>.Failure(new("assistant.session.invalid_request",
                $"A workspace is at most {AssistantSessionCreateRequest.MaxWorkspaceLength} characters and a continued session identity at most {AssistantSessionCreateRequest.MaxContinuedFromLength}.", 400)),
                AssistantJsonContext.WireContext.AssistantApiResponseAssistantCreateSessionResponse, 400);
            return;
        }
        var activeSurface = request.ActiveSurface ?? new AssistantSurfaceRequest();
        var clientContext = request.ClientContext ?? new AssistantClientContextRequest();
        var metadata = request.Metadata ?? new Dictionary<string, string>();
        var actorId = AssistantEndpointActor.Resolve(context.User);
        var tenantId = AssistantEndpointActor.ResolveTenant(context.User);
        if (actorId is null || tenantId is null)
        {
            await WriteAsync(context, AssistantApiResponse<AssistantCreateSessionResponse>.Failure(new("assistant.actor.unresolved", "The current principal does not carry a resolvable actor or tenant identity.", 403)), AssistantJsonContext.WireContext.AssistantApiResponseAssistantCreateSessionResponse, 403);
            return;
        }

        var providers = context.RequestServices.GetRequiredService<IAssistantProviderRegistry>();
        if (providers.Active is null)
        {
            await WriteAsync(context, AssistantApiResponse<AssistantCreateSessionResponse>.Failure(new("assistant.provider.not_found", "No assistant harness is enabled.", 404)), AssistantJsonContext.WireContext.AssistantApiResponseAssistantCreateSessionResponse, 404);
            return;
        }
        var diagnostics = await providers.Active.GetDiagnosticsAsync(context.RequestAborted);
        if (!diagnostics.IsAvailable)
        {
            await WriteAsync(context, AssistantApiResponse<AssistantCreateSessionResponse>.Failure(new("assistant.provider.unavailable", diagnostics.Status, 503)), AssistantJsonContext.WireContext.AssistantApiResponseAssistantCreateSessionResponse, 503);
            return;
        }

        var sessions = context.RequestServices.GetRequiredService<IAssistantSessionService>();
        var conversationId = string.IsNullOrWhiteSpace(request.ConversationId)
            ? string.IsNullOrWhiteSpace(activeSurface.ResourceId) ? activeSurface.Route : activeSurface.ResourceId
            : request.ConversationId;
        var sessionMetadata = new Dictionary<string, string>(metadata, StringComparer.OrdinalIgnoreCase)
        {
            ["route"] = activeSurface.Route,
            ["resourceType"] = activeSurface.ResourceType ?? metadata.GetValueOrDefault("resourceType", string.Empty),
            ["resourceId"] = activeSurface.ResourceId ?? metadata.GetValueOrDefault("resourceId", string.Empty),
            ["studioVersion"] = clientContext.StudioVersion,
            ["sdkVersion"] = clientContext.SdkVersion,
            ["modules"] = string.Join(",", clientContext.ModuleIds)
        };
        var requestedAutonomy = AssistantApiMapping.ParseAutonomyMode(request.AutonomyMode) ?? AssistantPolicy.Default.AutonomyMode;
        var policy = AssistantPolicy.Default with { AutonomyMode = AssistantPolicy.Default.Clamp(requestedAutonomy) };
        const string title = "Studio assistant";
        var mode = metadata.TryGetValue("mode", out var metadataMode) && !string.IsNullOrWhiteSpace(metadataMode)
            ? metadataMode
            : request.Mode;
        var session = await sessions.CreateAsync(new(tenantId, actorId, conversationId, providers.Active.ProviderId, mode, title, policy, sessionMetadata)
        {
            Workspace = string.IsNullOrWhiteSpace(request.Workspace) ? null : request.Workspace,
            ContinuedFrom = string.IsNullOrWhiteSpace(request.ContinuedFrom) ? null : request.ContinuedFrom
        }, context.RequestAborted);
        await providers.Active.CreateSessionAsync(session, context.RequestAborted);
        // Routes and presentation metadata never establish an authoritative resource target.
        IReadOnlyCollection<AssistantContextAttachment> attachments = [];
        var created = new AssistantCreateSessionResponse(session.Id, session.Status.ToContractString(), session.Title, attachments.Select(x => x.ToResponse()).ToList())
        {
            Policy = await ReadPolicyAsync(context, session.Id, actorId, tenantId)
        };
        await WriteAsync(context, AssistantApiResponse<AssistantCreateSessionResponse>.Success(created), AssistantJsonContext.WireContext.AssistantApiResponseAssistantCreateSessionResponse);
    }

    /// <summary>
    /// Preview: the caller's own sessions. The owning store filters by the authenticated actor and tenant before it orders
    /// and limits; the workspace only narrows the result. Nothing in the request can select another owner.
    /// </summary>
    private static async Task HandleListSessionsAsync(HttpContext context)
    {
        var take = ParseTake(context.Request.Query["take"].FirstOrDefault(), out var bindingError);
        if (bindingError is not null)
        {
            await WriteBindingErrorAsync(context, "take", bindingError);
            return;
        }
        var actorId = AssistantEndpointActor.Resolve(context.User);
        var tenantId = AssistantEndpointActor.ResolveTenant(context.User);
        if (string.IsNullOrWhiteSpace(actorId) || string.IsNullOrWhiteSpace(tenantId))
        {
            await WriteSessionListFailureAsync(context, new("assistant.actor.unresolved", "The current principal does not carry a resolvable actor or tenant identity.", 403));
            return;
        }
        var workspace = context.Request.Query["workspace"].FirstOrDefault();
        var query = new AssistantSessionOwnerQuery(actorId, tenantId, string.IsNullOrWhiteSpace(workspace) ? null : workspace,
            Math.Clamp(take ?? AssistantSessionOwnerQuery.DefaultTake, 1, AssistantSessionOwnerQuery.MaxTake), context.Request.Query["before"].FirstOrDefault());
        AssistantSessionListResult result;
        try { result = await context.RequestServices.GetRequiredService<IAssistantSessionService>().ListOwnedAsync(query, context.RequestAborted); }
        catch (ArgumentException) when (query.Before is not null)
        {
            await WriteBindingErrorAsync(context, "before", "The cursor is not one this server issued.");
            return;
        }
        if (!result.Succeeded || result.Page is not { } page)
        {
            await WriteSessionListFailureAsync(context, new("assistant.session.query_unsupported", "The installed assistant session service cannot answer owner-scoped session queries.", 409));
            return;
        }
        await WriteAsync(context, AssistantApiResponse<AssistantSessionListResponse>.Success(new(page.Items.Select(x => x.ToResponse()).ToList(), page.Next)),
            AssistantJsonContext.WireContext.AssistantApiResponseAssistantSessionListResponse);
    }

    private static Task WriteSessionListFailureAsync(HttpContext context, AssistantError error) =>
        WriteAsync(context, AssistantApiResponse<AssistantSessionListResponse>.Failure(error), AssistantJsonContext.WireContext.AssistantApiResponseAssistantSessionListResponse, error.StatusCode);

    private static async Task HandleGetSessionAsync(HttpContext context)
    {
        var sessionId = RouteValue(context, "sessionId");
        var (session, error) = await AssistantSessionAuthorization.AuthorizeAsync(context.RequestServices.GetRequiredService<IAssistantSessionService>(), context.User, sessionId, context.RequestAborted);
        if (error is not null)
        {
            await WriteAsync(context, AssistantApiResponse<AssistantSessionDetailsResponse>.Failure(error), AssistantJsonContext.WireContext.AssistantApiResponseAssistantSessionDetailsResponse, error.StatusCode);
            return;
        }
        var sessions = context.RequestServices.GetRequiredService<IAssistantSessionService>();
        var data = new AssistantSessionDetailsResponse(session!.Id, session.Status.ToContractString(), session.Title,
            (await sessions.ListContextAsync(sessionId, context.RequestAborted)).Select(x => x.ToResponse()).ToList(),
            (await sessions.ListMessagesAsync(sessionId, context.RequestAborted))
                .Where(x => x.Role != AssistantMessageRole.Assistant || x.Content.Length > 0 || x.DisclosureHistory is null)
                .Select(x => x.ToViewModel()).ToList())
        {
            // Authorization above proved these resolve to the session owner.
            Policy = await ReadPolicyAsync(context, session.Id, AssistantEndpointActor.Resolve(context.User)!, AssistantEndpointActor.ResolveTenant(context.User)!),
            LimitReached = session.LimitReached
        };
        await WriteAsync(context, AssistantApiResponse<AssistantSessionDetailsResponse>.Success(data), AssistantJsonContext.WireContext.AssistantApiResponseAssistantSessionDetailsResponse);
    }

    /// <summary>
    /// Preview: an autonomy-only conditional change through the session policy owner.
    /// The owner is the authenticated actor and tenant; nothing in the request can select it.
    /// </summary>
    private static async Task HandleChangeAutonomyAsync(HttpContext context)
    {
        if (!context.Request.HasJsonContentType())
        {
            context.Response.StatusCode = StatusCodes.Status415UnsupportedMediaType;
            return;
        }
        AssistantSessionAutonomyRequest? request;
        try
        {
            request = await context.Request.ReadFromJsonAsync(AssistantJsonContext.WireContext.AssistantSessionAutonomyRequest, context.RequestAborted);
        }
        catch (NotSupportedException)
        {
            context.Response.StatusCode = StatusCodes.Status415UnsupportedMediaType;
            return;
        }
        catch (JsonException)
        {
            request = null;
        }
        var requestedMode = AssistantApiMapping.ParseAutonomyMode(request?.AutonomyMode);
        if (request?.ExpectedRevision is not { } expectedRevision || requestedMode is not { } mode)
        {
            await WritePolicyFailureAsync(context, new(AutonomyInvalidCode, "Send a defined autonomy mode (manual, auto-read-only or full-auto) and the last acknowledged policy revision.", 400));
            return;
        }

        var sessionId = RouteValue(context, "sessionId");
        var (session, error) = await AssistantSessionAuthorization.AuthorizeAsync(context.RequestServices.GetRequiredService<IAssistantSessionService>(), context.User, sessionId, context.RequestAborted);
        if (error is not null)
        {
            await WritePolicyFailureAsync(context, error);
            return;
        }
        var policies = context.RequestServices.GetService<IAssistantSessionPolicyService>();
        var result = policies is null
            ? new AssistantSessionPolicyResult(AssistantSessionPolicyOutcome.Unsupported, null)
            : await policies.ChangeAutonomyAsync(new(session!.Id, AssistantEndpointActor.Resolve(context.User)!, AssistantEndpointActor.ResolveTenant(context.User)!,
                mode, expectedRevision), context.RequestAborted);
        if (result is { Outcome: AssistantSessionPolicyOutcome.Succeeded, State: { } state })
        {
            await WriteAsync(context, AssistantApiResponse<AssistantSessionPolicyResponse>.Success(state.ToResponse()), AssistantJsonContext.WireContext.AssistantApiResponseAssistantSessionPolicyResponse);
            return;
        }
        await WritePolicyFailureAsync(context, result.Outcome switch
        {
            AssistantSessionPolicyOutcome.StaleRevision => new("assistant.session.policy_stale", "The session policy changed since the expected revision. Read the session back before retrying.", 409),
            AssistantSessionPolicyOutcome.Busy => new("assistant.session.busy", "Finish or resolve the current work before changing the session autonomy.", 409),
            AssistantSessionPolicyOutcome.SessionClosed => new("assistant.session.closed", "The assistant session is closed or expired.", 409),
            AssistantSessionPolicyOutcome.InvalidMode => new(AutonomyInvalidCode, "The requested autonomy mode is not defined.", 400),
            AssistantSessionPolicyOutcome.NotFound => new("assistant.session.not_found", $"Assistant session '{sessionId}' was not found.", 404),
            _ => new("assistant.session.autonomy_unsupported", "The installed assistant session services cannot change the session autonomy.", 409)
        });
    }

    private const string AutonomyInvalidCode = "assistant.session.autonomy_invalid";

    private static Task WritePolicyFailureAsync(HttpContext context, AssistantError error) =>
        WriteAsync(context, AssistantApiResponse<AssistantSessionPolicyResponse>.Failure(error), AssistantJsonContext.WireContext.AssistantApiResponseAssistantSessionPolicyResponse, error.StatusCode);

    /// <summary>Reads the owner's acknowledged policy; null only when the installed composition cannot read it back.</summary>
    private static async Task<AssistantSessionPolicyResponse?> ReadPolicyAsync(HttpContext context, string sessionId, string actorId, string tenantId)
    {
        var policies = context.RequestServices.GetService<IAssistantSessionPolicyService>();
        if (policies is null)
            return null;
        var result = await policies.GetAsync(sessionId, actorId, tenantId, context.RequestAborted);
        return result is { Outcome: AssistantSessionPolicyOutcome.Succeeded, State: { } state } ? state.ToResponse() : null;
    }

    private static async Task HandlePostMessageAsync(HttpContext context)
    {
        var request = await ReadAsync(context, AssistantJsonContext.WireContext.AssistantMessageRequest);
        if (request is null)
            return;
        var sessionId = RouteValueOrFallback(context, "sessionId", request.SessionId);
        var requestedCapabilitiesInput = request.RequestedCapabilities ?? [];
        var contextAttachmentIds = request.ContextAttachmentIds ?? [];
        var contextAttachments = request.ContextAttachments ?? [];
        var sessions = context.RequestServices.GetRequiredService<IAssistantSessionService>();
        var (session, error) = await AssistantSessionAuthorization.AuthorizeAsync(sessions, context.User, sessionId, context.RequestAborted);
        if (error is not null)
        {
            await WriteAsync(context, AssistantApiResponse<AssistantMessageAcceptedResponse>.Failure(error), AssistantJsonContext.WireContext.AssistantApiResponseAssistantMessageAcceptedResponse, error.StatusCode);
            return;
        }
        sessionId = session!.Id;
        var evaluator = context.RequestServices.GetRequiredService<IAssistantPolicyEvaluator>();
        var fingerprint = Elsa.Serialization.Core.JsonHashInput.Hash(request).ToUpperInvariant();
        if (!string.IsNullOrWhiteSpace(request.RequestId))
        {
            var existing = (await sessions.ListMessagesAsync(sessionId, context.RequestAborted)).FirstOrDefault(x => x.Role == AssistantMessageRole.User && x.RequestId == request.RequestId);
            if (existing is not null)
            {
                if (existing.DeliveryFingerprint != fingerprint)
                {
                    await WriteAsync(context, AssistantApiResponse<AssistantMessageAcceptedResponse>.Failure(new("assistant.message.delivery_conflict", "This prompt delivery identity was reused with different input.", 409)), AssistantJsonContext.WireContext.AssistantApiResponseAssistantMessageAcceptedResponse, 409);
                    return;
                }
                // A failure after accepted insertion can precede context retention. Recovery retains only the
                // original accepted message's own context; the store deduplicates by attachment identity.
                await sessions.AddContextAsync(sessionId, existing.Context, context.RequestAborted);
                await WriteAsync(context, AssistantApiResponse<AssistantMessageAcceptedResponse>.Success(existing.ToAcceptedResponse([new("assistant.message.duplicate", "This delivery was already accepted; it does not authorize another turn.", request.RequestId)])), AssistantJsonContext.WireContext.AssistantApiResponseAssistantMessageAcceptedResponse);
                return;
            }
        }
        if (context.RequestServices.GetRequiredService<IAssistantTurnRegistry>().IsActive(sessionId)
            || await context.RequestServices.GetRequiredService<IAssistantTurnStateStore>().FindAsync(sessionId, context.RequestAborted) is not null)
        {
            await WriteAsync(context, AssistantApiResponse<AssistantMessageAcceptedResponse>.Failure(new("assistant.session.busy", "Finish or resolve the current turn before sending another prompt.", 409)), AssistantJsonContext.WireContext.AssistantApiResponseAssistantMessageAcceptedResponse, 409);
            return;
        }
        var availability = await evaluator.EvaluateAvailabilityAsync(session!.Policy, context.RequestAborted);
        if (!availability.Allowed)
        {
            await WriteDeniedAsync(context, sessionId, availability);
            return;
        }
        var requestedCapabilities = requestedCapabilitiesInput.Count > 0 ? requestedCapabilitiesInput : string.IsNullOrWhiteSpace(request.CapabilityId) ? [] : [request.CapabilityId];
        var installedCapabilities = await context.RequestServices.GetRequiredService<IAssistantCapabilityCatalog>().ListAsync(context.RequestAborted);
        foreach (var capabilityId in requestedCapabilities)
        {
            if (!installedCapabilities.Any(x => x.Id == capabilityId))
            {
                await WriteDeniedAsync(context, sessionId, new(false, [new("assistant.capability.unavailable", "No installed module contributes the requested capability.", capabilityId)]));
                return;
            }
            var decision = await evaluator.EvaluateCapabilityAsync(session.Policy, capabilityId, context.RequestAborted);
            if (!decision.Allowed)
            {
                await WriteDeniedAsync(context, sessionId, decision);
                return;
            }
        }
        var stored = await sessions.ListContextAsync(sessionId, context.RequestAborted);
        var requestedContextIds = contextAttachmentIds.Distinct(StringComparer.Ordinal).ToHashSet(StringComparer.Ordinal);
        var retainedContextIds = stored.Select(attachment => attachment.Id).ToHashSet(StringComparer.Ordinal);
        if (requestedContextIds.Any(id => !retainedContextIds.Contains(id)))
        {
            await WriteAsync(context, AssistantApiResponse<AssistantMessageAcceptedResponse>.Failure(new("assistant.context.required_unavailable",
                "A requested retained context attachment is unavailable. Refresh the current context before retrying.", 409)),
                AssistantJsonContext.WireContext.AssistantApiResponseAssistantMessageAcceptedResponse, 409);
            return;
        }
        var requestedStored = requestedContextIds.Count == 0 ? [] : stored.Where(x => requestedContextIds.Contains(x.Id)).ToList();
        var requestContext = requestedStored.Concat(contextAttachments.Select(x => x.ToDomain())).ToList();
        AssistantResult<AssistantContextContribution> collected;
        var surface = request.ActiveSurface ?? new AssistantSurfaceRequest
        {
            Route = session.Metadata.GetValueOrDefault("route", "/"),
            ResourceType = session.Metadata.GetValueOrDefault("resourceType"),
            ResourceId = session.Metadata.GetValueOrDefault("resourceId")
        };
        var surfaceInputs = new Dictionary<string, string>
        {
            ["route"] = surface.Route,
            ["resourceType"] = surface.ResourceType ?? string.Empty,
            ["resourceId"] = surface.ResourceId ?? string.Empty,
            ["selection"] = JsonSerializer.Serialize(surface.Selection, Elsa.Serialization.Core.JsonBaseline.Options)
        };
        try
        {
            collected = await context.RequestServices.GetRequiredService<IAssistantContextCollector>().CollectAsync(session.Policy,
                new(sessionId, surface.Route, surfaceInputs) { CallerAttachments = requestContext }, context.RequestAborted);
        }
        catch (AssistantContributionException)
        {
            await WriteAsync(context, AssistantApiResponse<AssistantMessageAcceptedResponse>.Failure(new("assistant.context.composition_invalid", "Installed module context contributions conflict or cannot be transported.", 409)), AssistantJsonContext.WireContext.AssistantApiResponseAssistantMessageAcceptedResponse, 409);
            return;
        }
        if (!collected.Succeeded || collected.Value is null)
        {
            await WriteAsync(context, AssistantApiResponse<AssistantMessageAcceptedResponse>.Failure(collected.Error!), AssistantJsonContext.WireContext.AssistantApiResponseAssistantMessageAcceptedResponse, collected.Error!.StatusCode);
            return;
        }
        var contextItems = collected.Value.Attachments;
        var bindings = contextItems.Where(x => x.Client is not null).Select(x => x.Client!).Distinct().ToList();
        var messageRequest = new AssistantMessageCreateRequest(AssistantMessageRole.User, string.IsNullOrWhiteSpace(request.Content) ? request.Message : request.Content,
            AssistantMessageStatus.Pending, requestedCapabilities.FirstOrDefault(), contextItems.Select(x => x.Id).ToList(), contextItems)
        {
            RequestId = request.RequestId,
            Source = request.Source,
            Client = bindings.Count == 1 ? bindings[0] : null,
            PromptMode = request.PromptMode,
            DeliveryFingerprint = fingerprint,
            HasDisclosureProvenance = true,
            // Evaluators and collectors above authorized this delivery under the revision read at authorization.
            ExpectedPolicyRevision = session.PolicyRevision
        };
        AssistantMessage message;
        try { message = await sessions.AddMessageAsync(sessionId, messageRequest, context.RequestAborted); }
        catch (AssistantSessionPolicyChangedException)
        {
            await WriteAsync(context, AssistantApiResponse<AssistantMessageAcceptedResponse>.Failure(new(AssistantSessionPolicyChangedException.Code, "The session policy changed while this prompt was being authorized. Review the current policy and send it again.", 409)), AssistantJsonContext.WireContext.AssistantApiResponseAssistantMessageAcceptedResponse, 409);
            return;
        }
        catch (AssistantContributionException)
        {
            await WriteAsync(context, AssistantApiResponse<AssistantMessageAcceptedResponse>.Failure(new("assistant.message.delivery_conflict", "Another prompt is pending, or this delivery identity conflicts with an accepted prompt.", 409)), AssistantJsonContext.WireContext.AssistantApiResponseAssistantMessageAcceptedResponse, 409);
            return;
        }
        await sessions.AddContextAsync(sessionId, contextItems, context.RequestAborted);
        var warnings = collected.Value.Diagnostics.Select(x => new AssistantViolation(x.Code, x.Message, x.ContributorId)).ToList();
        await WriteAsync(context, AssistantApiResponse<AssistantMessageAcceptedResponse>.Success(message.ToAcceptedResponse(warnings)), AssistantJsonContext.WireContext.AssistantApiResponseAssistantMessageAcceptedResponse);
    }

    /// <summary>Preview: the session's proposals with their statuses, previews and deadlines, for the session's owner only.</summary>
    private static async Task HandleListProposalsAsync(HttpContext context)
    {
        var (session, error) = await AssistantSessionAuthorization.AuthorizeAsync(context.RequestServices.GetRequiredService<IAssistantSessionService>(),
            context.User, RouteValue(context, "sessionId"), context.RequestAborted);
        var result = error is null
            ? await context.RequestServices.GetRequiredService<IAssistantProposalService>().ListAsync(session!.Id, context.RequestAborted)
            : new(null, error);
        await WriteAsync(context, result.Succeeded
                ? AssistantApiResponse<IReadOnlyCollection<AssistantActionProposal>>.Success(result.Value!.ToList())
                : AssistantApiResponse<IReadOnlyCollection<AssistantActionProposal>>.Failure(result.Error!),
            AssistantJsonContext.WireContext.AssistantApiResponseIReadOnlyCollectionAssistantActionProposal, result.Succeeded ? 200 : result.Error!.StatusCode);
    }

    /// <summary>
    /// Preview: withdraws the owner's prompt that never started (Pending to Cancelled, reason <c>withdrawn</c>); refused
    /// with 409 <c>assistant.message.not_pending</c> once it started, or while a turn is registered for the session.
    /// </summary>
    private static async Task HandleWithdrawMessageAsync(HttpContext context)
    {
        var sessions = context.RequestServices.GetRequiredService<IAssistantSessionService>();
        var (session, error) = await AssistantSessionAuthorization.AuthorizeAsync(sessions, context.User, RouteValue(context, "sessionId"), context.RequestAborted);
        var result = error is null ? await sessions.WithdrawMessageAsync(session!.Id, RouteValue(context, "messageId"), context.RequestAborted) : new(null, error);
        await WriteAsync(context, result.Succeeded
                ? AssistantApiResponse<AssistantMessageViewModelResponse>.Success(result.Value!.ToViewModel())
                : AssistantApiResponse<AssistantMessageViewModelResponse>.Failure(result.Error!),
            AssistantJsonContext.WireContext.AssistantApiResponseAssistantMessageViewModelResponse, result.Succeeded ? 200 : result.Error!.StatusCode);
    }

    private static async Task HandleCancelTurnAsync(HttpContext context)
    {
        var request = await ReadAsync(context, AssistantJsonContext.WireContext.AssistantTurnCancelRequest);
        if (request is null)
            return;
        var sessionId = RouteValueOrFallback(context, "sessionId", request.SessionId);
        var (session, error) = await AssistantSessionAuthorization.AuthorizeAsync(context.RequestServices.GetRequiredService<IAssistantSessionService>(), context.User, sessionId, context.RequestAborted);
        if (error is not null)
        {
            await WriteAsync(context, AssistantApiResponse<AssistantTurnCancelResponse>.Failure(error), AssistantJsonContext.WireContext.AssistantApiResponseAssistantTurnCancelResponse, error.StatusCode);
            return;
        }
        var turnId = RouteValueOrFallback(context, "turnId", request.TurnId);
        var cancelled = context.RequestServices.GetRequiredService<IAssistantTurnRegistry>().Cancel(session!.Id, turnId);
        await WriteAsync(context, AssistantApiResponse<AssistantTurnCancelResponse>.Success(new(turnId, cancelled)), AssistantJsonContext.WireContext.AssistantApiResponseAssistantTurnCancelResponse);
    }

    private static async Task HandleStreamSessionAsync(HttpContext context)
    {
        context.Response.ContentType = "text/event-stream";
        context.Response.Headers.CacheControl = "no-cache";
        context.Response.Headers.Connection = "keep-alive";
        context.Response.Headers["X-Accel-Buffering"] = "no";
        var sessionId = RouteValue(context, "sessionId");
        var (_, error) = await AssistantSessionAuthorization.AuthorizeAsync(context.RequestServices.GetRequiredService<IAssistantSessionService>(), context.User, sessionId, context.RequestAborted);
        if (error is not null)
        {
            await WriteEventAsync(context, new(AssistantProviderPrimitives.NewId(), AssistantStreamEventKind.Error, null, null, error, DateTimeOffset.UtcNow));
            return;
        }
        try
        {
            await foreach (var item in context.RequestServices.GetRequiredService<IAssistantStreamingService>().StreamAsync(sessionId, context.RequestAborted))
                await WriteEventAsync(context, item);
        }
        catch (Exception failure) when (AssistantSessionOwnershipException.Find(failure) is { } ownership)
        {
            // Ownership is reported to the session's owner explicitly; the turn's recorded state is unchanged here.
            await WriteEventAsync(context, new(AssistantProviderPrimitives.NewId(), AssistantStreamEventKind.Error, null, null, OwnershipError(ownership), DateTimeOffset.UtcNow));
        }
        catch (Exception failure) when (AssistantSessionUnavailableException.Find(failure) is { } unavailable)
        {
            await WriteEventAsync(context, new(AssistantProviderPrimitives.NewId(), AssistantStreamEventKind.Error, null, null, UnavailableError(unavailable), DateTimeOffset.UtcNow));
        }
        catch (AssistantContributionException failure)
        {
            // The feature exposes its domain cause to this transport caller. Keep the causal
            // exception on the server; the browser receives only the fixed recovery disposition.
            context.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(OwnerId)
                .LogError(failure, "Assistant disclosure {Operation} failed for session {SessionId}.", "stream", sessionId);
            await WriteEventAsync(context, new(AssistantProviderPrimitives.NewId(), AssistantStreamEventKind.Error, null, null,
                new("assistant.history.provenance_unavailable", "Complete disclosure history could not be retained or authorized. Recorded effects remain unchanged; retry when storage and authority are available.", 503), DateTimeOffset.UtcNow));
        }
    }

    private static async Task HandleFeedbackAsync(HttpContext context)
    {
        var request = await ReadAsync(context, AssistantJsonContext.WireContext.AssistantFeedbackApiRequest);
        if (request is null)
            return;
        var (session, error) = await AssistantSessionAuthorization.AuthorizeAsync(context.RequestServices.GetRequiredService<IAssistantSessionService>(), context.User, request.SessionId, context.RequestAborted);
        if (error is not null)
        {
            await WriteAsync(context, AssistantApiResponse<AssistantFeedback>.Failure(error), AssistantJsonContext.WireContext.AssistantApiResponseAssistantFeedback, error.StatusCode);
            return;
        }
        var actorId = AssistantEndpointActor.Resolve(context.User);
        if (actorId is null)
        {
            await WriteAsync(context, AssistantApiResponse<AssistantFeedback>.Failure(new("assistant.actor.unresolved", "The current principal does not carry a resolvable actor identity.", 403)), AssistantJsonContext.WireContext.AssistantApiResponseAssistantFeedback, 403);
            return;
        }
        if (!string.IsNullOrWhiteSpace(request.MessageId) && await context.RequestServices.GetRequiredService<IAssistantSessionService>().FindMessageAsync(request.SessionId, request.MessageId, context.RequestAborted) is null)
        {
            await WriteAsync(context, AssistantApiResponse<AssistantFeedback>.Failure(new("assistant.message.not_found", $"Assistant message '{request.MessageId}' was not found in session '{request.SessionId}'.", 404)), AssistantJsonContext.WireContext.AssistantApiResponseAssistantFeedback, 404);
            return;
        }
        var feedback = new AssistantFeedback(AssistantProviderPrimitives.NewId(), session!.Id, request.MessageId, request.Rating > 0 ? "positive" : "negative", request.Comment, actorId, DateTimeOffset.UtcNow);
        await WriteAsync(context, AssistantApiResponse<AssistantFeedback>.Success(await context.RequestServices.GetRequiredService<IAssistantFeedbackService>().AddAsync(feedback, context.RequestAborted)), AssistantJsonContext.WireContext.AssistantApiResponseAssistantFeedback);
    }

    private static async Task HandleApproveProposalAsync(HttpContext context)
    {
        var request = await ReadAsync(context, AssistantJsonContext.WireContext.AssistantProposalDecisionRequest);
        if (request is null)
            return;
        var proposalId = RouteValueOrFallback(context, "proposalId", request.ProposalId);
        var proposals = context.RequestServices.GetRequiredService<IAssistantProposalService>();
        var sessions = context.RequestServices.GetRequiredService<IAssistantSessionService>();
        var error = await AssistantProposalAuthorization.AuthorizeAsync(proposals, sessions, context.User, proposalId, context.RequestAborted);
        if (error is not null)
        {
            await WriteAsync(context, AssistantApiResponse<AssistantActionProposal>.Failure(error), AssistantJsonContext.WireContext.AssistantApiResponseAssistantActionProposal, error.StatusCode);
            return;
        }
        var actorId = AssistantEndpointActor.Resolve(context.User);
        if (actorId is null)
        {
            await WriteAsync(context, AssistantApiResponse<AssistantActionProposal>.Failure(new("assistant.actor.unresolved", "The current principal does not carry a resolvable actor identity.", 403)), AssistantJsonContext.WireContext.AssistantApiResponseAssistantActionProposal, 403);
            return;
        }
        var result = await proposals.ApproveAsync(proposalId, actorId, request.Revision, request.Comment, context.RequestAborted);
        if (!result.Succeeded && await FindTerminalExecutionFailureAsync(proposals, proposalId, context.RequestAborted) is { } terminalOutcome)
        {
            await WriteAsync(context, new AssistantApiResponse<AssistantProposalExecutionResult>(terminalOutcome, result.Error),
                AssistantJsonContext.WireContext.AssistantApiResponseAssistantProposalExecutionResult, result.Error!.StatusCode);
            return;
        }
        await WriteAsync(context, result.Succeeded ? AssistantApiResponse<AssistantActionProposal>.Success(result.Value!) : AssistantApiResponse<AssistantActionProposal>.Failure(result.Error!), AssistantJsonContext.WireContext.AssistantApiResponseAssistantActionProposal, result.Succeeded ? 200 : result.Error!.StatusCode);
    }

    private static async Task HandleDenyProposalAsync(HttpContext context)
    {
        var request = await ReadAsync(context, AssistantJsonContext.WireContext.AssistantProposalDecisionRequest);
        if (request is null)
            return;
        var proposalId = RouteValueOrFallback(context, "proposalId", request.ProposalId);
        var proposals = context.RequestServices.GetRequiredService<IAssistantProposalService>();
        var error = await AssistantProposalAuthorization.AuthorizeAsync(proposals, context.RequestServices.GetRequiredService<IAssistantSessionService>(), context.User, proposalId, context.RequestAborted);
        if (error is not null)
        {
            await WriteAsync(context, AssistantApiResponse<AssistantActionProposal>.Failure(error), AssistantJsonContext.WireContext.AssistantApiResponseAssistantActionProposal, error.StatusCode);
            return;
        }
        var actorId = AssistantEndpointActor.Resolve(context.User);
        if (actorId is null)
        {
            await WriteAsync(context, AssistantApiResponse<AssistantActionProposal>.Failure(new("assistant.actor.unresolved", "The current principal does not carry a resolvable actor identity.", 403)), AssistantJsonContext.WireContext.AssistantApiResponseAssistantActionProposal, 403);
            return;
        }
        var result = await proposals.DenyAsync(proposalId, actorId, request.Comment ?? request.Reason, context.RequestAborted);
        if (!result.Succeeded && await FindTerminalExecutionFailureAsync(proposals, proposalId, context.RequestAborted) is { } terminalOutcome)
        {
            await WriteAsync(context, new AssistantApiResponse<AssistantProposalExecutionResult>(terminalOutcome, result.Error),
                AssistantJsonContext.WireContext.AssistantApiResponseAssistantProposalExecutionResult, result.Error!.StatusCode);
            return;
        }
        await WriteAsync(context, result.Succeeded ? AssistantApiResponse<AssistantActionProposal>.Success(result.Value!) : AssistantApiResponse<AssistantActionProposal>.Failure(result.Error!), AssistantJsonContext.WireContext.AssistantApiResponseAssistantActionProposal, result.Succeeded ? 200 : result.Error!.StatusCode);
    }

    private static async Task HandleExecuteProposalAsync(HttpContext context)
    {
        var request = await ReadAsync(context, AssistantJsonContext.WireContext.AssistantProposalDecisionRequest);
        if (request is null)
            return;
        var proposalId = RouteValueOrFallback(context, "proposalId", request.ProposalId);
        var proposals = context.RequestServices.GetRequiredService<IAssistantProposalService>();
        var error = await AssistantProposalAuthorization.AuthorizeAsync(proposals, context.RequestServices.GetRequiredService<IAssistantSessionService>(), context.User, proposalId, context.RequestAborted);
        if (error is not null)
        {
            await WriteAsync(context, AssistantApiResponse<AssistantProposalExecutionResult>.Failure(error), AssistantJsonContext.WireContext.AssistantApiResponseAssistantProposalExecutionResult, error.StatusCode);
            return;
        }
        var actorId = AssistantEndpointActor.Resolve(context.User);
        if (actorId is null)
        {
            await WriteAsync(context, AssistantApiResponse<AssistantProposalExecutionResult>.Failure(new("assistant.actor.unresolved", "The current principal does not carry a resolvable actor identity.", 403)), AssistantJsonContext.WireContext.AssistantApiResponseAssistantProposalExecutionResult, 403);
            return;
        }
        var result = await proposals.ExecuteAsync(proposalId, actorId, request.Revision, context.RequestAborted);
        // A refusal recorded as a terminal outcome, such as 409 assistant.proposal.policy_stale or assistant.proposal.expired, keeps
        // its own error code and status and also carries the authoritative non-success outcome.
        var failureData = result.Succeeded ? null : await FindTerminalExecutionFailureAsync(proposals, proposalId, context.RequestAborted);
        var response = result.Succeeded ? AssistantApiResponse<AssistantProposalExecutionResult>.Success(result.Value!)
            : new AssistantApiResponse<AssistantProposalExecutionResult>(failureData, result.Error);
        await WriteAsync(context, response, AssistantJsonContext.WireContext.AssistantApiResponseAssistantProposalExecutionResult,
            result.Succeeded ? result.Value!.ClientInvocation is not null ? 202 : 200 : result.Error!.StatusCode);
    }

    private static async Task<AssistantProposalExecutionResult?> FindTerminalExecutionFailureAsync(
        IAssistantProposalService proposals, string proposalId, CancellationToken cancellationToken)
    {
        var proposal = await proposals.FindAsync(proposalId, cancellationToken);
        if (proposal is null || proposal.Status is not (AssistantActionProposalStatus.Expired or AssistantActionProposalStatus.Failed
            or AssistantActionProposalStatus.Denied or AssistantActionProposalStatus.Cancelled))
            return null;
        var retained = await proposals.FindResultAsync(proposalId, cancellationToken);
        var summary = retained?.Content ?? (proposal.Status switch
        {
            AssistantActionProposalStatus.Expired => "The prepared operation expired before dispatch.",
            AssistantActionProposalStatus.Denied => "The reviewed operation was denied before dispatch.",
            AssistantActionProposalStatus.Cancelled => "The prepared operation was cancelled before dispatch.",
            _ => "The operation ended with a failed outcome."
        });
        return new(proposal.Id, false, proposal.ResourceTarget?.ResourceType ?? proposal.ResourceType ?? "unavailable",
            proposal.ResourceTarget?.ResourceId ?? proposal.ResourceId ?? string.Empty, summary)
        {
            Status = proposal.Status.ToContractString(),
            ToolResult = retained
        };
    }

    private static async Task HandleClientAcknowledgementAsync(HttpContext context)
    {
        var request = await ReadAsync(context, AssistantJsonContext.WireContext.AssistantClientAcknowledgement);
        if (request is null)
            return;
        var sessionId = RouteValue(context, "sessionId");
        var (session, error) = await AssistantSessionAuthorization.AuthorizeAsync(context.RequestServices.GetRequiredService<IAssistantSessionService>(), context.User, sessionId, context.RequestAborted);
        if (error is not null)
        {
            await WriteAsync(context, AssistantApiResponse<AssistantProposalExecutionResult>.Failure(error), AssistantJsonContext.WireContext.AssistantApiResponseAssistantProposalExecutionResult, error.StatusCode);
            return;
        }
        var result = await context.RequestServices.GetRequiredService<IAssistantProposalService>().AcknowledgeAsync(session!.Id,
            RouteValue(context, "invocationId"), session!.ActorId, request, context.RequestAborted);
        await WriteAsync(context, result.Succeeded ? AssistantApiResponse<AssistantProposalExecutionResult>.Success(result.Value!) : AssistantApiResponse<AssistantProposalExecutionResult>.Failure(result.Error!),
            AssistantJsonContext.WireContext.AssistantApiResponseAssistantProposalExecutionResult, result.Succeeded ? 200 : result.Error!.StatusCode);
    }

    /// <summary>
    /// Preview: the owner's statement about an uncertain client operation. It is recorded on the proposal, never as a
    /// receipt, and releases only that operation's claim; repeating the same statement is idempotent.
    /// </summary>
    private static async Task HandleClientResolutionAsync(HttpContext context)
    {
        var request = await ReadAsync(context, AssistantJsonContext.WireContext.AssistantClientInvocationResolutionRequest);
        if (request is null)
            return;
        var (session, error) = await AssistantSessionAuthorization.AuthorizeAsync(context.RequestServices.GetRequiredService<IAssistantSessionService>(),
            context.User, RouteValue(context, "sessionId"), context.RequestAborted);
        AssistantResult<AssistantActionProposal> result;
        if (error is not null)
            result = new(null, error);
        else if (AssistantApiMapping.ParseResolutionClaim(request.Claim) is not { } claim)
            result = AssistantResult<AssistantActionProposal>.Failure("assistant.invocation.resolution_invalid", "Send claim applied, notApplied or unknown.", 400);
        else
            result = await context.RequestServices.GetRequiredService<IAssistantProposalService>().ResolveClientInvocationAsync(session!.Id,
                RouteValue(context, "invocationId"), session.ActorId, claim, context.RequestAborted);
        await WriteAsync(context, result.Succeeded ? AssistantApiResponse<AssistantActionProposal>.Success(result.Value!) : AssistantApiResponse<AssistantActionProposal>.Failure(result.Error!),
            AssistantJsonContext.WireContext.AssistantApiResponseAssistantActionProposal, result.Succeeded ? 200 : result.Error!.StatusCode);
    }

    private static async Task HandleAuditAsync(HttpContext context)
    {
        var sessionId = context.Request.Query["sessionId"].FirstOrDefault();
        var rawTake = context.Request.Query["take"].FirstOrDefault();
        var take = ParseTake(rawTake, out var bindingError);
        if (bindingError is not null)
        {
            await WriteBindingErrorAsync(context, "take", bindingError);
            return;
        }
        if (sessionId is not null)
        {
            var (_, error) = await AssistantSessionAuthorization.AuthorizeAsync(context.RequestServices.GetRequiredService<IAssistantSessionService>(),
                context.User, sessionId, context.RequestAborted);
            if (error is not null)
            {
                await WriteAsync(context, AssistantApiResponse<IReadOnlyCollection<AssistantAuditEvent>>.Failure(error), AssistantJsonContext.WireContext.AssistantApiResponseIReadOnlyCollectionAssistantAuditEvent, error.StatusCode);
                return;
            }
        }
        var actorId = AssistantEndpointActor.Resolve(context.User);
        var tenantId = AssistantEndpointActor.ResolveTenant(context.User);
        if (string.IsNullOrWhiteSpace(actorId) || string.IsNullOrWhiteSpace(tenantId))
        {
            var unresolved = new AssistantError("assistant.actor.unresolved", "The current principal does not carry a resolvable actor or tenant identity.", 403);
            await WriteAsync(context, AssistantApiResponse<IReadOnlyCollection<AssistantAuditEvent>>.Failure(unresolved), AssistantJsonContext.WireContext.AssistantApiResponseIReadOnlyCollectionAssistantAuditEvent, unresolved.StatusCode);
            return;
        }
        // The owning reader filters by ownership and orders before the limit. There is deliberately no
        // global-read or per-event session lookup fallback when the installed reader lacks the query.
        var result = await context.RequestServices.GetRequiredService<IAssistantAuditReader>().ListOwnedAsync(
            new(actorId, tenantId, sessionId, Math.Clamp(take ?? 100, 1, AssistantAuditOwnerQuery.MaxTake)), context.RequestAborted);
        if (!result.Succeeded)
        {
            var unsupported = new AssistantError("assistant.audit.query_unsupported", "The installed assistant audit reader cannot answer owner-scoped audit queries.", 409);
            await WriteAsync(context, AssistantApiResponse<IReadOnlyCollection<AssistantAuditEvent>>.Failure(unsupported), AssistantJsonContext.WireContext.AssistantApiResponseIReadOnlyCollectionAssistantAuditEvent, unsupported.StatusCode);
            return;
        }
        await WriteAsync(context, AssistantApiResponse<IReadOnlyCollection<AssistantAuditEvent>>.Success(result.Events), AssistantJsonContext.WireContext.AssistantApiResponseIReadOnlyCollectionAssistantAuditEvent);
    }

    private static async Task WriteDeniedAsync(HttpContext context, string sessionId, AssistantPolicyDecision decision)
    {
        await context.RequestServices.GetRequiredService<IAssistantAuditSink>().EmitAsync(new(
            AssistantProviderPrimitives.NewId(),
            AssistantAuditEventKind.ContextDenied,
            sessionId,
            null,
            "Assistant request denied by policy.",
            DateTimeOffset.UtcNow,
            decision.Violations.Select((violation, index) => new { Key = $"{index}:{violation.Code}", violation.Message }).ToDictionary(x => x.Key, x => x.Message)),
            context.RequestAborted);
        await WriteAsync(context, AssistantApiResponse<AssistantMessageAcceptedResponse>.Failure(new("assistant.policyDenied", string.Join(" ", decision.Violations.Select(x => x.Message)), 403)), AssistantJsonContext.WireContext.AssistantApiResponseAssistantMessageAcceptedResponse, 403);
    }

    private static async Task<T?> ReadAsync<T>(HttpContext context, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> typeInfo)
    {
        if (string.IsNullOrWhiteSpace(context.Request.ContentType))
        {
            context.Response.StatusCode = StatusCodes.Status415UnsupportedMediaType;
            return default;
        }

        try
        {
            var value = await context.Request.ReadFromJsonAsync(typeInfo, context.RequestAborted);
            return value ?? JsonSerializer.Deserialize("{}", typeInfo);
        }
        catch (NotSupportedException)
        {
            context.Response.StatusCode = StatusCodes.Status415UnsupportedMediaType;
            return default;
        }
        catch (JsonException exception)
        {
            await WriteBindingErrorAsync(context, "serializerErrors", exception.Message.Replace(" Path: $ |", string.Empty, StringComparison.Ordinal));
            return default;
        }
    }

    private static Task WriteAsync<T>(HttpContext context, T value, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> typeInfo, int statusCode = StatusCodes.Status200OK) =>
        Results.Json(value, typeInfo, contentType: "application/json", statusCode: statusCode).ExecuteAsync(context);

    private static async Task WriteEventAsync(HttpContext context, AssistantStreamEvent item)
    {
        await context.Response.WriteAsync($"data: {JsonSerializer.Serialize(item, AssistantSseJsonContext.WireContext.AssistantStreamEvent)}\n\n", context.RequestAborted);
        await context.Response.Body.FlushAsync(context.RequestAborted);
    }

    private static Task WriteBindingErrorAsync(HttpContext context, string field, string message) =>
        Results.Json(
            new AssistantBindingErrorResponse(400, "One or more errors occurred!", new Dictionary<string, string[]> { [field] = [message] }),
            AssistantJsonContext.WireContext.AssistantBindingErrorResponse,
            contentType: "application/problem+json; charset=utf-8",
            statusCode: StatusCodes.Status400BadRequest)
            .ExecuteAsync(context);

    private static int? ParseTake(string? value, out string? error)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            error = null;
            return null;
        }

        if (int.TryParse(value, out var parsed))
        {
            error = null;
            return parsed;
        }

        error = $"Value [{value}] is not valid for a [Int32] property!";
        return null;
    }

    private static string RouteValue(HttpContext context, string name) => context.Request.RouteValues.TryGetValue(name, out var value) ? value?.ToString() ?? string.Empty : string.Empty;

    private static string RouteValueOrFallback(HttpContext context, string name, string fallback)
    {
        var routeValue = RouteValue(context, name);
        return string.IsNullOrWhiteSpace(routeValue) ? fallback : routeValue;
    }

    private static IReadOnlyCollection<string> BuildModes(IReadOnlyCollection<AssistantCapability> capabilities)
    {
        var modes = capabilities.SelectMany(x => x.Modes).Distinct(StringComparer.Ordinal).ToList();
        return modes.Count == 0 ? ["explain"] : modes;
    }
}
