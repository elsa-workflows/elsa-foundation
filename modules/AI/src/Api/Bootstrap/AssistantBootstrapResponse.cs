using Elsa.AI.Core;
using Elsa.AI.Core.Capabilities;
using Elsa.AI.Core.Policy;
using Elsa.AI.Core.Providers;

namespace Elsa.AI.Api.Bootstrap;

internal sealed record AssistantBootstrapResponse(
    bool Enabled,
    string ProviderStatus,
    IReadOnlyCollection<string> Modes,
    IReadOnlyCollection<AssistantCapabilityResponse> Capabilities,
    AssistantProviderDiagnosticsResponse? Provider,
    AssistantPolicySummaryResponse Policy,
    // Preview (#3441): what a host restart does to this server's assistant sessions: durable (they are recovered), processLifetime
    // (they survive reloads while the process lives; a restart ends them) or unsupported (this composition cannot recover them).
    string Recovery);

internal sealed record AssistantPolicySummaryResponse(
    bool ContextVisibility,
    string DefaultAutonomyMode,
    string MaxAutonomyMode,
    IReadOnlyCollection<string> AllowedAutonomyModes,
    string? RetentionLabel)
{
    public static AssistantPolicySummaryResponse From(AssistantPolicy policy) => new(
        policy.ContextVisibility,
        policy.AutonomyMode.ToWireName(),
        policy.MaxAutonomyMode.ToWireName(),
        policy.AllowedAutonomyModes.Select(x => x.ToWireName()).ToList(),
        policy.RetentionLabel);
}

internal sealed record AssistantCapabilityResponse(
    string Id,
    string? ModuleId,
    string DisplayName,
    string Description,
    string Kind,
    string Risk,
    IReadOnlyCollection<string> Surfaces,
    IReadOnlyCollection<string> RequiredPermissions,
    bool RequiresApproval)
{
    public static AssistantCapabilityResponse From(AssistantCapability capability) => new(
        capability.Id,
        capability.ModuleId,
        capability.DisplayName,
        capability.Description,
        capability.Kind.ToWireName(),
        capability.Risk.ToWireName(),
        capability.Surfaces,
        capability.RequiredPermissions,
        capability.Risk != AssistantRisk.ReadOnly);
}

internal sealed record AssistantProviderDiagnosticsResponse(
    string ProviderId,
    bool IsAvailable,
    string Status,
    string ProviderKind,
    IReadOnlyCollection<string> SupportedOperations,
    string RiskProfile,
    IReadOnlyDictionary<string, string> Metadata)
{
    public static AssistantProviderDiagnosticsResponse From(AssistantProviderDiagnostics diagnostics) => new(
        diagnostics.ProviderId,
        diagnostics.IsAvailable,
        diagnostics.Status,
        diagnostics.Kind.ToWireName(),
        diagnostics.SupportedOperations.Select(x => x.ToWireName()).ToList(),
        diagnostics.RiskProfile.ToWireName(),
        diagnostics.Metadata);
}
