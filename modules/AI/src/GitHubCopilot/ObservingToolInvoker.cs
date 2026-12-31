using System.Threading.Channels;
using Elsa.AI.Core.Policy;
using Elsa.AI.Core.Tools;
using Elsa.AI.Core.Turns;
using static Elsa.AI.Core.Providers.AssistantProviderPrimitives;

namespace Elsa.AI.GitHubCopilot;

/// <summary>
/// Reports the start and outcome of each call to one of Elsa's tools. Each function closes over its own descriptor.
/// Outcomes use invocation IDs, never name-based correlation.
/// </summary>
internal sealed class ObservingToolInvoker(IAssistantToolInvoker inner, AssistantToolDescriptor descriptor, ChannelWriter<AssistantStreamEvent> writer) : IAssistantToolInvoker
{
    public async Task<AssistantToolDispatch> DispatchAsync(AssistantToolInvocation invocation, AssistantPolicy policy, CancellationToken cancellationToken = default)
    {
        writer.TryWrite(new(NewId(), AssistantStreamEventKind.ToolCallStarted, null, null, null, DateTimeOffset.UtcNow, null,
            new AssistantToolCallRequest(invocation.ToolCallId, invocation.ToolName, string.Empty, descriptor.Risk,
                descriptor.Mutability == AssistantToolMutability.Mutating && policy.RequiresApprovalForMutations)));
        var dispatch = await inner.DispatchAsync(invocation, policy, cancellationToken);
        if (dispatch.Outcome != AssistantToolDispatchOutcome.ProposalCreated)
        {
            // Match the ordinary orchestrator: refusal is a semantic result, not an SDK transport exception.
            var result = dispatch.Result ?? new AssistantToolResult(invocation.ToolCallId, invocation.ToolName, false, dispatch.Error?.Message ?? "Tool refused.");
            writer.TryWrite(new(NewId(), AssistantStreamEventKind.ToolCallCompleted, null, null, null, DateTimeOffset.UtcNow, null,
                new AssistantToolCallOutcome(invocation.ToolCallId, invocation.ToolName, result.Succeeded, result.Content, result)));
            writer.TryWrite(new(NewId(), AssistantStreamEventKind.ContributedResult, result.Content, null, null, DateTimeOffset.UtcNow, AssistantResultKind.ModuleResult, result));
        }
        return dispatch;
    }
}
