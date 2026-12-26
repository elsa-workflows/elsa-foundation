using System.Text.Json;
using System.Text.Json.Serialization;
using Elsa.AI.Core;
using Elsa.AI.Core.Capabilities;
using Elsa.AI.Core.Context;
using Elsa.AI.Core.Policy;
using Elsa.AI.Core.Proposals;
using Elsa.AI.Core.Providers;
using Elsa.AI.Core.Sessions;
using Elsa.AI.Core.Tools;

namespace Elsa.AI.Api;

public sealed record AssistantProblemDetails(string Title, string Detail, int Status, string Code);

public sealed record AssistantApiResponse<T>(T? Data, AssistantError? Error)
{
    public static AssistantApiResponse<T> Success(T data) => new(data, null);

    public static AssistantApiResponse<T> Failure(AssistantError error) => new(default, error);
}

public sealed record AssistantBindingErrorResponse(
    int StatusCode,
    string Message,
    IReadOnlyDictionary<string, string[]> Errors);

public sealed record AssistantBootstrapResponse(
    bool Enabled,
    string ProviderStatus,
    IReadOnlyCollection<string> Modes,
    IReadOnlyCollection<AssistantCapabilityResponse> Capabilities,
    AssistantProviderDiagnosticsResponse? Provider,
    AssistantPolicySummaryResponse Policy)
{
    /// <summary>
    /// Preview (#3441): what a host restart does to this server's assistant sessions: <c>durable</c> (they are recovered),
    /// <c>processLifetime</c> (they survive reloads while the process lives; a restart ends them) or <c>unsupported</c>
    /// (this composition cannot recover them).
    /// </summary>
    public string Recovery { get; init; } = "unsupported";
}

public sealed record AssistantPolicySummaryResponse(
    bool ContextVisibility,
    string DefaultAutonomyMode,
    string MaxAutonomyMode,
    IReadOnlyCollection<string> AllowedAutonomyModes,
    string? RetentionLabel);

public sealed record AssistantCapabilityResponse(
    string Id,
    string? ModuleId,
    string DisplayName,
    string Description,
    string Kind,
    string Risk,
    IReadOnlyCollection<string> Surfaces,
    IReadOnlyCollection<string> RequiredPermissions,
    bool RequiresApproval);

public sealed record AssistantProviderDiagnosticsResponse(
    string ProviderId,
    bool IsAvailable,
    string Status,
    string ProviderKind,
    IReadOnlyCollection<string> SupportedOperations,
    string RiskProfile,
    IReadOnlyDictionary<string, string> Metadata);

public sealed class AssistantCreateSessionRequest
{
    public string TenantId { get; init; } = "default";
    public string ConversationId { get; init; } = string.Empty;
    public IReadOnlyDictionary<string, string> Metadata { get; init; } = new Dictionary<string, string>();
    public string Mode { get; init; } = "explain";

    /// <summary>
    /// The autonomy mode the client requests for the session (<c>manual</c>, <c>auto-read-only</c>, or
    /// <c>full-auto</c>). The server clamps this to the deployment ceiling; an unset or unrecognized value
    /// falls back to the deployment default.
    /// </summary>
    public string? AutonomyMode { get; init; }

    public AssistantSurfaceRequest ActiveSurface { get; init; } = new();
    public AssistantClientContextRequest ClientContext { get; init; } = new();

    /// <summary>Preview: the Studio backend the session belongs to. It only narrows the owner's session list.</summary>
    public string? Workspace { get; init; }

    /// <summary>Preview: the session this one continues past a limit. Only the link is recorded; nothing is carried over.</summary>
    public string? ContinuedFrom { get; init; }
}

public sealed class AssistantSurfaceRequest
{
    public string Route { get; init; } = "/";
    public string? ResourceType { get; init; }
    public string? ResourceId { get; init; }
    public JsonElement? Selection { get; init; }
}

public sealed class AssistantClientContextRequest
{
    public string StudioVersion { get; init; } = string.Empty;
    public string SdkVersion { get; init; } = string.Empty;
    public IReadOnlyCollection<string> ModuleIds { get; init; } = [];
}

public sealed record AssistantCreateSessionResponse(
    string SessionId,
    string Status,
    string? Title,
    IReadOnlyCollection<AssistantContextAttachmentResponse> ContextAttachments)
{
    /// <summary>Preview: the session's acknowledged policy; absent only when the composition cannot read it back.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public AssistantSessionPolicyResponse? Policy { get; init; }
}

