using System.Runtime.ExceptionServices;

namespace Elsa.AI.Core.Turns;

internal sealed class TrackedProviderEnumerator(IAsyncEnumerator<AssistantStreamEvent> inner, AssistantTurnBoundary boundary,
    CancellationToken token) : IAsyncEnumerator<AssistantStreamEvent>
{
    public AssistantStreamEvent Current => boundary.Call("read-provider-event", () => inner.Current, token);
    public ValueTask<bool> MoveNextAsync() => new(boundary.CallAsync("advance-provider", async () => await inner.MoveNextAsync(), token));
    public async ValueTask DisposeAsync()
    {
        try { await boundary.CallAsync("dispose-provider", async () => await inner.DisposeAsync(), token); }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // Cancellation during teardown is expected, but must not replace a retained
            // infrastructure cause from the provider/callback that initiated teardown.
            if (boundary.Failure is { } failure) ExceptionDispatchInfo.Capture(failure).Throw();
        }
    }
}
