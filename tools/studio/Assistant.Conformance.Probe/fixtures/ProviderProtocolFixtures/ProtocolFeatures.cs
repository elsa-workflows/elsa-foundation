using CShells.Features;
using Elsa.AI.Anthropic;
using Elsa.AI.GitHubCopilot;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Acme.Assistant.ProtocolFixtures;

[ShellFeature(name: "AcmeCopilotProtocolFixture", DependsOn = new object[] { typeof(AssistantGitHubCopilotFeature) })]
public class CopilotProtocolFixtureFeature : IShellFeature
{
    public string CommandFile { get; set; } = string.Empty;
    public string TraceFile { get; set; } = string.Empty;
    public string GateFile { get; set; } = string.Empty;

    public virtual void ConfigureServices(IServiceCollection services)
    {
        var files = new ProtocolFiles(CommandFile, TraceFile, GateFile);
        services.Replace(ServiceDescriptor.Singleton<IGitHubCopilotClientFactory>(new ProtocolCopilotFactory(files)));
    }
}

[ShellFeature(name: "AcmeAnthropicProtocolFixture", DependsOn = new object[] { typeof(AssistantAnthropicFeature) })]
public class AnthropicProtocolFixtureFeature : IShellFeature
{
    public string CommandFile { get; set; } = string.Empty;
    public string TraceFile { get; set; } = string.Empty;
    public string GateFile { get; set; } = string.Empty;

    public virtual void ConfigureServices(IServiceCollection services)
    {
        var files = new ProtocolFiles(CommandFile, TraceFile, GateFile);
        services.Replace(ServiceDescriptor.Singleton<IAnthropicChatClientFactory>(new ProtocolAnthropicFactory(files)));
    }
}