public sealed record AssistantSessionDetailsResponse(
    string SessionId,
    string Status,
    string? Title,
    IReadOnlyCollection<AssistantContextAttachmentResponse> ContextAttachments,
    IReadOnlyCollection<AssistantMessageViewModelResponse> Messages)
{
    /// <summary>Preview: the session's acknowledged policy; absent only when the composition cannot read it back.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public AssistantSessionPolicyResponse? Policy { get; init; }

    /// <summary>
    /// Preview (#3441): the documented session limit the session reached (<c>snapshots</c> or <c>bytes</c>); omitted when it
    /// reached none. A client offers continuation in a new, linked session.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? LimitReached { get; init; }
}

/// <summary>
/// Preview: a session's effective autonomy, its ceiling, the modes a client may request
/// and the owner's policy revision.
/// </summary>
public sealed record AssistantSessionPolicyResponse(
    string AutonomyMode,
    string MaxAutonomyMode,
    IReadOnlyCollection<string> AllowedAutonomyModes,
    long Revision);

/// <summary>
/// Preview: an autonomy-only conditional change. Both members are required; the caller
/// cannot name an owner, actor or tenant.
/// </summary>
public sealed class AssistantSessionAutonomyRequest
{
    /// <summary><c>manual</c>, <c>auto-read-only</c> or <c>full-auto</c>; clamped to the session's current ceiling.</summary>
    public string? AutonomyMode { get; init; }

    /// <summary>The policy revision the caller last acknowledged.</summary>
    public long? ExpectedRevision { get; init; }
}

public sealed record AssistantContextAttachmentResponse(
    string Id,
    string Source,
    string? SourceId,
    string Label,
    string ContentType,
    string Sensitivity,
    string Scope,
    JsonElement? Content)
{
    public string ModuleId { get; init; } = string.Empty;
    public string SchemaVersion { get; init; } = "1";
    public AssistantResourceTarget? Target { get; init; }
    public AssistantContextOrigin Origin { get; init; }
    public AssistantClientBinding? Client { get; init; }
    public IReadOnlyCollection<string> AssistantScopes { get; init; } = [];
    public string Summary { get; init; } = string.Empty;
    public IReadOnlyDictionary<string, string> References { get; init; } = new Dictionary<string, string>();
}

public sealed record AssistantMessageViewModelResponse(
    string Id,
    string Role,
    string Content,
    string Status)
{
    /// <summary>Preview: the policy revision the owner accepted this message under, when it owns revisions.</summary>
    public long? AcceptedPolicyRevision { get; init; }

    /// <summary>
    /// Preview (#3441): the public session policy (mode, ceiling, allowed modes and revision) the owner accepted this
    /// message under; omitted when the owner did not attribute it. Revisions are per session, so a reopened session names
    /// each message's mode from this record rather than from a revision number seen elsewhere.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public AssistantSessionPolicyResponse? AcceptedPolicy { get; init; }

    /// <summary>Preview: why a cancelled message stopped (<c>interrupted</c>, <c>withdrawn</c> or <c>user-stop</c>); absent otherwise.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? StatusReason { get; init; }
}

/// <summary>Preview: the query of the owner-scoped session list (<c>GET /_elsa/assistant/sessions</c>).</summary>
public sealed class AssistantSessionListQueryRequest
{
    /// <summary>Narrows the owner's sessions to one workspace.</summary>
    public string? Workspace { get; init; }

    /// <summary>At most this many sessions, 1 to 100; 20 when absent.</summary>
    public int? Take { get; init; }

    /// <summary>The <c>next</c> cursor of a previous page; only older sessions are returned.</summary>
    public string? Before { get; init; }
}

/// <summary>Preview: one page of the caller's own sessions, newest first.</summary>
/// <param name="Next">The cursor for the next older page, or null when this page is the last.</param>
public sealed record AssistantSessionListResponse(IReadOnlyCollection<AssistantSessionSummaryResponse> Items, string? Next);

/// <summary>Preview: one of the caller's sessions, as the owning store summarizes it.</summary>
public sealed record AssistantSessionSummaryResponse(
    string Id,
    string? Title,
    string Status,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? ExpiresAt,
    int PendingReviewCount,
    string? RecoveryState);

