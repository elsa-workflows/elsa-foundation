namespace Elsa.AI.Core.Sessions;

/// <summary>Why a cancelled message stopped (<see cref="Core.Sessions.AssistantMessage.StatusReason"/>).</summary>
internal static class AssistantMessageStatusReasons
{
    /// <summary>The process stopped while the prompt's turn was streaming.</summary>
    public const string Interrupted = "interrupted";
    /// <summary>The owner withdrew a prompt that never started.</summary>
    public const string Withdrawn = "withdrawn";
    /// <summary>The owner stopped the running turn.</summary>
    public const string UserStop = "user-stop";
}
