namespace Elsa.Agent.Core.ModelClients;

/// <summary>Configured resource observations at dispatch; these are not proof of a backing model's identity.</summary>
public sealed record AgentModelDispatchObservation(string ProviderKey, string ConfiguredModelId,
    string ConnectionIncarnation, int ConnectionVersion, string CapabilitiesFingerprint, string ProtocolProfile);