/// <summary>Preview: the owner's statement about an uncertain client operation. It is never a receipt.</summary>
public sealed class AssistantClientInvocationResolutionRequest
{
    /// <summary><c>applied</c>, <c>notApplied</c> or <c>unknown</c>.</summary>
    public string? Claim { get; init; }
}

public sealed record AssistantMessageAcceptedResponse(
    AssistantAcceptedMessageResponse Message,
    IReadOnlyCollection<AssistantViolation> Warnings);

/// <summary>
/// The accepted message as the client sees it: the members the domain <see cref="AssistantMessage"/> has always
/// serialized, with the frozen accepted policy projected to its public session-policy shape. The client never
/// receives denied capabilities, admitted context kinds, sensitivity ceilings or retention labels.
/// </summary>
public sealed record AssistantAcceptedMessageResponse(
    string Id,
    string SessionId,
    AssistantMessageRole Role,
    string Content,
    AssistantMessageStatus Status,
    string? CapabilityId,
    DateTimeOffset CreatedAt,
    DateTimeOffset? CompletedAt,
    AssistantError? Error,
    IReadOnlyCollection<string> ContextAttachmentIds,
    IReadOnlyCollection<string> ProposalIds,
    IReadOnlyCollection<AssistantContextAttachment> Context)
{
    public string? RequestId { get; init; }
    public AssistantPromptSource? Source { get; init; }
    public AssistantClientBinding? Client { get; init; }
    public string? PromptMode { get; init; }
    public string? DeliveryFingerprint { get; init; }
    public IReadOnlyList<AssistantToolResult> ToolResults { get; init; } = [];
    public bool HasDisclosureProvenance { get; init; }
    public IReadOnlyList<AssistantDisclosureSnapshot>? DisclosureHistory { get; init; }

    /// <summary>Preview: the public policy the owner accepted this message under, or null when it does not own revisions.</summary>
    public AssistantSessionPolicyResponse? AcceptedPolicy { get; init; }

    /// <summary>Preview: why a cancelled message stopped (<c>interrupted</c>, <c>withdrawn</c> or <c>user-stop</c>).</summary>
    public string? StatusReason { get; init; }
}

public sealed class AssistantSessionRouteRequest
{
    public string SessionId { get; init; } = string.Empty;
}

public sealed class AssistantTurnCancelRequest
{
    public string SessionId { get; init; } = string.Empty;
    public string TurnId { get; init; } = string.Empty;
}

public sealed record AssistantTurnCancelResponse(string TurnId, bool Cancelled);

public sealed class AssistantMessageRequest
{
    public string SessionId { get; init; } = string.Empty;
    public string Message { get; init; } = string.Empty;
    public string Content { get; init; } = string.Empty;
    public string Role { get; init; } = "user";
    public string Mode { get; init; } = "explain";
    public IReadOnlyCollection<string> ContextAttachmentIds { get; init; } = [];
    public IReadOnlyCollection<AssistantContextAttachmentRequest> ContextAttachments { get; init; } = [];
    public string? CapabilityId { get; init; }
    public IReadOnlyCollection<string> RequestedCapabilities { get; init; } = [];
    public string? RequestId { get; init; }
    public AssistantPromptSource? Source { get; init; }
    public string? PromptMode { get; init; }
    /// <summary>Current surface for this prompt. It is an untrusted admission hint, never an invocation target or authority.</summary>
    public AssistantSurfaceRequest? ActiveSurface { get; init; }
}

public sealed class AssistantContextAttachmentRequest
{
    public string Id { get; init; } = string.Empty;
    public string Kind { get; init; } = string.Empty;
    public string DisplayName { get; init; } = string.Empty;
    public string Sensitivity { get; init; } = "internal";
    public string Summary { get; init; } = string.Empty;

    /// <summary>
    /// Module-owned structured caller input. Installed sources admit its schema, bound its content
    /// and establish provenance before provider use; client metadata never grants authority.
    /// </summary>
    public JsonElement? Content { get; init; }

    public IReadOnlyDictionary<string, string> References { get; init; } = new Dictionary<string, string>();
    public string Source { get; init; } = string.Empty;
    public string? SourceId { get; init; }
    public string Label { get; init; } = string.Empty;
    public string ContentType { get; init; } = string.Empty;
    public string Scope { get; init; } = "selection";
    public string ModuleId { get; init; } = string.Empty;
    public string SchemaVersion { get; init; } = "1";
    public AssistantResourceTarget? Target { get; init; }
    public AssistantClientBinding? Client { get; init; }
}

