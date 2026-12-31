using Elsa.AI.Core.Providers;
using Elsa.AI.Core.Turns;
using static Elsa.AI.Core.Providers.AssistantProviderPrimitives;

namespace Elsa.AI.GitHubCopilot;

/// <summary>Turns SDK failures into provider errors that hold none of this provider's secrets.</summary>
internal sealed class GitHubCopilotErrors(AssistantGitHubCopilotOptions options)
{
    /// <summary>The turn ended because the SDK failed.</summary>
    public AssistantStreamEvent TurnFailed(Exception error) => Error("assistant.provider.github_copilot.turn_failed", Redact(error), 502);

    /// <summary>The SDK reported an error, or the model answered with one.</summary>
    public AssistantStreamEvent Reported(string? code, string fallbackCode, string? message) => Error(Redact(code ?? fallbackCode), Redact(message), 502);

    public string Redact(Exception ex)
        => Redact(string.IsNullOrWhiteSpace(ex.Message) ? ex.GetType().Name : ex.Message);

    // Redacts every secret this provider holds — the configured token, the runtime-connection token, and
    // the environment-variable token — falling back to a fixed, secret-free diagnostic when the message is
    // blank.
    public string Redact(string? message)
    {
        var environmentToken = string.IsNullOrWhiteSpace(options.GitHubTokenEnvironmentVariable)
            ? null
            : Environment.GetEnvironmentVariable(options.GitHubTokenEnvironmentVariable);
        return AssistantLogRedaction.Redact(
            message,
            [options.GitHubToken, options.RuntimeConnectionToken, environmentToken],
            "GitHub Copilot SDK call failed.");
    }
}
