using System.Text.Json;
using Elsa.AI.Core.Context;

namespace Elsa.AI.Core.Tools;

/// <summary>The frozen, server-retained meaning of one validated tool invocation and its review.</summary>
public sealed record AssistantPreparedToolInvocation(
    string InvocationId,
    string SessionId,
    string TurnId,
    string ToolCallId,
    string ToolName,
    string ToolContractVersion,
    string ModuleId,
    string ActorId,
    string TenantId,
    AssistantResourceTarget? Target,
    JsonElement Arguments,
    string ApprovalDigest,
    AssistantRisk Risk,
    AssistantPayload Preview,
    AssistantExecutionLocation ExecutionLocation,
    bool RequiresApproval,
    AssistantClientBinding? Client,
    DateTimeOffset ExpiresAt)
{
    /// <summary>Original module-declared result disclosure owner, frozen into preparation and its review digest.</summary>
    public string? DisclosureSourceId { get; init; }
}

/// <summary>Module validation and review data, before the engine binds server-owned execution identity.</summary>
public sealed record AssistantToolPreparation(
    AssistantResourceTarget? Target,
    JsonElement Arguments,
    AssistantRisk Risk,
    AssistantPayload Preview,
    bool RequiresApproval)
{
    public AssistantClientBinding? Client { get; init; }
}

/// <summary>Identifies one originating browser registry and module/editor lifetime; it grants no authority.</summary>
public sealed record AssistantClientBinding(string ClientId, string GenerationId);
