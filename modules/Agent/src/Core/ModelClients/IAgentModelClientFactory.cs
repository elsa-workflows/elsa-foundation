namespace Elsa.Agent.Core.ModelClients;

/// <summary>
/// Trusted model-provider contribution. Implementations resolve the existing operational connection,
/// enforce current scope/resource access and revocation at point of use, and never infer authority from payload fields.
/// </summary>
public interface IAgentModelClientFactory
{
    /// <summary>The exact provider key this contribution owns; duplicate registrations are refused.</summary>
    string ProviderKey { get; }

    /// <summary>
    /// Revalidates the native identity against current access and opens a client without issuing inference.
    /// Options reflect the validated published settings; the runtime owns model, schema, limits and tool admission.
    /// </summary>
    ValueTask<AgentModelClientLease> OpenAsync(AgentModelOpenRequest request, CancellationToken cancellationToken = default);
}
