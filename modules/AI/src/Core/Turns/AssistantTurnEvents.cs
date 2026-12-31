using Elsa.AI.Core.Contributions;
using static Elsa.AI.Core.AssistantIds;

namespace Elsa.AI.Core.Turns;

/// <summary>The stream events a turn reports itself, as opposed to those of its provider.</summary>
internal static class AssistantTurnEvents
{
    public static AssistantStreamEvent Lifecycle(AssistantStreamEventKind kind, object? payload, string? proposalId = null) => new(NewId(), kind, null, proposalId, null, DateTimeOffset.UtcNow, null, payload);

    /// <summary>A recorded refusal, passed through whole so its details (such as a session limit) reach the caller.</summary>
    public static AssistantStreamEvent Error(AssistantError error) => new(NewId(), AssistantStreamEventKind.Error, null, null, error, DateTimeOffset.UtcNow, AssistantResultKind.Error);

    public static AssistantStreamEvent Error(string code, string message, int status) => new(NewId(), AssistantStreamEventKind.Error, null, null, new(code, message, status), DateTimeOffset.UtcNow, AssistantResultKind.Error);
}
