using System.Text.Json.Nodes;
using Elsa.Activities;
using Elsa.Activities.Http.Connections;
using Microsoft.Extensions.Logging;

namespace Elsa.Integrations.Connectors.Slack.Activities;

[Activity("Slack.AddReaction", Icon = "smile")]
[Version("1.0.0")]
public sealed class AddReaction(
    IHttpClientFactory httpClientFactory,
    IHttpConnectionApplicator connectionApplicator,
    ILoggerFactory loggerFactory)
    : SlackActivity<ActivityUnit>(httpClientFactory, connectionApplicator, loggerFactory)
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
            await CreateClient()
                .PostJsonAsync(SlackApi.AddReaction, body, Connection, context.CancellationToken)
                .ConfigureAwait(false);
            return Complete(ActivityUnit.Value);
        }
        catch (SlackApiException exception)
        {
            return SlackFault(exception);
        }
    }
}
