namespace Elsa.AI.GitHubCopilot;

/// <summary>Whether the configured options are enough to use Copilot, and with which credential.</summary>
internal sealed record GitHubCopilotReadiness(
    bool Available,
    string Code,
    string Status,
    string? GitHubToken,
    string AuthMode)
{
    public static GitHubCopilotReadiness Of(AssistantGitHubCopilotOptions value)
    {
        if (!value.Enabled)
            return new(false, "disabled", "GitHub Copilot provider is disabled by configuration.", null, "none");

        if (!string.IsNullOrWhiteSpace(value.RuntimeUrl))
        {
            if (!IsValidRuntimeUrl(value.RuntimeUrl))
                return new(false, "misconfigured", "GitHub Copilot runtime URL is invalid. Use a port, host:port, or http(s)://host:port.", null, "invalid-runtime-url");
        }

        var token = ResolveToken(value, out var authMode);
        if (token is null && !value.UseLoggedInUser && string.IsNullOrWhiteSpace(value.RuntimeUrl))
            return new(false, "missing-auth", "GitHub Copilot provider is enabled, but no backend-owned GitHub token, environment token, logged-in user, or external runtime URL is configured.", null, "none");

        return new(true, "configured", "GitHub Copilot provider is configured.", token, authMode);
    }

    private static string? ResolveToken(AssistantGitHubCopilotOptions value, out string authMode)
    {
        if (!string.IsNullOrWhiteSpace(value.GitHubToken))
        {
            authMode = "configured-token";
            return value.GitHubToken;
        }

        if (!string.IsNullOrWhiteSpace(value.GitHubTokenEnvironmentVariable))
        {
            var token = Environment.GetEnvironmentVariable(value.GitHubTokenEnvironmentVariable);
            if (!string.IsNullOrWhiteSpace(token))
            {
                authMode = $"environment:{value.GitHubTokenEnvironmentVariable}";
                return token;
            }
        }

        if (value.UseLoggedInUser)
        {
            authMode = "logged-in-user";
            return null;
        }

        if (!string.IsNullOrWhiteSpace(value.RuntimeUrl))
        {
            authMode = "external-runtime";
            return null;
        }

        authMode = "none";
        return null;
    }

    private static bool IsValidRuntimeUrl(string runtimeUrl)
    {
        if (int.TryParse(runtimeUrl, out var port))
            return IsValidPort(port);

        if (Uri.TryCreate(runtimeUrl, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https")
            return !string.IsNullOrWhiteSpace(uri.Host) && IsValidPort(uri.Port);

        if (runtimeUrl.Contains("://", StringComparison.Ordinal))
            return false;

        var separator = runtimeUrl.LastIndexOf(':');
        if (separator <= 0 || separator == runtimeUrl.Length - 1)
            return false;

        var host = runtimeUrl[..separator];
        var portText = runtimeUrl[(separator + 1)..];
        return !string.IsNullOrWhiteSpace(host) && int.TryParse(portText, out port) && IsValidPort(port);
    }

    private static bool IsValidPort(int port) => port is > 0 and <= 65535;
}
