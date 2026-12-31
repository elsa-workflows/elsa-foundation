using System.Net;
using System.Text.Json;
using Elsa.Activities;

namespace Elsa.Integrations.Sdk.Delivery;

/// <summary>Sends requests and remembers whether the last one may have had its effect.</summary>
public sealed class DeliveryTracker
{
    // Include the time connectors may spend waiting after a rate limit.
    private static readonly TimeSpan DefaultAnswerTimeout = TimeSpan.FromMinutes(2);

    // The engine refuses a completion without a result, but accepts an explicit null.
    private static readonly JsonElement NullResult = JsonSerializer.SerializeToElement<object?>(null);

    private bool _maySendAgain = true;

    /// <summary>Whether the service accepted the last request, or gave no answer that rules it out.</summary>
    public bool MayHaveArrived { get; private set; }

    /// <summary>Whether a client may repeat the last request by itself without going against the author's choice.</summary>
    public bool MayRepeat => _maySendAgain || !MayHaveArrived;

    /// <summary>
    /// Applies the author's <paramref name="choice"/> if a background activity cannot confirm delivery.
    /// Use this tracker's <see cref="SendAsync"/> inside <paramref name="send"/> and pass it the supplied token.
    /// The token requests cancellation after <paramref name="timeout"/> (two minutes by default).
    /// </summary>
    public async ValueTask<ActivityTransition> DeliverAsync(
        ActivityExecutionContext context,
        UncertainDelivery choice,
        Func<CancellationToken, ValueTask<ActivityTransition>> send,
        TimeSpan? timeout = null)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(send);

        _maySendAgain = choice == UncertainDelivery.SendAgain;
        if (context.LostAttempts > 0 && !_maySendAgain)
            return Uncertain("An earlier attempt was lost with its host and may have sent the message.");

        using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(context.CancellationToken);
        timeoutSource.CancelAfter(timeout ?? DefaultAnswerTimeout);

        try
        {
            return await send(timeoutSource.Token).ConfigureAwait(false);
        }
        catch (Exception) when (MayHaveArrived && choice != UncertainDelivery.SendAgain)
        {
            // A host that stops gives the job back. The next attempt then knows that this one was lost.
            context.CancellationToken.ThrowIfCancellationRequested();
            return Uncertain("The service gave no clear answer and may have accepted the message.");
        }
        catch (OperationCanceledException) when (timeoutSource.IsCancellationRequested && !context.CancellationToken.IsCancellationRequested)
        {
            return new(ActivityTransitionKind.Fault, Fault: new ActivityFault("Timeout", "The service did not answer in time."));
        }

        ActivityTransition Uncertain(string reason) => choice == UncertainDelivery.ContinueAsUnknown
            ? new(ActivityTransitionKind.Complete, NullResult, DeliveryOutcomes.Unknown)
            : new(ActivityTransitionKind.Fault, Fault: new ActivityFault("DeliveryUnknown",
                reason + " Check whether it arrived before you retry, because a retry sends it again."));
    }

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
