using System.Text.Json.Nodes;
using Elsa.Activities;
using Elsa.Activities.Http.Connections;
using Elsa.Integrations.Sdk.Delivery;
using Microsoft.Extensions.Logging;

namespace Elsa.Integrations.Connectors.Slack.Activities;

[Activity("Slack.AddReaction", Icon = "smile")]
[Version("1.0.1")]
public sealed class AddReaction(
    IHttpClientFactory httpClientFactory,
    IHttpConnectionApplicator connectionApplicator,
    ILoggerFactory loggerFactory,
    ConnectorRetryPolicy? retryPolicy = null)
    : SlackActivity<ActivityUnit>(httpClientFactory, connectionApplicator, loggerFactory, retryPolicy)
{
    [ActivityInput(Tier = InputTier.Essential)]
    [Required]
    public string Channel { get; set; } = "";

    [ActivityInput(Key = nameof(Ts), DisplayName = "Message ts", Tier = InputTier.Essential)]
    [Required]
    public string Ts { get; set; } = "";

    [ActivityInput(Key = nameof(EmojiName), DisplayName = "Emoji name", Tier = InputTier.Essential, Description = "Emoji name without colons. Requires reactions:write.")]
    [Required]
    public string EmojiName { get; set; } = "";

    private static readonly HashSet<string> AlreadyThere = [SlackErrorCodes.AlreadyReacted];

    protected override async ValueTask<ActivityTransition> ExecuteAsync(ActivityExecutionContext context)
    {
        try
        {
            var body = new JsonObject
            {
                ["channel"] = Channel,
                ["timestamp"] = Ts,
                ["name"] = EmojiName.Trim().Trim(':')
            };
            // The reaction is there, which is all this activity is for. An attempt that runs again after a crash finds its own.
            await CreateClient()
                .PostJsonAsync(SlackApi.AddReaction, body, Connection, context.CancellationToken, AlreadyThere)
                .ConfigureAwait(false);
            return Complete(ActivityUnit.Value);
        }
        catch (SlackApiException exception)
        {
            return SlackFault(exception);
        }
    }
}
