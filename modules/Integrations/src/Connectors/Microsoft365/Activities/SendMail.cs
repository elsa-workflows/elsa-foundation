using Elsa.Activities;
using Elsa.Activities.Http.Connections;
using Microsoft.Graph.Models;

namespace Elsa.Integrations.Connectors.Microsoft365.Activities;

[Activity("Microsoft365.SendMail", Icon = "send")]
[Version("2.0.0")]
[Background]
[RefusesSecretBinding(nameof(Subject), SecretBindingRefusalReason.EchoedToOutput)]
[RefusesSecretBinding(nameof(Body), SecretBindingRefusalReason.EchoedToOutput)]
public sealed class SendMail(
    IHttpClientFactory httpClientFactory,
    IHttpConnectionApplicator connectionApplicator)
    : Microsoft365Activity<ActivityUnit>(httpClientFactory, connectionApplicator)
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

            var token = context.CancellationToken;
            var result = await CreateClient().ExecuteGraphAsync(Connection, Microsoft365Scopes.MailSend, token, async graph =>
            {
                if (string.IsNullOrWhiteSpace(UserId))
                    await graph.Me.SendMail.PostAsync(new() { Message = message, SaveToSentItems = SaveToSentItems }, cancellationToken: token);
                else
                    await graph.Users[UserId.Trim()].SendMail.PostAsync(new() { Message = message, SaveToSentItems = SaveToSentItems }, cancellationToken: token);
                return ActivityUnit.Value;
            });
            return Complete(result);
        }
        catch (Microsoft365ApiException exception)
        {
            return GraphFault(exception);
        }
    }
}
