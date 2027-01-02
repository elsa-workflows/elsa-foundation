using Elsa.Activities;
using Elsa.Activities.Http.Connections;
using Elsa.Integrations.Sdk.Delivery;
using Microsoft.Extensions.Logging;

using Elsa.Activities.Composition;

namespace Elsa.Integrations.Connectors.Slack.Activities;

[Activity("Slack.SendMessage", Icon = "message-square")]
[Version("2.1.1")]
[Characteristic<MayHaveExternalEffects>(true, "Sends a request to an external service.")]
[Characteristic<MayStartWorkflow>(false, "Does not directly request a child workflow.")]
[Background]
[ActivityOutcome(DeliveryOutcomes.Done)]
[ActivityOutcome(DeliveryOutcomes.Unknown)]
[RefusesSecretBinding(nameof(Text), SecretBindingRefusalReason.EchoedToOutput)]
[RefusesSecretBinding(nameof(Blocks), SecretBindingRefusalReason.EchoedToOutput)]
public sealed class SendMessage(
    IHttpClientFactory httpClientFactory,
    IHttpConnectionApplicator connectionApplicator,
    ILoggerFactory loggerFactory,
    ConnectorRetryPolicy? retryPolicy = null)
    : SlackActivity<SlackMessageResult>(httpClientFactory, connectionApplicator, loggerFactory, retryPolicy)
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

    [ActivityInput(Key = nameof(IfUncertain), DisplayName = "If uncertain", Tier = InputTier.Optional, Description = "What to do when a crash or a lost answer leaves it unclear whether the message was sent.", DefaultValue = nameof(UncertainDelivery.SendAgain))]
    public UncertainDelivery IfUncertain { get; set; } = UncertainDelivery.SendAgain;

    protected override async ValueTask<ActivityTransition> ExecuteAsync(ActivityExecutionContext context)
    {
        try
        {
            var body = SlackMessageBody.Create(Channel, Text, Blocks, threadTs: null, replyBroadcast: null, UnfurlLinks, UnfurlMedia);
            var client = CreateClient();
            return await client.Delivery.DeliverAsync(context, IfUncertain, async cancellationToken => Complete(SlackMessageBody.ReadResult(
                await client.PostJsonAsync(SlackApi.PostMessage, body, Connection, cancellationToken).ConfigureAwait(false))));
        }
        catch (SlackApiException exception)
        {
            return SlackFault(exception);
        }
    }
}
