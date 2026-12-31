using System.Net;

namespace Elsa.Integrations.Sdk.Delivery;

/// <summary>Sends requests and remembers whether the last one may have had its effect.</summary>
public sealed class DeliveryTracker
{
    /// <summary>Whether the service accepted the last request, or gave no answer that rules it out.</summary>
    public bool MayHaveArrived { get; private set; }

    /// <summary>Whether a client may repeat the last request by itself without going against the author's choice.</summary>
    public bool MayRepeat => MaySendUncertainAgain || !MayHaveArrived;

    internal bool MaySendUncertainAgain { get; set; } = true;

    public async Task<HttpResponseMessage> SendAsync(HttpClient client, HttpRequestMessage request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(client);
        MayHaveArrived = true;
        try
        {
            var response = await client.SendAsync(request, cancellationToken).ConfigureAwait(false);
            // A 5xx, such as a gateway's timeout, can follow after the service did the work. A service that asks to try later didn't.
            MayHaveArrived = (int)response.StatusCode is not (>= 400 and < 500) &&
                !(response.StatusCode == HttpStatusCode.ServiceUnavailable && response.Headers.RetryAfter is not null);
            return response;
        }
        catch (HttpRequestException exception) when (exception.HttpRequestError is HttpRequestError.NameResolutionError
            or HttpRequestError.ConnectionError or HttpRequestError.SecureConnectionError or HttpRequestError.ProxyTunnelError)
        {
            MayHaveArrived = false;
            throw;
        }
    }

    /// <summary>For a service that refuses a request in the body of a successful response.</summary>
    public void MarkRefused() => MayHaveArrived = false;
}
