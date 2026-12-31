using System.Text.Json.Serialization;

namespace Elsa.Agent.Core.ModelClients;

/// <summary>Exact immutable model request plus native provenance for point-of-use authorization.</summary>
public sealed record AgentModelOpenRequest(AgentRuntimeDescriptor Descriptor, AgentInvocationIdentity Invocation)
{
    /// <summary>Runtime-owned per-physical-send admission. It is never part of a serialized descriptor.</summary>
    [JsonIgnore]
    public IAgentModelDispatchAuthority? DispatchAuthority { get; init; }
}