public sealed class AssistantProposalDecisionRequest
{
    public string ProposalId { get; init; } = string.Empty;
    public string ActorId { get; init; } = "studio";
    public string? Revision { get; init; }
    public string? Comment { get; init; }
    public string? Reason { get; init; }
}

public sealed record AssistantProposalDecisionResponse(
    string ProposalId,
    string ApprovalStatus,
    DateTimeOffset? ApprovedAt,
    AssistantProposalExecutionResultResponse? Result);

public sealed record AssistantProposalExecutionResultResponse(
    string ResourceType,
    string ResourceId,
    string Summary);

public sealed class AssistantMessageFeedbackRequest
{
    public string MessageId { get; init; } = string.Empty;
    public string Rating { get; init; } = string.Empty;
    public string? Comment { get; init; }
}

public sealed class AssistantFeedbackApiRequest
{
    public string SessionId { get; init; } = string.Empty;
    public string? MessageId { get; init; }
    public int Rating { get; init; }
    public string? Comment { get; init; }
    public string? ActorId { get; init; }
}

public sealed class AssistantAuditQueryRequest
{
    public string? SessionId { get; init; }
    public int? Take { get; init; }
}

public static class AssistantApiMapping
{
    public static AssistantProblemDetails ToProblem(this AssistantError error, string? title = null)
        => new(title ?? "Assistant request failed", error.Message, error.StatusCode, error.Code);

    public static AssistantCapabilityResponse ToResponse(this AssistantCapability capability)
        => new(
            capability.Id,
            capability.ModuleId,
            capability.DisplayName,
            capability.Description,
            capability.Kind.ToContractString(),
            capability.Risk.ToContractString(),
            capability.Surfaces,
            capability.RequiredPermissions,
            capability.Risk != AssistantRisk.ReadOnly);

    public static AssistantProviderDiagnosticsResponse ToResponse(this AssistantProviderDiagnostics diagnostics)
        => new(
            diagnostics.ProviderId,
            diagnostics.IsAvailable,
            diagnostics.Status,
            diagnostics.Kind.ToContractString(),
            diagnostics.SupportedOperations.Select(x => x.ToContractString()).ToList(),
            diagnostics.RiskProfile.ToContractString(),
            diagnostics.Metadata);

    public static AssistantContextAttachmentResponse ToResponse(this AssistantContextAttachment attachment)
        => new(
            attachment.Id,
            attachment.Source,
            attachment.SourceId,
            attachment.Label,
            attachment.ContentType,
            attachment.Sensitivity.ToContractString(),
            attachment.Scope,
            attachment.Content?.Clone())
        {
            ModuleId = attachment.ModuleId,
            SchemaVersion = attachment.SchemaVersion,
            Target = attachment.Target,
            Origin = attachment.Origin,
            Client = attachment.Client,
            AssistantScopes = attachment.AssistantScopes,
            Summary = attachment.Summary,
            References = attachment.References
        };

    public static AssistantContextAttachment ToDomain(this AssistantContextAttachmentRequest attachment)
        => new(
            attachment.Id,
            string.IsNullOrWhiteSpace(attachment.Source) ? attachment.Kind : attachment.Source,
            attachment.SourceId,
            string.IsNullOrWhiteSpace(attachment.Label) ? attachment.DisplayName : attachment.Label,
            string.IsNullOrWhiteSpace(attachment.ContentType) ? attachment.Kind : attachment.ContentType,
            ParseSensitivity(attachment.Sensitivity),
            attachment.Scope,
            attachment.Summary,
            attachment.Content is { } content ? content.Clone() : Elsa.Serialization.Core.JsonConversionContract.SerializeToElement(attachment.Summary),
            attachment.References)
        {
            ModuleId = attachment.ModuleId,
            SchemaVersion = attachment.SchemaVersion,
            Target = attachment.Target,
            Client = attachment.Client,
            Origin = AssistantContextOrigin.ClientSnapshot,
            AssistantScopes = []
        };

    public static AssistantMessageViewModelResponse ToViewModel(this AssistantMessage message)
        => new(message.Id, message.Role.ToContractString(), message.Content, message.Status.ToContractString())
        {
            AcceptedPolicyRevision = message.AcceptedPolicy?.Revision,
            AcceptedPolicy = message.AcceptedPolicy?.ToResponse(),
            StatusReason = message.StatusReason
        };

