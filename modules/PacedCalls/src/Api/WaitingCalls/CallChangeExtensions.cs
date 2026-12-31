using Elsa.PacedCalls.Core;
using Microsoft.AspNetCore.Http;

namespace Elsa.PacedCalls.Api.WaitingCalls;

internal static class CallChangeExtensions
{
    /// <summary>The call that was changed, or the reason why it wasn't.</summary>
    public static WaitingCall ChangedCall(this CallChange change, string id) => change switch
    {
        { Status: CallChangeStatus.Changed, Call: { } call } => call,
        { Status: CallChangeStatus.NotWaiting } => throw new PacedCallsApiException(StatusCodes.Status409Conflict,
            $"The call '{id}' is under way or has a result, so it can't be changed."),
        _ => throw new PacedCallsApiException(StatusCodes.Status404NotFound, $"There is no call '{id}', or its workflow has its result already.")
    };
}
