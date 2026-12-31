using Elsa.PacedCalls.Core;
using Microsoft.AspNetCore.Http;

namespace Elsa.PacedCalls.Api.WaitingCalls;

internal static class CallChangeExtensions
{
    public static void ThrowUnlessChanged(this CallChange change, string id)
    {
        if (change.Status == CallChangeStatus.NotFound)
            throw new PacedCallsApiException(StatusCodes.Status404NotFound, $"There is no call '{id}', or its workflow has its result already.");
        if (change.Status == CallChangeStatus.NotWaiting)
            throw new PacedCallsApiException(StatusCodes.Status409Conflict, $"The call '{id}' is under way or has a result, so it can't be changed.");
    }
}