    public static AssistantSessionSummaryResponse ToResponse(this AssistantSessionSummary summary)
        => new(summary.Id, summary.Title, summary.Status.ToContractString(), summary.UpdatedAt, summary.ExpiresAt, summary.PendingReviewCount, summary.RecoveryState);

    /// <summary>Parses a wire owner statement (<c>applied</c>, <c>notApplied</c> or <c>unknown</c>); null when unset or unrecognized.</summary>
    public static AssistantOwnerResolutionClaim? ParseResolutionClaim(string? claim) => claim?.Trim() switch
    {
        "applied" => AssistantOwnerResolutionClaim.Applied,
        "notApplied" => AssistantOwnerResolutionClaim.NotApplied,
        "unknown" => AssistantOwnerResolutionClaim.Unknown,
        _ => null
    };

    /// <summary>Projects an accepted domain message for the client; the frozen policy stays with the owner for attribution.</summary>
    public static AssistantMessageAcceptedResponse ToAcceptedResponse(this AssistantMessage message, IReadOnlyCollection<AssistantViolation> warnings)
        => new(new(
                message.Id,
                message.SessionId,
                message.Role,
                message.Content,
                message.Status,
                message.CapabilityId,
                message.CreatedAt,
                message.CompletedAt,
                message.Error,
                message.ContextAttachmentIds,
                message.ProposalIds,
                message.Context)
            {
                RequestId = message.RequestId,
                Source = message.Source,
                Client = message.Client,
                PromptMode = message.PromptMode,
                DeliveryFingerprint = message.DeliveryFingerprint,
                ToolResults = message.ToolResults,
                HasDisclosureProvenance = message.HasDisclosureProvenance,
                DisclosureHistory = message.DisclosureHistory,
                AcceptedPolicy = message.AcceptedPolicy?.ToResponse(),
                StatusReason = message.StatusReason
            },
            warnings);

    public static AssistantSessionPolicyResponse ToResponse(this AssistantSessionPolicyState state)
        => new(
            state.Policy.AutonomyMode.ToContractString(),
            state.Policy.MaxAutonomyMode.ToContractString(),
            state.Policy.AllowedAutonomyModes.Select(x => x.ToContractString()).ToList(),
            state.Revision);

    public static AssistantProposalDecisionResponse ToDecisionResponse(this AssistantActionProposal proposal, AssistantProposalExecutionResult? result = null)
        => new(
            proposal.Id,
            proposal.Status.ToContractString(),
            proposal.ApprovedAt,
            result is null ? null : new(result.ResourceType, result.ResourceId, result.Summary));

    public static string ToContractString(this AssistantSessionStatus status) => status switch
    {
        AssistantSessionStatus.Active => "active",
        AssistantSessionStatus.Completed => "completed",
        AssistantSessionStatus.Cancelled => "cancelled",
        AssistantSessionStatus.Failed => "failed",
        AssistantSessionStatus.Expired => "expired",
        _ => status.ToString().ToLowerInvariant()
    };

    public static string ToContractString(this AssistantMessageStatus status) => status switch
    {
        AssistantMessageStatus.Pending => "pending",
        AssistantMessageStatus.Streaming => "streaming",
        AssistantMessageStatus.Completed => "completed",
        AssistantMessageStatus.Failed => "failed",
        AssistantMessageStatus.Cancelled => "cancelled",
        _ => status.ToString().ToLowerInvariant()
    };

    public static string ToContractString(this AssistantMessageRole role) => role switch
    {
        AssistantMessageRole.User => "user",
        AssistantMessageRole.Assistant => "assistant",
        AssistantMessageRole.System => "system",
        AssistantMessageRole.Tool => "tool",
        AssistantMessageRole.Progress => "progress",
        AssistantMessageRole.Error => "error",
        _ => role.ToString().ToLowerInvariant()
    };

    public static string ToContractString(this AssistantContextSensitivity sensitivity) => sensitivity switch
    {
        AssistantContextSensitivity.Public => "public",
        AssistantContextSensitivity.Internal => "internal",
        AssistantContextSensitivity.Sensitive => "sensitive",
        AssistantContextSensitivity.SecretRedacted => "secret-redacted",
        AssistantContextSensitivity.Secret => "secret-redacted",
        _ => sensitivity.ToString().ToLowerInvariant()
    };

