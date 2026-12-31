using Microsoft.Extensions.AI;

namespace Elsa.AI.GitHubCopilot;

public interface IGitHubCopilotClientFactory
{
    IGitHubCopilotClient Create(GitHubCopilotClientRequest request);
}

public interface IGitHubCopilotClient : IAsyncDisposable
{
    Task StartAsync(CancellationToken cancellationToken);

    Task PingAsync(CancellationToken cancellationToken);

    Task<IReadOnlyCollection<string>> ListModelsAsync(CancellationToken cancellationToken);

    Task<IGitHubCopilotSession> CreateSessionAsync(GitHubCopilotSessionRequest request, CancellationToken cancellationToken);

    Task<IGitHubCopilotSession> ResumeSessionAsync(GitHubCopilotSessionRequest request, CancellationToken cancellationToken);
}

public interface IGitHubCopilotSession : IAsyncDisposable
{
    string SessionId { get; }

    string? WorkspacePath { get; }

    /// <summary>Sends one prompt and streams what it causes. Cancelling stops the work in the SDK, not only the stream.</summary>
    IAsyncEnumerable<GitHubCopilotStreamEvent> SendAsync(string prompt, CancellationToken cancellationToken);
}

public sealed record GitHubCopilotClientRequest(
    string? GitHubToken,
    bool UseLoggedInUser,
    string? RuntimeUrl,
    string? RuntimeConnectionToken,
    string? BaseDirectory,
    string? WorkingDirectory)
{
    /// <summary>Trusted server tenant partition, never a model or Studio argument.</summary>
    public string? TenantId { get; init; }
}

public sealed record GitHubCopilotSessionRequest(
    string SessionId,
    string? Model,
    string? ReasoningEffort,
    bool Streaming,
    string? SystemMessage,
    IReadOnlyCollection<string> AvailableTools,
    IReadOnlyCollection<string> ExcludedTools,
    IReadOnlyCollection<AIFunction>? CustomTools = null);

public enum GitHubCopilotStreamEventKind
{
    Started,
    MessageDelta,
    ToolExecutionStarted,
    ToolExecutionCompleted,
    Completed,
    Error
}

public sealed record GitHubCopilotStreamEvent(
    GitHubCopilotStreamEventKind Kind,
    string? Content = null,
    string? ErrorCode = null,
    string? ErrorMessage = null,
    string? ToolCallId = null,
    string? ToolName = null,
    bool? Success = null);
