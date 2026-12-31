using Elsa.AI.Core.Context;
using Elsa.AI.Core.Contributions;
using Elsa.AI.Core.Sessions;
using Elsa.AI.Core.Tools;

namespace Elsa.AI.Core.Turns;

internal sealed record PreparedAssistantTurn(AssistantMessage? Source, IReadOnlyList<AssistantTurnMessage> History,
    IReadOnlyList<AssistantToolResult> PendingResults, int StartStep, IReadOnlyCollection<AssistantContextAttachment> Context, bool IsContinuation, AssistantStreamEvent? Error)
{
    public bool KeepPause { get; init; }
    public IReadOnlyCollection<AssistantContributionDiagnostic> Diagnostics { get; init; } = [];
    public IReadOnlyList<AssistantToolResult> DisclosureResults { get; init; } = [];
    public IReadOnlyList<AssistantDisclosureSnapshot> DisclosureHistory { get; init; } = [];
    public static PreparedAssistantTurn Fail(AssistantStreamEvent error) => new(null, [], [], 0, [], false, error);
}