    public static string ToContractString(this AssistantCapabilityKind kind) => kind switch
    {
        AssistantCapabilityKind.Answer => "answer",
        AssistantCapabilityKind.Context => "context",
        AssistantCapabilityKind.PromptStarter => "prompt-starter",
        AssistantCapabilityKind.Proposal => "proposal",
        AssistantCapabilityKind.Action => "action",
        _ => kind.ToString().ToLowerInvariant()
    };

    public static string ToContractString(this AssistantRisk risk) => risk switch
    {
        AssistantRisk.ReadOnly => "read-only",
        AssistantRisk.ReviewRequired => "review-required",
        AssistantRisk.Destructive => "destructive",
        AssistantRisk.Admin => "admin",
        _ => risk.ToString().ToLowerInvariant()
    };

    public static string ToContractString(this AssistantProviderKind kind) => kind switch
    {
        AssistantProviderKind.ProviderSdkBinding => "provider-sdk-binding",
        AssistantProviderKind.AssistantHarnessProvider => "assistant-harness-provider",
        _ => kind.ToString().ToLowerInvariant()
    };

    public static string ToContractString(this AssistantProviderOperation operation) => operation switch
    {
        AssistantProviderOperation.Chat => "chat",
        AssistantProviderOperation.Streaming => "streaming",
        AssistantProviderOperation.ToolApproval => "tool-approval",
        AssistantProviderOperation.RunStatus => "run-status",
        AssistantProviderOperation.Artifacts => "artifacts",
        AssistantProviderOperation.Skills => "skills",
        AssistantProviderOperation.Memory => "memory",
        AssistantProviderOperation.FileUpload => "file-upload",
        _ => operation.ToString().ToLowerInvariant()
    };

    public static string ToContractString(this AssistantProviderRiskProfile riskProfile) => riskProfile switch
    {
        AssistantProviderRiskProfile.ReadOnly => "read-only",
        AssistantProviderRiskProfile.ReviewRequired => "review-required",
        AssistantProviderRiskProfile.SandboxedExecution => "sandboxed-execution",
        AssistantProviderRiskProfile.PrivilegedExecution => "privileged-execution",
        _ => riskProfile.ToString().ToLowerInvariant()
    };

    public static string ToContractString(this AssistantAutonomyMode mode) => mode switch
    {
        AssistantAutonomyMode.Manual => "manual",
        AssistantAutonomyMode.AutoReadOnly => "auto-read-only",
        AssistantAutonomyMode.FullAuto => "full-auto",
        _ => mode.ToString().ToLowerInvariant()
    };

    /// <summary>Parses a wire autonomy mode (<c>manual</c>/<c>auto-read-only</c>/<c>full-auto</c>); returns null when unset or unrecognized.</summary>
    public static AssistantAutonomyMode? ParseAutonomyMode(string? mode) => mode?.Trim().ToLowerInvariant() switch
    {
        "manual" => AssistantAutonomyMode.Manual,
        "auto-read-only" => AssistantAutonomyMode.AutoReadOnly,
        "full-auto" => AssistantAutonomyMode.FullAuto,
        _ => null
    };

    public static string ToContractString(this AssistantActionProposalStatus status) => status switch
    {
        AssistantActionProposalStatus.Draft => "draft",
        AssistantActionProposalStatus.AwaitingApproval => "awaiting-approval",
        AssistantActionProposalStatus.Approved => "approved",
        AssistantActionProposalStatus.Denied => "denied",
        AssistantActionProposalStatus.Edited => "edited",
        AssistantActionProposalStatus.Expired => "expired",
        AssistantActionProposalStatus.Executed => "executed",
        AssistantActionProposalStatus.Failed => "failed",
        AssistantActionProposalStatus.Cancelled => "cancelled",
        _ => status.ToString().ToLowerInvariant()
    };

    private static AssistantContextSensitivity ParseSensitivity(string sensitivity) => sensitivity?.Trim().ToLowerInvariant() switch
    {
        "public" => AssistantContextSensitivity.Public,
        "internal" => AssistantContextSensitivity.Internal,
        "confidential" => AssistantContextSensitivity.Sensitive,
        "sensitive" => AssistantContextSensitivity.Sensitive,
        "secret-redacted" or "secretredacted" => AssistantContextSensitivity.Secret,
        "secret" => AssistantContextSensitivity.Secret,
        _ => AssistantContextSensitivity.Secret
    };
}
