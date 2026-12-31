using CShells.Features;
using Elsa.Agent.Connections;
using Elsa.Specifications.PackageManifest.Generator.Hints;
using Microsoft.Extensions.DependencyInjection;

namespace Elsa.Agent.AzureOpenAI;

/// <summary>Explicit Azure OpenAI agent deployments, independent of assistant provider selection.</summary>
[ManifestRuntimeKind(ElsaRuntimeKinds.Server)]
[ManifestFeatureCategory("Agent")]
[ShellFeature(name: "AzureOpenAIAgents", DisplayName = "Agents: Azure OpenAI", Description = "Explicit scoped Azure OpenAI deployments for agents, with SDK retries disabled.", DependsOn = new object[] { "Connections" })]
public class AzureOpenAIAgentsFeature : IShellFeature
{
    /// <inheritdoc />
    public virtual void ConfigureServices(IServiceCollection services) =>
        services.AddAgentModelProvider<AzureOpenAIAgentModelProvider>(AzureOpenAIAgentModelProvider.Key, AzureOpenAIAgentModelProvider.ConnectionType);
}
