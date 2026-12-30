namespace Elsa.PacedCalls.Core;

/// <summary>
/// Implement this on an <see cref="IPacedCallHandler"/> when the endpoint can tell what became of an earlier attempt. A call
/// that may have arrived is then looked up, and sent again only when it certainly isn't there.
/// </summary>
public interface IPacedCallLookup
{
    /// <summary>
    /// The result of an earlier attempt, or <c>null</c> when the endpoint certainly doesn't have the call. When the lookup itself
    /// fails, throw or return <see cref="CallResult.Unknown"/>: the call is looked up again later. The lookup and the call that
    /// may follow share <see cref="PacedEndpoint.CallTimeout"/>.
    /// </summary>
    /// <remarks>
    /// An endpoint that shows a call only after a while can answer "not there" too early. Give <see cref="PacedEndpoint.RetryDelay"/>
    /// more time than that. For the same reason <see cref="IPacedCallHandler.SendAsync"/> must really stop when its token is
    /// cancelled: a call that still leaves after that can follow a lookup that didn't find it.
    /// </remarks>
    Task<CallResult?> FindAsync(PacedCall call, CancellationToken cancellationToken);
}
