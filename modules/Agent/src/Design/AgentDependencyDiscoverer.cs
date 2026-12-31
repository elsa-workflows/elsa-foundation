using Elsa.Activities.Design.Core.Contracts;
using Elsa.Activities.Design.Core.Models;
using Elsa.Workflows.Publishing.Core.Contracts;
using Elsa.Workflows.Publishing.Core.Models;

namespace Elsa.Agent.Design;

/// <summary>An agent uses no other activities; only its manifest is checked.</summary>
internal sealed class AgentDependencyDiscoverer : IActivityTemplateDependencyDiscoverer, IActivityProviderDiagnosticCatalog
{
    public string ProviderKey => AgentRuntimeIds.ProviderKey;

    public IReadOnlySet<string> SupportedManifestSchemas => AgentManifestReader.SupportedSchemas;

    public IReadOnlyList<ActivityProviderDiagnosticDescriptor> DiagnosticDescriptors => AgentDiagnostics.Public;

    public ValueTask<ActivityTemplateDependencyDiscovery> DiscoverDependenciesAsync(ActivityTemplateDependencyDiscoveryRequest request, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var diagnostics = new List<ActivityDiagnostic>();
        _ = AgentManifestReader.Read(request.Provider, AgentDiagnostics.ProviderSubject, diagnostics);
        return ValueTask.FromResult(new ActivityTemplateDependencyDiscovery([], diagnostics));
    }
}
