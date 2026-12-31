namespace Elsa.PacedCalls.Core;

/// <summary>Sends the calls to one endpoint. Each attempt gets a service scope and a handler of its own.</summary>
public interface IPacedCallHandler
{
    /// <summary>
    /// Sends the call once and says what came back. Don't retry here: the module does, within the limits of the endpoint.
    /// An exception counts as <see cref="CallResultKind.Unknown"/>, so return <see cref="CallResult.Unavailable"/> when the
    /// endpoint certainly did nothing with the call.
    /// </summary>
    /// <param name="call">Send <see cref="PacedCall.Id"/> along when the endpoint can recognize a repeated call by it.</param>
    /// <param name="cancellationToken">Ends the attempt after <see cref="PacedEndpoint.CallTimeout"/>.</param>
    Task<CallResult> SendAsync(PacedCall call, CancellationToken cancellationToken);
}
