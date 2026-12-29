using Elsa.Activities;
using Elsa.Activities.Http.Connections;
using Elsa.Integrations.Sdk;
using Microsoft.Extensions.Logging;

namespace Elsa.Integrations.Connectors.Slack;

public abstract class SlackActivity<TResult> : ConnectorActivity<TResult>
{
    private readonly ILoggerFactory _loggerFactory;

    protected SlackActivity(
        IHttpClientFactory httpClientFactory,
        IHttpConnectionApplicator connectionApplicator,
        ILoggerFactory loggerFactory)
        : base(httpClientFactory, connectionApplicator)
    {
        ArgumentNullException.ThrowIfNull(loggerFactory);
        _loggerFactory = loggerFactory;
    }

    [ActivityInput(Key = nameof(Connection), DisplayName = "Connection", Tier = InputTier.Essential)]
    [ActivityConnection(ConnectionType = "http")]
    public ConnectionReference? Connection { get; set; }

    internal SlackRetryOptions Retry { get; set; } = SlackRetryOptions.Default;

    internal SlackApiClient CreateClient() =>
        new(CreateHttpClient(), ApplyConnectionAsync, _loggerFactory.CreateLogger<SlackApiClient>(), Retry);

    internal static ActivityTransition SlackFault(SlackApiException exception) =>
        new(ActivityTransitionKind.Fault, Fault: new ActivityFault(exception.Code, exception.Message, exception.IsRetryable));
}
