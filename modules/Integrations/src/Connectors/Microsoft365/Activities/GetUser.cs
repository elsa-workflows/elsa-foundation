using Elsa.Activities;
using Elsa.Activities.Http.Connections;
using Elsa.Integrations.Sdk.Delivery;

namespace Elsa.Integrations.Connectors.Microsoft365.Activities;

[Activity("Microsoft365.GetUser", Icon = "user")]
[Version("1.0.1")]
public sealed class GetUser(
    IHttpClientFactory httpClientFactory,
    IHttpConnectionApplicator connectionApplicator,
    ConnectorRetryPolicy? retryPolicy = null)
    : Microsoft365Activity<GraphUserLookupResult>(httpClientFactory, connectionApplicator, retryPolicy)
{
    [ActivityInput(Key = nameof(UserId), DisplayName = "User id", Tier = InputTier.Essential, Description = "User id or UPN. A 404 returns Found=false. Requires User.ReadBasic.All.")]
    [Required]
    public string UserId { get; set; } = "";

    protected override async ValueTask<ActivityTransition> ExecuteAsync(ActivityExecutionContext context)
    {
        if (string.IsNullOrWhiteSpace(UserId))
        {
            return Fault(Microsoft365ErrorCodes.InvalidInput, "Get User requires User id.");
        }

        try
        {
            var user = await CreateClient().ExecuteGraphAsync(Connection, Microsoft365Scopes.UserReadBasicAll,
                context.CancellationToken, graph => graph.Users[UserId.Trim()].GetAsync(cancellationToken: context.CancellationToken),
                allowNotFound: true);
            return Complete(new GraphUserLookupResult
            {
                Found = user is not null,
                User = user is null ? null : GraphPayloads.ReadUser(user)
            });
        }
        catch (Microsoft365ApiException exception)
        {
            return GraphFault(exception);
        }
    }
}
