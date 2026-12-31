using CShells.Features;
using Elsa.Agent.Connections;
using Elsa.Specifications.PackageManifest.Generator.Hints;
using Microsoft.Extensions.DependencyInjection;

namespace Elsa.Agent.OpenAI;

/// <summary>Explicit OpenAI agent models, independent of assistant provider selection.</summary>
[ManifestRuntimeKind(ElsaRuntimeKinds.Server)]
[ManifestFeatureCategory("Agent")]
[ShellFeature(name: "OpenAIAgents", DisplayName = "Agents: OpenAI", Description = "Explicit scoped OpenAI models for agents, with SDK retries disabled.", DependsOn = new object[] { "Connections" })]
public class OpenAIAgentsFeature : IShellFeature
{
    /// <inheritdoc />
    public virtual void ConfigureServices(IServiceCollection services) =>
        services.AddAgentModelProvider<OpenAIAgentModelProvider>(OpenAIAgentModelProvider.Key, OpenAIAgentModelProvider.ConnectionType);
}
