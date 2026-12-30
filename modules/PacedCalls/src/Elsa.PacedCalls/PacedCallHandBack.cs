using System.Text.Json;
using Elsa.Activities;
using Elsa.PacedCalls.Core;
using Elsa.Serialization.Core;

namespace Elsa.PacedCalls;

/// <summary>Hands results back to their workflows. Offering one twice is harmless: its workflow takes over an event with the same id once.</summary>
internal sealed class PacedCallHandBack(IWorkflowWaits waits, IWorkflowEvents events, TimeProvider time)
{
    private const int OpeningLooks = 20;
    private static readonly TimeSpan OpeningDelay = TimeSpan.FromMilliseconds(100);
    private static readonly TimeSpan KeepEvent = TimeSpan.FromMinutes(1);

    /// <summary>Offers the result of a finished call. Returns whether the call can be removed, because its workflow has the result or has ended.</summary>
    public async Task<bool> OfferAsync(PacedCall call, CancellationToken cancellationToken)
    {
        var wait = await waits.FindAsync(call.RunId, call.WaitId, cancellationToken);
        if (wait.State == WaitState.Resumed && wait.EventId == call.Id)
        {
            await waits.AcknowledgeAsync(call.RunId, call.WaitId, call.Id, cancellationToken);
            wait = await waits.FindAsync(call.RunId, call.WaitId, cancellationToken);
        }
        if (wait.State == WaitState.Live)
        {
            var result = new PacedCallResult(call.Outcome!.Value, call.Response, call.Reason, call.Attempt, call.MayHaveArrived);
            await events.PublishAsync(SendPacedCall.EventKey(call.Id), JsonSerializer.SerializeToElement(result, JsonBaseline.Options),
                new(call.Id, KeepEvent), cancellationToken);
        }
        return wait.State == WaitState.Gone;
    }

    /// <summary>
    /// Offers a result that just came in. A quick endpoint can answer before the workflow has noted that its call was
    /// handed over, so this gives the workflow a moment. After that, the regular offers go on.
    /// </summary>
    public async Task<bool> OfferNewAsync(PacedCall call)
    {
        for (var look = 0; look < OpeningLooks && (await waits.FindAsync(call.RunId, call.WaitId)).State == WaitState.Opening; look++)
            await Task.Delay(OpeningDelay, time);
        return await OfferAsync(call, CancellationToken.None);
    }

    /// <summary>Whether the workflow still waits for the result of a call that has none yet.</summary>
    public async Task<bool> IsWantedAsync(PacedCall call, CancellationToken cancellationToken) =>
        (await waits.FindAsync(call.RunId, call.WaitId, cancellationToken)).State is not (WaitState.Gone or WaitState.Resumed);
}
