using Elsa.AI.Api.Authorization;
using Elsa.AI.Core.Policy;
using Elsa.AI.Core.Providers;
using Elsa.AI.Core.Sessions;
using Elsa.Foundation.Identity.Authorization;
using MinimalEndpoints;

namespace Elsa.AI.Api.Sessions;

[Post("/_elsa/assistant/sessions")]
[RequirePermission(AssistantPermissionKeys.Use)]
internal sealed class CreateSessionEndpoint(IAssistantProviderRegistry providers, IAssistantSessionService sessions, IAssistantSessionPolicyService policies)
    : ApiEndpoint<AssistantCreateSessionRequest, AssistantApiResponse<AssistantCreateSessionResponse>>
{
    public override void Configure(ApiEndpointOptions options)
    {
        options.Operation = "CreateSession";
        options.BodyMode = EndpointBodyMode.OptionalWithContentType;
    }

    public override async Task<AssistantApiResponse<AssistantCreateSessionResponse>> HandleAsync(AssistantCreateSessionRequest request, CancellationToken cancellationToken)
    {
        if (request.Workspace?.Length > AssistantSessionCreateRequest.MaxWorkspaceLength || request.ContinuedFrom?.Length > AssistantSessionCreateRequest.MaxContinuedFromLength)
            throw new AssistantRefusedException(new("assistant.session.invalid_request",
                $"A workspace is at most {AssistantSessionCreateRequest.MaxWorkspaceLength} characters and a continued session identity at most {AssistantSessionCreateRequest.MaxContinuedFromLength}."));
        var owner = HttpContext.User.RequireAssistantCaller();
        var provider = await RequireAvailableProviderAsync(cancellationToken);

        var session = await sessions.CreateAsync(Describe(request, owner, provider), cancellationToken);
        await provider.CreateSessionAsync(session, cancellationToken);
        // Routes and presentation metadata never establish an authoritative resource target, so a new session has no context yet.
        return AssistantApiResponse.Success(new AssistantCreateSessionResponse(session.Id, session.Status.ToWireName(), session.Title, [])
        {
            Policy = await policies.ReadBackAsync(session, cancellationToken)
        });
    }

    private async Task<IAssistantProvider> RequireAvailableProviderAsync(CancellationToken cancellationToken)
    {
        var provider = providers.Active ?? throw new AssistantRefusedException(new("assistant.provider.not_found", "No assistant harness is enabled.", 404));
        var diagnostics = await provider.GetDiagnosticsAsync(cancellationToken);
        return diagnostics.IsAvailable ? provider : throw new AssistantRefusedException(new("assistant.provider.unavailable", diagnostics.Status, 503));
    }

    private static AssistantSessionCreateRequest Describe(AssistantCreateSessionRequest request, AssistantSessionOwner owner, IAssistantProvider provider)
    {
        var surface = request.ActiveSurface ?? new();
        var client = request.ClientContext ?? new();
        var given = request.Metadata ?? new Dictionary<string, string>();
        var metadata = new Dictionary<string, string>(given, StringComparer.OrdinalIgnoreCase)
        {
            ["route"] = surface.Route,
            ["resourceType"] = surface.ResourceType ?? given.GetValueOrDefault("resourceType", string.Empty),
            ["resourceId"] = surface.ResourceId ?? given.GetValueOrDefault("resourceId", string.Empty),
            ["studioVersion"] = client.StudioVersion,
            ["sdkVersion"] = client.SdkVersion,
            ["modules"] = string.Join(",", client.ModuleIds)
        };
        var autonomy = AssistantWireNames.ParseAutonomyMode(request.AutonomyMode) ?? AssistantPolicy.Default.AutonomyMode;
        return new(
            owner.TenantId,
            owner.ActorId,
            FirstGiven(request.ConversationId, surface.ResourceId) ?? surface.Route,
            provider.ProviderId,
            FirstGiven(given.GetValueOrDefault("mode"), request.Mode) ?? "explain",
            "Studio assistant",
            AssistantPolicy.Default with { AutonomyMode = AssistantPolicy.Default.Clamp(autonomy) },
            metadata)
        {
            Workspace = FirstGiven(request.Workspace),
            ContinuedFrom = FirstGiven(request.ContinuedFrom)
        };
    }

    private static string? FirstGiven(params ReadOnlySpan<string?> values)
    {
        foreach (var value in values)
            if (!string.IsNullOrWhiteSpace(value))
                return value;
        return null;
    }
}
