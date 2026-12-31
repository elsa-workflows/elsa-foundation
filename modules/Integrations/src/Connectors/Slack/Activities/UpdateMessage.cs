using Elsa.Activities;
using Elsa.Activities.Http.Connections;
using Elsa.Integrations.Sdk.Delivery;
using Microsoft.Extensions.Logging;

namespace Elsa.Integrations.Connectors.Slack.Activities;

[Activity("Slack.UpdateMessage", Icon = "pencil")]
[Version("1.0.1")]
[RefusesSecretBinding(nameof(Text), SecretBindingRefusalReason.EchoedToOutput)]
[RefusesSecretBinding(nameof(Blocks), SecretBindingRefusalReason.EchoedToOutput)]
public sealed class UpdateMessage(
    IHttpClientFactory httpClientFactory,
    IHttpConnectionApplicator connectionApplicator,
    ILoggerFactory loggerFactory,
    ConnectorRetryPolicy? retryPolicy = null)
    : SlackActivity<SlackMessageResult>(httpClientFactory, connectionApplicator, loggerFactory, retryPolicy)
{
    [ActivityInput(Tier = InputTier.Essential)]
    [Required]
    public string Channel { get; set; } = "";

    [ActivityInput(Key = nameof(Ts), DisplayName = "Message ts", Tier = InputTier.Essential, Description = "Timestamp of the message to update.")]
    [Required]
    public string Ts { get; set; } = "";

    [ActivityInput(Tier = InputTier.Essential, UIHint = ActivityInputUIHints.MultiLine)]
    public string Text { get; set; } = "";

    [ActivityInput(Tier = InputTier.Optional, Description = "Slack Block Kit JSON array.", UIHint = ActivityInputUIHints.MultiLine)]
    public string? Blocks { get; set; }

    protected override async ValueTask<ActivityTransition> ExecuteAsync(ActivityExecutionContext context)
    {
        try
        {
            var body = SlackMessageBody.Create(Channel, Text, Blocks, threadTs: null, replyBroadcast: null, unfurlLinks: null, unfurlMedia: null);
            body["ts"] = Ts;
            var root = await CreateClient()
                .PostJsonAsync(SlackApi.UpdateMessage, body, Connection, context.CancellationToken)
                .ConfigureAwait(false);
            return Complete(SlackMessageBody.ReadResult(root));
        }
        catch (SlackApiException exception)
        {
            return SlackFault(exception);
        }
    }
}
