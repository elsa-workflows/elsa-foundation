using System.Text.Json;
using Elsa.Activities;
using Elsa.Activities.Http.Connections;
using Elsa.Activities.Http.Sending;
using Elsa.Integrations.Sdk.Delivery;

namespace Elsa.Integrations.Sdk;

/// <summary>
/// Base for connector activities. v1 is activities only: no host endpoints, hosted services, EF
/// contexts, or other host-integrated features, so the package stays intended to be collectible
/// (#2726 rule 9). Collectible loading is unproven; foundation has no production collectible load
/// path (ADR 0068).
/// </summary>
/// <remarks>
/// Credentials are <c>[ActivityInput(IsCredential = true)]</c> and resolve at activation through
/// foundation <c>ISecretValueResolver</c> (via <c>IRuntimeSecretResolver</c>). This type has
/// no resolver or cache of its own. HTTP connectors take
/// <see cref="IHttpConnectionApplicator"/> and apply a bound <see cref="ConnectionReference"/>
/// at send time. Service connections,
/// <c>[ActivityConnection]</c>, <c>SensitiveValue</c>, <c>ConnectionUnavailable</c>, and the
/// <c>http</c> type (api-key / basic / bearer) are owned by Connections.
/// </remarks>
public abstract class ConnectorActivity<TResult> : Activity<TResult>
{
    // Longer than the connectors wait for a rate limit.
    private static readonly TimeSpan AnswerTimeout = TimeSpan.FromMinutes(2);

    // The engine refuses a completion without a result, but accepts an explicit null.
    private static readonly JsonElement NoResult = JsonSerializer.SerializeToElement<object?>(null);

    protected ConnectorActivity()
    {
    }

    protected ConnectorActivity(IHttpClientFactory httpClientFactory, IHttpConnectionApplicator connectionApplicator)
    {
        ArgumentNullException.ThrowIfNull(httpClientFactory);
        ArgumentNullException.ThrowIfNull(connectionApplicator);
        HttpClientFactory = httpClientFactory;
        ConnectionApplicator = connectionApplicator;
    }

    /// <summary>
    /// The named <see cref="HttpActivityConstants.HttpClientName"/> factory, when the connector
    /// opted into HTTP. Non-HTTP connectors omit the HTTP constructor.
    /// </summary>
    protected IHttpClientFactory? HttpClientFactory { get; }

    /// <summary>
    /// The composed http connection applicator. <c>ActivitiesHttp</c> registers an unbound
    /// default; <c>AddConnectionsWorkflows()</c> and, on the engine host, the <c>HttpConnections</c> feature
    /// replace it. This type does not add a second authenticator or DelegatingHandler on the named client.
    /// </summary>
    protected IHttpConnectionApplicator? ConnectionApplicator { get; }

    protected HttpClient CreateHttpClient()
    {
        if (HttpClientFactory is null)
        {
            throw new InvalidOperationException(
                "Pass IHttpClientFactory to ConnectorActivity to use the named Elsa.Activities.Http client.");
        }

        return HttpClientFactory.CreateClient(HttpActivityConstants.HttpClientName);
    }

    /// <summary>
    /// Applies a bound <see cref="ConnectionReference"/> to <paramref name="request"/> through
    /// the composed <see cref="IHttpConnectionApplicator"/>. Call this after authored headers
    /// so the connection wins.
    /// </summary>
    protected ValueTask ApplyConnectionAsync(
        HttpRequestMessage request,
        ConnectionReference? connection,
        CancellationToken cancellationToken = default)
    {
        if (ConnectionApplicator is null)
        {
            throw new InvalidOperationException(
                "Pass IHttpConnectionApplicator to ConnectorActivity to apply a bound http connection.");
        }

        return ConnectionApplicator.ApplyAsync(request, connection, cancellationToken);
    }

    /// <summary>
    /// Sends a message for a <see cref="BackgroundAttribute">background activity</see>, and follows the author's choice when it is
    /// unclear whether the message was sent. <paramref name="send"/> sends its requests through <paramref name="delivery"/> and
    /// passes on the token it gets, which ends the wait for an answer after <paramref name="timeout"/> (two minutes by default).
    /// </summary>
    protected static async ValueTask<ActivityTransition> DeliverAsync(
        ActivityExecutionContext context,
        UncertainDelivery choice,
        DeliveryTracker delivery,
        Func<CancellationToken, ValueTask<ActivityTransition>> send,
        TimeSpan? timeout = null)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(delivery);
        ArgumentNullException.ThrowIfNull(send);
        delivery.MaySendUncertainAgain = choice == UncertainDelivery.SendAgain;
        if (context.LostAttempts > 0 && choice != UncertainDelivery.SendAgain)
            return Uncertain("An earlier attempt was lost with its host and may have sent the message.");
        using var limited = CancellationTokenSource.CreateLinkedTokenSource(context.CancellationToken);
        limited.CancelAfter(timeout ?? AnswerTimeout);
        try
        {
            return await send(limited.Token).ConfigureAwait(false);
        }
        catch (Exception) when (delivery.MayHaveArrived && choice != UncertainDelivery.SendAgain)
        {
            // A host that stops gives the job back. The next attempt then knows that this one was lost.
            context.CancellationToken.ThrowIfCancellationRequested();
            return Uncertain("The service gave no clear answer and may have accepted the message.");
        }
        catch (OperationCanceledException) when (limited.IsCancellationRequested && !context.CancellationToken.IsCancellationRequested)
        {
            return Fault("Timeout", "The service did not answer in time.");
        }

        ActivityTransition Uncertain(string reason) => choice == UncertainDelivery.ContinueAsUnknown
            ? new(ActivityTransitionKind.Complete, NoResult, DeliveryOutcomes.Unknown)
            : Fault("DeliveryUnknown", reason + " Check whether it arrived before you retry, because a retry sends it again.");
    }
}
