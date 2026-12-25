using Elsa.Activities;
using Elsa.Activities.Http.Connections;
using Elsa.Integrations.Sdk;

namespace Elsa.Integrations.Tests.Support;

[Activity("Tests.SamplePing", Icon = "plug")]
[Version("1.2.3")]
public sealed class SamplePingActivity(IHttpClientFactory httpClientFactory, IHttpConnectionApplicator connectionApplicator)
    : ConnectorActivity<string>(httpClientFactory, connectionApplicator)
{
    [ActivityInput(Tier = InputTier.Optional, Description = "Absolute URL")]
    public string Url { get; set; } = "https://example.com/health";

    [ActivityInput(Key = nameof(Connection), DisplayName = "Connection", Tier = InputTier.Essential)]
    [ActivityConnection(ConnectionType = "http")]
    public ConnectionReference? Connection { get; set; }

    protected override async ValueTask<ActivityTransition> ExecuteAsync(ActivityExecutionContext context)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, Url);
        await ApplyConnectionAsync(request, Connection, context.CancellationToken);
        using var response = await CreateHttpClient().SendAsync(request, context.CancellationToken);
        return Complete(await response.Content.ReadAsStringAsync(context.CancellationToken));
    }
}
