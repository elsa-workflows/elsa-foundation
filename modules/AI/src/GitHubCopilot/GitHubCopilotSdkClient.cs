using GitHub.Copilot;
using GitHub.Copilot.Rpc;
using Microsoft.Extensions.AI;

namespace Elsa.AI.GitHubCopilot;

internal sealed class GitHubCopilotSdkClient(CopilotClient client) : IGitHubCopilotClient
{
    public Task StartAsync(CancellationToken cancellationToken) => client.StartAsync(cancellationToken);

    public async Task PingAsync(CancellationToken cancellationToken) => _ = await client.PingAsync("elsa", cancellationToken);

    public async Task<IReadOnlyCollection<string>> ListModelsAsync(CancellationToken cancellationToken)
    {
        var models = await client.ListModelsAsync(cancellationToken);
        return models.Select(x => x.Id).Where(x => !string.IsNullOrWhiteSpace(x)).ToList();
    }

    public async Task<IGitHubCopilotSession> CreateSessionAsync(GitHubCopilotSessionRequest request, CancellationToken cancellationToken)
    {
        var session = await client.CreateSessionAsync(BuildConfig(request), cancellationToken);
        return new GitHubCopilotSdkSession(session);
    }

    public async Task<IGitHubCopilotSession> ResumeSessionAsync(GitHubCopilotSessionRequest request, CancellationToken cancellationToken)
    {
        var session = await client.ResumeSessionAsync(request.SessionId, BuildResumeConfig(request), cancellationToken);
        return new GitHubCopilotSdkSession(session);
    }

    public ValueTask DisposeAsync() => client.DisposeAsync();

    internal static SessionConfig BuildConfig(GitHubCopilotSessionRequest request)
    {
        var config = new SessionConfig
        {
            SessionId = request.SessionId
        };

        ApplyConfig(config, request);
        return config;
    }

    internal static ResumeSessionConfig BuildResumeConfig(GitHubCopilotSessionRequest request)
    {
        var config = new ResumeSessionConfig();
        ApplyConfig(config, request);
        return config;
    }

    private static void ApplyConfig(SessionConfigBase config, GitHubCopilotSessionRequest request)
    {
        if (!string.IsNullOrWhiteSpace(request.Model))
            config.Model = request.Model;
        config.ReasoningEffort = request.ReasoningEffort;
        config.Streaming = request.Streaming;
        config.AvailableTools = request.AvailableTools.ToList();
        config.ExcludedTools = request.ExcludedTools.ToList();
        var currentTools = (request.CustomTools ?? []).Where(tool =>
            request.AvailableTools.Contains(tool.Name, StringComparer.Ordinal) &&
            !request.ExcludedTools.Any(excluded => excluded == tool.Name || excluded == "custom:" + tool.Name || excluded == "custom:*"))
            .ToArray();
        if (currentTools.Length > 0)
        {
            // Tools backed by an AIFunction are auto-invoked by the harness during the turn.
            config.Tools = currentTools.Cast<AIFunctionDeclaration>().ToList();
        }
        var currentNames = currentTools.Select(tool => tool.Name).ToHashSet(StringComparer.Ordinal);
        // This approves entry into an installed callback, never an effect. The callback still
        // executes through Elsa's current host policy, native authority and review-aware invoker.
        config.OnPermissionRequest = (permission, invocation) => Task.FromResult(invocation.SessionId == request.SessionId &&
            permission is PermissionRequestCustomTool custom && currentNames.Contains(custom.ToolName)
                ? PermissionDecision.ApproveOnce()
                : PermissionDecision.Reject("Only current installed Elsa tool callbacks may enter the guarded invoker."));

        if (!string.IsNullOrWhiteSpace(request.SystemMessage))
        {
            config.SystemMessage = new SystemMessageConfig
            {
                Mode = SystemMessageMode.Append,
                Content = request.SystemMessage
            };
        }
    }
}
