using System.Text.Json.Nodes;
using Elsa.Activities;
using Elsa.Activities.Http.Connections;
using Elsa.Integrations.Sdk.Delivery;
using Microsoft.Extensions.Logging;

namespace Elsa.Integrations.Connectors.Slack.Activities;

[Activity("Slack.LookupChannel", Icon = "search")]
[Version("1.0.1")]
public sealed class LookupChannel(
    IHttpClientFactory httpClientFactory,
    IHttpConnectionApplicator connectionApplicator,
    ILoggerFactory loggerFactory,
    ConnectorRetryPolicy? retryPolicy = null)
    : SlackActivity<SlackChannel>(httpClientFactory, connectionApplicator, loggerFactory, retryPolicy)
{
    [ActivityInput(Key = nameof(ChannelId), DisplayName = "Channel id", Tier = InputTier.Essential)]
    [Required]
    public string ChannelId { get; set; } = "";

    protected override async ValueTask<ActivityTransition> ExecuteAsync(ActivityExecutionContext context)
    {
        try
        {
            var body = new JsonObject { ["channel"] = ChannelId };
            var root = await CreateClient()
                .PostFormAsync(SlackApi.ConversationInfo, body, Connection, context.CancellationToken)
                .ConfigureAwait(false);
            var channel = root.TryGetProperty("channel", out var element)
                ? SlackJson.Deserialize<SlackChannel>(element) ?? new SlackChannel()
                : new SlackChannel();
            return Complete(channel);
        }
        catch (SlackApiException exception)
        {
            return SlackFault(exception);
        }
    }
}
