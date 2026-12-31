using Elsa.AI.Api.Authorization;
using Elsa.AI.Core.Capabilities;
using Elsa.AI.Core.Policy;
using Elsa.AI.Core.Providers;
using Elsa.AI.Core.Sessions;
using Elsa.Foundation.Identity.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using MinimalEndpoints;

namespace Elsa.AI.Api.Bootstrap;

/// <summary>Tells a client whether the assistant can be used here, and with which modes, capabilities and policy.</summary>
[Get("/_elsa/assistant/bootstrap")]
[RequirePermission(AssistantPermissionKeys.Use)]
internal sealed class GetBootstrapEndpoint(
    IAssistantProviderRegistry providers,
    IAssistantCapabilityCatalog capabilities,
    IAssistantPolicyEvaluator policies,
    ILogger<GetBootstrapEndpoint> logger) : ApiEndpointWithoutRequest<AssistantApiResponse<AssistantBootstrapResponse>>
{
    public override void Configure(ApiEndpointOptions options) => options.Operation = "Bootstrap";

    public override async Task<AssistantApiResponse<AssistantBootstrapResponse>> HandleAsync(CancellationToken cancellationToken)
    {
        var diagnostics = providers.Active is { } provider ? await provider.GetDiagnosticsAsync(cancellationToken) : null;
        var availability = await policies.EvaluateAvailabilityAsync(AssistantPolicy.Default, cancellationToken);
        var installed = await capabilities.ListAsync(cancellationToken);
        var available = diagnostics?.IsAvailable == true;
        var enabled = available && availability.Allowed;
        return AssistantApiResponse.Success(new AssistantBootstrapResponse(
            enabled,
            available ? "available" : "unavailable",
            enabled ? ListModes(installed) : [],
            installed.Select(AssistantCapabilityResponse.From).ToList(),
            diagnostics is null ? null : AssistantProviderDiagnosticsResponse.From(diagnostics),
            AssistantPolicySummaryResponse.From(AssistantPolicy.Default),
            DescribeRecovery()));
    }

    private static IReadOnlyCollection<string> ListModes(IReadOnlyCollection<AssistantCapability> capabilities)
    {
        var modes = capabilities.SelectMany(x => x.Modes).Distinct(StringComparer.Ordinal).ToList();
        return modes.Count == 0 ? ["explain"] : modes;
    }

    // Resolved here and not in the constructor: a composition whose lifecycle services can't be built must still answer with its diagnostics.
    private string DescribeRecovery()
    {
        try
        {
            return HttpContext.RequestServices.GetRequiredService<IAssistantRecoverySupport>().Describe();
        }
        catch (Exception failure) when (failure is not OperationCanceledException)
        {
            logger.LogDebug("Durable assistant recovery support could not be evaluated ({FailureType}).", failure.GetType().Name);
            return AssistantRecoveryModes.Unsupported;
        }
    }
}
