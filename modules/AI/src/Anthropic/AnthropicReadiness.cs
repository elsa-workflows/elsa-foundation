namespace Elsa.AI.Anthropic;

/// <summary>Whether the configured options are enough to use Anthropic, and with which key.</summary>
internal sealed record AnthropicReadiness(bool Available, string Code, string Status, string? ApiKey, string AuthMode)
{
    public static AnthropicReadiness Of(AssistantAnthropicOptions value)
    {
        if (!value.Enabled)
            return new(false, "disabled", "Anthropic provider is disabled by configuration.", null, "none");

        var apiKey = ResolveApiKey(value, out var authMode);
        if (string.IsNullOrWhiteSpace(apiKey))
            return new(false, "missing-auth", "Anthropic provider is enabled, but no API key is configured directly or via the configured environment variable.", null, "none");

        return new(true, "configured", $"Anthropic provider is configured for model '{value.Model}'.", apiKey, authMode);
    }

    public static string? ResolveApiKey(AssistantAnthropicOptions value, out string authMode)
    {
        if (!string.IsNullOrWhiteSpace(value.ApiKey))
        {
            authMode = "configured-key";
            return value.ApiKey;
        }

        if (!string.IsNullOrWhiteSpace(value.ApiKeyEnvironmentVariable))
        {
            var token = Environment.GetEnvironmentVariable(value.ApiKeyEnvironmentVariable);
            if (!string.IsNullOrWhiteSpace(token))
            {
                authMode = $"environment:{value.ApiKeyEnvironmentVariable}";
                return token;
            }
        }

        authMode = "none";
        return null;
    }
}
