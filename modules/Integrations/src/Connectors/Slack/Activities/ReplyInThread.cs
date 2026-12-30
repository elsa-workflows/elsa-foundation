using Elsa.Activities;
using Elsa.Activities.Http.Connections;
using Microsoft.Extensions.Logging;

namespace Elsa.Integrations.Connectors.Slack.Activities;

[Activity("Slack.ReplyInThread", Icon = "messages-square")]
[Version("2.0.0")]
[Background]
[RefusesSecretBinding(nameof(Text), SecretBindingRefusalReason.EchoedToOutput)]
[RefusesSecretBinding(nameof(Blocks), SecretBindingRefusalReason.EchoedToOutput)]
public sealed class ReplyInThread(
    IHttpClientFactory httpClientFactory,
    IHttpConnectionApplicator connectionApplicator,
    ILoggerFactory loggerFactory)
    : SlackActivity<SlackMessageResult>(httpClientFactory, connectionApplicator, loggerFactory)
{
    [ActivityInput(Tier = InputTier.Essential)]
    [Required]
    public string Channel { get; set; } = "";

    [ActivityInput(Key = nameof(ThreadTs), DisplayName = "Thread ts", Tier = InputTier.Essential)]
    [Required]
    public string ThreadTs { get; set; } = "";

    [ActivityInput(Tier = InputTier.Essential, UIHint = ActivityInputUIHints.MultiLine)]
    public string Text { get; set; } = "";

    [ActivityInput(Tier = InputTier.Optional, Description = "Slack Block Kit JSON array.", UIHint = ActivityInputUIHints.MultiLine)]
    public string? Blocks { get; set; }

    [ActivityInput(Tier = InputTier.Optional)]
    public bool? ReplyBroadcast { get; set; }

    protected override async ValueTask<ActivityTransition> ExecuteAsync(ActivityExecutionContext context)
    {
        try
        {
            var body = SlackMessageBody.Create(Channel, Text, Blocks, ThreadTs, ReplyBroadcast, unfurlLinks: null, unfurlMedia: null);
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
