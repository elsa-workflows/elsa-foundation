using Elsa.AI.Core;
using Elsa.AI.Core.Tools;
using Elsa.AI.Core.Turns;
using static Elsa.AI.Core.Providers.AssistantProviderPrimitives;

namespace Elsa.AI.GitHubCopilot;

/// <summary>
/// Maps what the SDK reports during one turn that Copilot drives itself. Elsa's own tools report through
/// <see cref="ObservingToolInvoker"/>, so of those only a failed transport is passed on.
/// </summary>
internal sealed class GitHubCopilotHarnessEvents(IReadOnlySet<string> customToolNames, GitHubCopilotErrors errors)
{
    private readonly Dictionary<string, string> _toolNames = new(StringComparer.Ordinal);

    public AssistantStreamEvent? Map(GitHubCopilotStreamEvent raw)
    {
        switch (raw.Kind)
        {
            case GitHubCopilotStreamEventKind.MessageDelta:
                return new(NewId(), AssistantStreamEventKind.MessageDelta, raw.Content, null, null, DateTimeOffset.UtcNow, AssistantResultKind.Message);
            case GitHubCopilotStreamEventKind.ToolExecutionStarted:
            {
                var name = raw.ToolName ?? "tool";
                if (!string.IsNullOrEmpty(raw.ToolCallId))
                    _toolNames[raw.ToolCallId] = name;
                if (customToolNames.Contains(name)) return null;
                return new(NewId(), AssistantStreamEventKind.ToolCallStarted, null, raw.ToolCallId, null, DateTimeOffset.UtcNow, null, new AssistantToolCallRequest(raw.ToolCallId ?? NewId(), name, string.Empty, AssistantRisk.ReadOnly, false));
            }
            case GitHubCopilotStreamEventKind.ToolExecutionCompleted:
            {
                var name = raw.ToolCallId is not null && _toolNames.TryGetValue(raw.ToolCallId, out var resolved) ? resolved : raw.ToolName ?? "tool";
                var succeeded = raw.Success ?? string.IsNullOrEmpty(raw.ErrorMessage);
                if (customToolNames.Contains(name) && succeeded) return null;
                var summary = customToolNames.Contains(name)
                    ? "Tool function transport failed: " + errors.Redact(raw.ErrorMessage ?? "SDK execution failed.")
                    : succeeded ? "Tool completed." : errors.Redact(raw.ErrorMessage ?? "Tool failed.");
                return new(NewId(), AssistantStreamEventKind.ToolCallCompleted, null, raw.ToolCallId, null, DateTimeOffset.UtcNow, null, new AssistantToolCallOutcome(raw.ToolCallId ?? string.Empty, name, succeeded, summary));
            }
            case GitHubCopilotStreamEventKind.Error:
                return errors.Reported(raw.ErrorCode, "assistant.provider.github_copilot.sdk_error", raw.ErrorMessage ?? "GitHub Copilot stream failed.");
            default:
                return null;
        }
    }
}
