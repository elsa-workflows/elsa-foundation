using Elsa.Activities;
using Elsa.Activities.Http.Connections;
using Elsa.Integrations.Sdk;

namespace Company.Connector.Activities;

[Activity("Company.Connector.Ping", Icon = "plug")]
[Version("1.0.0")]
public sealed class Ping(IHttpClientFactory httpClientFactory, IHttpConnectionApplicator connectionApplicator)
    : ConnectorActivity<string>(httpClientFactory, connectionApplicator)
{
    [ActivityInput(Key = nameof(Connection), DisplayName = "Connection", Tier = InputTier.Essential)]
    [ActivityConnection(ConnectionType = "http")]
    public ConnectionReference? Connection { get; set; }

    [ActivityInput(Tier = InputTier.Essential)]
    public string Url { get; set; } = "https://example.com/health";

    protected override async ValueTask<ActivityTransition> ExecuteAsync(ActivityExecutionContext context)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, Url);
        await ApplyConnectionAsync(request, Connection, context.CancellationToken);
        using var response = await CreateHttpClient().SendAsync(request, context.CancellationToken);
        return Complete(await response.Content.ReadAsStringAsync(context.CancellationToken));
    }
}
