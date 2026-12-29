using Elsa.AI.Core.Providers;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using static Elsa.AI.Core.Providers.AssistantConfigurationBinding;

namespace Elsa.AI.Anthropic;

public static class AssistantAnthropicServiceCollectionExtensions
{
    public static IServiceCollection AddAssistantAnthropicProvider(this IServiceCollection services, IConfiguration? configuration = null)
    {
        services.AddLogging();
        services.AddOptions<AssistantAnthropicOptions>();
        if (configuration is not null)
            services.Configure<AssistantAnthropicOptions>(options => BindOptions(configuration.GetSection(AssistantAnthropicOptions.SectionName), options));

        services.TryAddSingleton<IAnthropicChatClientFactory, AnthropicChatClientFactory>();
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IAssistantProvider, AssistantAnthropicProvider>());
        return services;
    }

    private static void BindOptions(IConfiguration section, AssistantAnthropicOptions options)
    {
        options.Enabled = GetBool(section, nameof(options.Enabled), options.Enabled);
        options.ApiKey = GetString(section, nameof(options.ApiKey), options.ApiKey);
        options.ApiKeyEnvironmentVariable = GetString(section, nameof(options.ApiKeyEnvironmentVariable), options.ApiKeyEnvironmentVariable);
        options.Model = GetString(section, nameof(options.Model), options.Model) ?? options.Model;
        options.SystemMessage = GetString(section, nameof(options.SystemMessage), options.SystemMessage);
        options.MaxOutputTokens = GetInt(section, nameof(options.MaxOutputTokens), options.MaxOutputTokens);
        options.IncludeSensitiveContextContent = GetBool(section, nameof(options.IncludeSensitiveContextContent), options.IncludeSensitiveContextContent);
    }
}
