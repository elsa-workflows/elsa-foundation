using CShells.Features;
using Elsa.Specifications.PackageManifest.Generator.Hints;
using Microsoft.Extensions.DependencyInjection;

namespace Elsa.AI.Anthropic;

[ManifestRuntimeKind(ElsaRuntimeKinds.Server)]
[ManifestFeatureCategory("Assistant")]
[ManifestFeatureCategory("Provider")]
[ShellFeature(
    name: "AssistantAnthropic",
    DisplayName = "Anthropic (Claude) Assistant Provider",
    Description = "Registers the Anthropic Claude assistant provider, driven by the host orchestrator over the shared tool currency. Enabling this excludes other assistant harnesses (single active harness).",
    DependsOn = new object[] { typeof(AssistantFeature) }
)]
public class AssistantAnthropicFeature : AssistantFeature
{
    public bool Enabled { get; set; }

    [ManifestSetting(Secret = true)]
    public string? ApiKey { get; set; }

    public string? ApiKeyEnvironmentVariable { get; set; } = "ANTHROPIC_API_KEY";

    public string Model { get; set; } = "claude-opus-4-8";

    public string? SystemMessage { get; set; }

    public int MaxOutputTokens { get; set; } = 4096;

    public bool IncludeSensitiveContextContent { get; set; }

    public override void ConfigureServices(IServiceCollection services)
    {
        base.ConfigureServices(services);
        services.AddAssistantAnthropicProvider();
        services.Configure<AssistantAnthropicOptions>(options =>
        {
            options.Enabled = Enabled;
            options.ApiKey = ApiKey;
            options.ApiKeyEnvironmentVariable = ApiKeyEnvironmentVariable;
            options.Model = Model;
            options.SystemMessage = SystemMessage;
            options.MaxOutputTokens = MaxOutputTokens;
            options.IncludeSensitiveContextContent = IncludeSensitiveContextContent;
        });
    }
}
