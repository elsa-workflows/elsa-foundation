using System.Security.Cryptography;
using System.Text;
using GitHub.Copilot;
using Microsoft.Extensions.Logging;

namespace Elsa.AI.GitHubCopilot;

internal sealed class GitHubCopilotSdkClientFactory(ILoggerFactory loggerFactory) : IGitHubCopilotClientFactory
{
    public IGitHubCopilotClient Create(GitHubCopilotClientRequest request)
        => new GitHubCopilotSdkClient(new CopilotClient(BuildOptions(request)));

    internal CopilotClientOptions BuildOptions(GitHubCopilotClientRequest request)
    {
        var options = new CopilotClientOptions
        {
            // Server integrations expose only the installed, policy-guarded assistant tools. Empty
            // mode also disables ambient instructions, skills, plugins, memory and environment.
            Mode = CopilotClientMode.Empty,
            GitHubToken = request.GitHubToken,
            UseLoggedInUser = request.UseLoggedInUser,
            BaseDirectory = StateDirectory(request),
            WorkingDirectory = request.WorkingDirectory,
            Logger = loggerFactory.CreateLogger<CopilotClient>()
        };

        if (!string.IsNullOrWhiteSpace(request.RuntimeUrl))
            options.Connection = RuntimeConnection.ForUri(request.RuntimeUrl, request.RuntimeConnectionToken);

        return options;
    }

    internal static string StateDirectory(GitHubCopilotClientRequest request)
    {
        var root = Path.GetFullPath(request.BaseDirectory ?? Path.Combine(Path.GetTempPath(), "elsa-assistant-copilot"));
        // Hash the trusted tenant so neither path syntax nor raw identifiers become filesystem names.
        // Elsa still enforces exact actor/session ownership before any SDK resume.
        if (request.TenantId is null) return Path.Combine(root, "diagnostics");
        if (string.IsNullOrWhiteSpace(request.TenantId))
            throw new ArgumentException("Session work requires a trusted tenant identity.", nameof(request));
        var partition = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(request.TenantId)));
        return Path.Combine(root, "tenants", partition);
    }
}
