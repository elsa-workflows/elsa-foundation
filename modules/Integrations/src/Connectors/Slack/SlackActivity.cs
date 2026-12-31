using Elsa.Activities;
using Elsa.Activities.Http.Connections;
using Elsa.Integrations.Sdk;
using Elsa.Integrations.Sdk.Delivery;
using Microsoft.Extensions.Logging;

namespace Elsa.Integrations.Connectors.Slack;

public abstract class SlackActivity<TResult> : ConnectorActivity<TResult>
{
    private readonly ILoggerFactory _loggerFactory;
    private readonly ConnectorRetryPolicy _retry;

    protected SlackActivity(
        IHttpClientFactory httpClientFactory,
        IHttpConnectionApplicator connectionApplicator,
        ILoggerFactory loggerFactory,
        ConnectorRetryPolicy? retryPolicy = null)
        : base(httpClientFactory, connectionApplicator)
    {
        _retry = retryPolicy ?? new ConnectorRetryPolicy();
        ArgumentNullException.ThrowIfNull(loggerFactory);
        _loggerFactory = loggerFactory;
    }

    [ActivityInput(Key = nameof(Connection), DisplayName = "Connection", Tier = InputTier.Essential)]
    [ActivityConnection(ConnectionType = "http")]
    public ConnectionReference? Connection { get; set; }

    internal SlackApiClient CreateClient() =>
        new(CreateHttpClient(), ApplyConnectionAsync, _loggerFactory.CreateLogger<SlackApiClient>(), _retry);

    internal static ActivityTransition SlackFault(SlackApiException exception) =>
        new(ActivityTransitionKind.Fault, Fault: new ActivityFault(exception.Code, exception.Message, exception.IsRetryable));
}
