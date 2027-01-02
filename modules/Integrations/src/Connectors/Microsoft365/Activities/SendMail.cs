using Elsa.Activities;
using Elsa.Activities.Http.Connections;
using Elsa.Integrations.Sdk.Delivery;
using Microsoft.Graph.Models;

using Elsa.Activities.Composition;

namespace Elsa.Integrations.Connectors.Microsoft365.Activities;

[Activity("Microsoft365.SendMail", Icon = "send")]
[Version("2.1.1")]
[Characteristic<MayHaveExternalEffects>(true, "Sends a request to an external service.")]
[Characteristic<MayStartWorkflow>(false, "Does not directly request a child workflow.")]
[Background]
[ActivityOutcome(DeliveryOutcomes.Done)]
[ActivityOutcome(DeliveryOutcomes.Unknown)]
[RefusesSecretBinding(nameof(Subject), SecretBindingRefusalReason.EchoedToOutput)]
[RefusesSecretBinding(nameof(Body), SecretBindingRefusalReason.EchoedToOutput)]
public sealed class SendMail(
    IHttpClientFactory httpClientFactory,
    IHttpConnectionApplicator connectionApplicator,
    ConnectorRetryPolicy? retryPolicy = null)
    : Microsoft365Activity<ActivityUnit>(httpClientFactory, connectionApplicator, retryPolicy)
{
    [ActivityInput(Key = nameof(To), DisplayName = "To", Tier = InputTier.Essential, Description = "Comma-separated addresses, or a JSON array. Requires Mail.Send.")]
    [Required]
    public string To { get; set; } = "";

    [ActivityInput(Key = nameof(Cc), DisplayName = "Cc", Tier = InputTier.Optional, Description = "Comma-separated addresses, or a JSON array.")]
    public string? Cc { get; set; }

    [ActivityInput(Key = nameof(Bcc), DisplayName = "Bcc", Tier = InputTier.Optional, Description = "Comma-separated addresses, or a JSON array.")]
    public string? Bcc { get; set; }

    [ActivityInput(Key = nameof(Subject), DisplayName = "Subject", Tier = InputTier.Essential)]
    public string Subject { get; set; } = "";

    [ActivityInput(Key = nameof(Body), DisplayName = "Body", Tier = InputTier.Essential, UIHint = ActivityInputUIHints.MultiLine)]
    public string Body { get; set; } = "";

    [ActivityInput(Key = nameof(BodyType), DisplayName = "Body type", Tier = InputTier.Optional, Description = "Text or HTML. Default Text.")]
    public string? BodyType { get; set; }

    [ActivityInput(Key = nameof(SaveToSentItems), DisplayName = "Save to sent items", Tier = InputTier.Optional)]
    public bool SaveToSentItems { get; set; } = true;

    [ActivityInput(Key = nameof(UserId), DisplayName = "User id", Tier = InputTier.Optional, Description = "User id or UPN for a shared mailbox the signed-in user can access. Default /me.")]
    public string? UserId { get; set; }

    [ActivityInput(Key = nameof(IfUncertain), DisplayName = "If uncertain", Tier = InputTier.Optional, Description = "What to do when a crash or a lost answer leaves it unclear whether the message was sent.", DefaultValue = nameof(UncertainDelivery.SendAgain))]
    public UncertainDelivery IfUncertain { get; set; } = UncertainDelivery.SendAgain;

    protected override async ValueTask<ActivityTransition> ExecuteAsync(ActivityExecutionContext context)
    {
        try
        {
            var to = GraphPayloads.Recipients(To, "To");
            if (to.Count == 0)
            {
                return Fault(Microsoft365ErrorCodes.InvalidInput, "Send Mail requires at least one To recipient.");
            }

            var cc = GraphPayloads.Recipients(Cc, "Cc");
            var bcc = GraphPayloads.Recipients(Bcc, "Bcc");
            var message = new Message
            {
                Subject = Subject,
                Body = new ItemBody { ContentType = GraphPayloads.ParseBodyType(BodyType), Content = Body ?? "" },
                ToRecipients = to,
                CcRecipients = cc.Count > 0 ? cc : null,
                BccRecipients = bcc.Count > 0 ? bcc : null
            };

            var client = CreateClient();
            return await client.Delivery.DeliverAsync(context, IfUncertain, async cancellationToken => Complete(
                await client.ExecuteGraphAsync(Connection, Microsoft365Scopes.MailSend, cancellationToken, async graph =>
                {
                    if (string.IsNullOrWhiteSpace(UserId))
                        await graph.Me.SendMail.PostAsync(new() { Message = message, SaveToSentItems = SaveToSentItems }, cancellationToken: cancellationToken);
                    else
                        await graph.Users[UserId.Trim()].SendMail.PostAsync(new() { Message = message, SaveToSentItems = SaveToSentItems }, cancellationToken: cancellationToken);
                    return ActivityUnit.Value;
                })));
        }
        catch (Microsoft365ApiException exception)
        {
            return GraphFault(exception);
        }
    }
}
