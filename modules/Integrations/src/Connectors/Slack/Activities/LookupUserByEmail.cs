using System.Text.Json.Nodes;
using Elsa.Activities;
using Elsa.Activities.Http.Connections;
using Elsa.Integrations.Sdk.Delivery;
using Microsoft.Extensions.Logging;

namespace Elsa.Integrations.Connectors.Slack.Activities;

[Activity("Slack.LookupUserByEmail", Icon = "user")]
[Version("1.0.1")]
public sealed class LookupUserByEmail(
    IHttpClientFactory httpClientFactory,
    IHttpConnectionApplicator connectionApplicator,
    ILoggerFactory loggerFactory,
    ConnectorRetryPolicy? retryPolicy = null)
    : SlackActivity<SlackUserLookupResult>(httpClientFactory, connectionApplicator, loggerFactory, retryPolicy)
{
    [ActivityInput(Tier = InputTier.Essential, Description = "Requires users:read and users:read.email.")]
    [Required]
    public string Email { get; set; } = "";

    protected override async ValueTask<ActivityTransition> ExecuteAsync(ActivityExecutionContext context)
    {
        try
        {
            var body = new JsonObject { ["email"] = Email };
            var root = await CreateClient()
                .PostFormAsync(
                    SlackApi.LookupUserByEmail,
                    body,
                    Connection,
                    context.CancellationToken,
                    allowedErrors: new HashSet<string>(StringComparer.Ordinal) { SlackErrorCodes.UsersNotFound })
                .ConfigureAwait(false);

            if (root.TryGetProperty("error", out var error)
                && error.ValueKind == System.Text.Json.JsonValueKind.String
                && string.Equals(error.GetString(), SlackErrorCodes.UsersNotFound, StringComparison.Ordinal))
            {
                return Complete(new SlackUserLookupResult { Found = false });
            }

            var user = root.TryGetProperty("user", out var element)
                ? SlackJson.Deserialize<SlackUser>(element)
                : null;
            return Complete(new SlackUserLookupResult { Found = user is not null, User = user });
        }
        catch (SlackApiException exception)
        {
            return SlackFault(exception);
        }
    }
}
