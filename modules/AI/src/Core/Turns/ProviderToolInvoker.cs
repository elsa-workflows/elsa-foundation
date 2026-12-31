using Elsa.AI.Core.Contributions;
using Elsa.AI.Core.Policy;
using Elsa.AI.Core.Tools;

namespace Elsa.AI.Core.Turns;

internal sealed record ToolInvocationAdmission(AssistantToolInvocation? Invocation, AssistantError? Error, bool StopProvider = false);

/// <summary>One foreground dispatch boundary shared by host-driven and delegated provider loops.</summary>
internal sealed class ProviderToolInvoker(IAssistantToolInvoker inner, Func<bool> receiptOnly,
    Func<AssistantToolInvocation, CancellationToken, Task<ToolInvocationAdmission>> beforeDispatch,
    Func<AssistantToolInvocation, AssistantToolResult, CancellationToken, Task<AssistantError?>> admit,
    Action<AssistantContributionException> fail, Action<AssistantError> stop) : IAssistantToolInvoker
{
    // The SDK may request concurrent calls. Serialize their effect/admission transitions; this
    // turn-owned gate never creates a WaitHandle and is not disposed beneath an active callback.
    private readonly SemaphoreSlim _gate = new(1, 1);

    public async Task<AssistantToolDispatch> DispatchAsync(AssistantToolInvocation invocation, AssistantPolicy policy, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (receiptOnly()) return AssistantToolDispatch.Denied(new("assistant.turn.receipt_only", "The observed effect is recorded; this continuation cannot acquire another tool operation.", 403));
            ToolInvocationAdmission current;
            try { current = await beforeDispatch(invocation, cancellationToken); }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
            catch (AssistantContributionException expected) when (expected.InnerException is null)
            {
                current = new(null, new("assistant.tool.admission_unavailable", "Current tool admission could not be established.", 503), true);
            }
            catch (Exception cause)
            {
                fail(cause as AssistantContributionException ?? new AssistantContributionException(
                    $"Assistant disclosure 'admit-tool' for session '{invocation.SessionId}' could not be established.", cause));
                current = new(null, new("assistant.tool.admission_unavailable", "Current tool admission could not be established.", 503), true);
            }
            if (current.Error is { } refusal)
            {
                if (!current.StopProvider) return AssistantToolDispatch.Denied(refusal);
                stop(refusal);
                throw new OperationCanceledException("Provider disclosure stopped before tool dispatch.", cancellationToken);
            }
            invocation = current.Invocation!;
            AssistantToolDispatch dispatch;
            try { dispatch = await inner.DispatchAsync(invocation, policy, cancellationToken); }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
            catch (Exception cause)
            {
                fail(cause as AssistantContributionException ?? new AssistantContributionException(
                    $"Assistant disclosure 'dispatch-tool' for session '{invocation.SessionId}' could not complete.", cause));
                stop(new("assistant.tool.admission_unavailable", "The current tool operation could not complete safely.", 503));
                throw new OperationCanceledException("Provider disclosure stopped during tool dispatch.", cancellationToken);
            }
            if (dispatch.Outcome == AssistantToolDispatchOutcome.Executed && dispatch.Result is { } result)
            {
                AssistantError? denied;
                try { denied = await admit(invocation, result, cancellationToken); }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
                catch (AssistantContributionException expected) when (expected.InnerException is null)
                {
                    denied = new("assistant.result.disclosure_unavailable", "The observed outcome could not retain complete disclosure provenance. Its effect is retained and will not be repeated.", 503);
                }
                catch (Exception cause)
                {
                    fail(cause as AssistantContributionException ?? new AssistantContributionException(
                        $"Assistant disclosure 'admit-result' for session '{invocation.SessionId}' could not be established.", cause));
                    denied = new("assistant.result.disclosure_unavailable", "The observed outcome could not be admitted for provider disclosure. Its effect is retained and will not be repeated.", 503);
                }
                if (denied is not null)
                {
                    stop(denied);
                    throw new OperationCanceledException("Provider disclosure stopped; the observed effect remains recorded.", cancellationToken);
                }
            }
            return dispatch;
        }
        finally { _gate.Release(); }
    }
}
