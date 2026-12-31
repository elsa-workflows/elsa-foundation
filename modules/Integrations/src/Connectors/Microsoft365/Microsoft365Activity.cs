using Elsa.Activities;
using Elsa.Activities.Http.Connections;
using Elsa.Integrations.Sdk;
using Elsa.Integrations.Sdk.Delivery;

namespace Elsa.Integrations.Connectors.Microsoft365;

public abstract class Microsoft365Activity<TResult> : ConnectorActivity<TResult>
{
    private readonly ConnectorRetryPolicy _retry;

    protected Microsoft365Activity(
        IHttpClientFactory httpClientFactory,
        IHttpConnectionApplicator connectionApplicator,
        ConnectorRetryPolicy? retryPolicy = null)
        : base(httpClientFactory, connectionApplicator)
    {
        _retry = retryPolicy ?? new ConnectorRetryPolicy();
    }

    [ActivityInput(Key = nameof(Connection), DisplayName = "Connection", Tier = InputTier.Essential)]
    [ActivityConnection(ConnectionType = "http")]
    public ConnectionReference? Connection { get; set; }

    [ActivityInput(
        Key = nameof(GraphBaseUrl),
        DisplayName = "Graph base URL",
        Tier = InputTier.Optional,
        Description = "Microsoft Graph host. Default https://graph.microsoft.com. Use the national-cloud Graph URL when the Entra tenant is not commercial.")]
    public string? GraphBaseUrl { get; set; }

    internal Microsoft365UploadOptions Upload { get; set; } = Microsoft365UploadOptions.Default;

    internal Microsoft365ApiClient CreateClient() =>
        new(CreateHttpClient(), ApplyConnectionAsync, ResolveGraphBaseUri(), _retry, Upload);

    internal static ActivityTransition GraphFault(Microsoft365ApiException exception) =>
        new(ActivityTransitionKind.Fault, Fault: new ActivityFault(exception.Code, exception.Message, exception.IsRetryable));

    private Uri ResolveGraphBaseUri()
    {
        var raw = string.IsNullOrWhiteSpace(GraphBaseUrl) ? Microsoft365Api.DefaultBaseUrl : GraphBaseUrl.Trim();
        if (!Uri.TryCreate(raw, UriKind.Absolute, out var uri)
            || !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            throw new Microsoft365ApiException(
                Microsoft365ErrorCodes.InvalidInput,
                "Graph base URL must be an https URL.");
        }

        return uri;
    }
}
