using Elsa.Activities;
using Elsa.Activities.Http.Connections;
using Elsa.Integrations.Sdk.Delivery;
using Microsoft.Graph.Models;

using Elsa.Activities.Composition;

namespace Elsa.Integrations.Connectors.Microsoft365.Activities;

[Activity("Microsoft365.PostTeamsChannelMessage", Icon = "messages-square")]
[Version("2.1.1")]
[Characteristic<MayHaveExternalEffects>(true, "Sends a request to an external service.")]
[Characteristic<MayStartWorkflow>(false, "Does not directly request a child workflow.")]
[Background]
[ActivityOutcome(DeliveryOutcomes.Done)]
[ActivityOutcome(DeliveryOutcomes.Unknown)]
[RefusesSecretBinding(nameof(Content), SecretBindingRefusalReason.EchoedToOutput)]
[RefusesSecretBinding(nameof(Attachments), SecretBindingRefusalReason.EchoedToOutput)]
public sealed class PostTeamsChannelMessage(
    IHttpClientFactory httpClientFactory,
    IHttpConnectionApplicator connectionApplicator,
    ConnectorRetryPolicy? retryPolicy = null)
    : Microsoft365Activity<GraphChatMessage>(httpClientFactory, connectionApplicator, retryPolicy)
{
    [ActivityInput(Key = nameof(TeamId), DisplayName = "Team id", Tier = InputTier.Essential, Description = "Requires ChannelMessage.Send.")]
    [Required]
    public string TeamId { get; set; } = "";

    [ActivityInput(Key = nameof(ChannelId), DisplayName = "Channel id", Tier = InputTier.Essential)]
    [Required]
    public string ChannelId { get; set; } = "";

    [ActivityInput(Key = nameof(Content), DisplayName = "Content", Tier = InputTier.Essential, UIHint = ActivityInputUIHints.MultiLine)]
    [Required]
    public string Content { get; set; } = "";

    [ActivityInput(Key = nameof(ContentType), DisplayName = "Content type", Tier = InputTier.Optional, Description = "text or html. Default text. Attachments require html.")]
    public string? ContentType { get; set; }

    [ActivityInput(Key = nameof(Attachments), DisplayName = "Attachments", Tier = InputTier.Optional, Description = "Optional JSON array of Teams attachments. Requires Content type html and a matching <attachment id=\"...\"></attachment> tag in Content for each id.", UIHint = ActivityInputUIHints.MultiLine)]
    public string? Attachments { get; set; }

    [ActivityInput(Key = nameof(IfUncertain), DisplayName = "If uncertain", Tier = InputTier.Optional, Description = "What to do when a crash or a lost answer leaves it unclear whether the message was sent.", DefaultValue = nameof(UncertainDelivery.SendAgain))]
    public UncertainDelivery IfUncertain { get; set; } = UncertainDelivery.SendAgain;

    protected override async ValueTask<ActivityTransition> ExecuteAsync(ActivityExecutionContext context)
    {
        if (string.IsNullOrWhiteSpace(TeamId) || string.IsNullOrWhiteSpace(ChannelId) || string.IsNullOrWhiteSpace(Content))
        {
            return Fault(Microsoft365ErrorCodes.InvalidInput, "Post Teams Channel Message requires Team id, Channel id and Content.");
        }

        try
        {
            var contentType = GraphPayloads.ParseBodyType(ContentType);
            var body = new ChatMessage
            {
                Body = new ItemBody { ContentType = contentType, Content = Content },
                Attachments = string.IsNullOrWhiteSpace(Attachments)
                    ? null : GraphPayloads.TeamsAttachments(Attachments, Content, contentType)
            };

            var client = CreateClient();
            return await client.Delivery.DeliverAsync(context, IfUncertain, async cancellationToken =>
            {
                var item = await client.ExecuteGraphAsync(Connection, Microsoft365Scopes.ChannelMessageSend, cancellationToken,
                    graph => graph.Teams[TeamId.Trim()].Channels[ChannelId.Trim()].Messages.PostAsync(body, cancellationToken: cancellationToken))
                    ?? throw new Microsoft365ApiException(Microsoft365ErrorCodes.InvalidResponse, "Microsoft Graph returned no message.");
                return Complete(new GraphChatMessage { Id = item.Id, WebUrl = item.WebUrl });
            });
        }
        catch (Microsoft365ApiException exception)
        {
            return GraphFault(exception);
        }
    }
}
