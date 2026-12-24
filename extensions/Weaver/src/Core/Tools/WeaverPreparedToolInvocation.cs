using System.Text.Json;
using Elsa.Weaver.Core.Context;

namespace Elsa.Weaver.Core.Tools;

/// <summary>The frozen, server-retained meaning of one validated tool invocation and its review.</summary>
public sealed record WeaverPreparedToolInvocation(
    string InvocationId,
    string SessionId,
    string TurnId,
    string ToolCallId,
    string ToolName,
    string ToolContractVersion,
    string ModuleId,
    string ActorId,
    string TenantId,
    WeaverResourceTarget? Target,
    JsonElement Arguments,
    string ApprovalDigest,
    WeaverRisk Risk,
    WeaverPayload Preview,
    WeaverExecutionLocation ExecutionLocation,
    bool RequiresApproval,
    WeaverClientBinding? Client,
    DateTimeOffset ExpiresAt)
{
    /// <summary>Original module-declared result disclosure owner, frozen into preparation and its review digest.</summary>
    public string? DisclosureSourceId { get; init; }
}

/// <summary>Module validation and review data, before the engine binds server-owned execution identity.</summary>
public sealed record WeaverToolPreparation(
    WeaverResourceTarget? Target,
    JsonElement Arguments,
    WeaverRisk Risk,
    WeaverPayload Preview,
    bool RequiresApproval)
{
    public WeaverClientBinding? Client { get; init; }
}

/// <summary>Identifies one originating browser registry and module/editor lifetime; it grants no authority.</summary>
public sealed record WeaverClientBinding(string ClientId, string GenerationId);
