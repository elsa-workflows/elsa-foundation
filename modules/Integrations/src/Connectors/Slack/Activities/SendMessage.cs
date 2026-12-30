using Elsa.Activities;
using Elsa.Activities.Http.Connections;
using Microsoft.Extensions.Logging;

namespace Elsa.Integrations.Connectors.Slack.Activities;

[Activity("Slack.SendMessage", Icon = "message-square")]
[Version("2.0.0")]
[Background]
[RefusesSecretBinding(nameof(Text), SecretBindingRefusalReason.EchoedToOutput)]
[RefusesSecretBinding(nameof(Blocks), SecretBindingRefusalReason.EchoedToOutput)]
public sealed class SendMessage(
    IHttpClientFactory httpClientFactory,
    IHttpConnectionApplicator connectionApplicator,
    ILoggerFactory loggerFactory)
    : SlackActivity<SlackMessageResult>(httpClientFactory, connectionApplicator, loggerFactory)
{
    [ActivityInput(Tier = InputTier.Essential, Description = "Channel ID or name.")]
    [Required]
    public string Channel { get; set; } = "";

    [ActivityInput(Tier = InputTier.Essential, Description = "Message text. Requires chat:write.", UIHint = ActivityInputUIHints.MultiLine)]
    public string Text { get; set; } = "";

    [ActivityInput(Tier = InputTier.Optional, Description = "Slack Block Kit JSON array.", UIHint = ActivityInputUIHints.MultiLine)]
    public string? Blocks { get; set; }

    [ActivityInput(Tier = InputTier.Optional)]
    public bool? UnfurlLinks { get; set; }

    [ActivityInput(Tier = InputTier.Optional)]
    public bool? UnfurlMedia { get; set; }

    protected override async ValueTask<ActivityTransition> ExecuteAsync(ActivityExecutionContext context)
    {
        try
        {
            var body = SlackMessageBody.Create(Channel, Text, Blocks, threadTs: null, replyBroadcast: null, UnfurlLinks, UnfurlMedia);
            var root = await CreateClient()
                .PostJsonAsync(SlackApi.PostMessage, body, Connection, context.CancellationToken)
                .ConfigureAwait(false);
            return Complete(SlackMessageBody.ReadResult(root));
        }
        catch (SlackApiException exception)
        {
            return SlackFault(exception);
        }
    }
}
