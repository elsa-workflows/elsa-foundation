using System.Runtime.CompilerServices;
using Elsa.AI.Core.Providers;
using Elsa.AI.Core.Sessions;
using Elsa.AI.Core.Tools;
using Elsa.AI.Core.Turns;

namespace Elsa.AI.Tests;

/// <summary>A second provider identity for registry-conflict tests; it advertises no authoring engine.</summary>
internal sealed class DeterministicWorkflowAssistantProvider : IAssistantProvider
{
    public const string Id = "deterministic-workflow-authoring";
    public string ProviderId => Id;
    public Task<AssistantProviderSession> CreateSessionAsync(AssistantSession session, CancellationToken cancellationToken = default)
        => Task.FromResult(new AssistantProviderSession(session.Id, Id, new Dictionary<string, string>()));
    public async IAsyncEnumerable<AssistantStreamEvent> ContinueTurnAsync(AssistantTurnContext context, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        await Task.Yield();
        yield return new("fixture-message", AssistantStreamEventKind.MessageDelta, "Deterministic fixture response.", null, null, DateTimeOffset.UtcNow, AssistantResultKind.Message);
    }
    public Task<AssistantToolApprovalResult> ApproveToolAsync(AssistantProviderToolApprovalRequest request, CancellationToken cancellationToken = default)
        => Task.FromResult(new AssistantToolApprovalResult(false, "Test fixture has no approval authority."));
    public Task<AssistantProviderDiagnostics> GetDiagnosticsAsync(CancellationToken cancellationToken = default)
        => Task.FromResult(new AssistantProviderDiagnostics(Id, true, "Test fixture", AssistantProviderKind.ProviderSdkBinding,
            [AssistantProviderOperation.Chat, AssistantProviderOperation.Streaming], AssistantProviderRiskProfile.ReadOnly, new Dictionary<string, string>()));
}
