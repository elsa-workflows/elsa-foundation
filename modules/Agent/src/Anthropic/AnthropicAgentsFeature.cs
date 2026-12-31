using CShells.Features;
using Elsa.Agent.Connections;
using Elsa.Specifications.PackageManifest.Generator.Hints;
using Microsoft.Extensions.DependencyInjection;

namespace Elsa.Agent.Anthropic;

/// <summary>Explicit Anthropic agent model connections, independent of assistant provider selection.</summary>
[ManifestRuntimeKind(ElsaRuntimeKinds.Server)]
[ManifestFeatureCategory("Agent")]
[ShellFeature(name: "AnthropicAgents", DisplayName = "Agents: Anthropic", Description = "Explicit scoped Anthropic model connections for agents, with SDK retries disabled.", DependsOn = new object[] { "Connections" })]
public class AnthropicAgentsFeature : IShellFeature
{
    /// <inheritdoc />
    public virtual void ConfigureServices(IServiceCollection services) =>
        services.AddAgentModelProvider<AnthropicAgentModelProvider>(AnthropicAgentModelProvider.Key, AnthropicAgentModelProvider.ConnectionType);
}
