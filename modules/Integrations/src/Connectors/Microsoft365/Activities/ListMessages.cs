using Elsa.Activities;
using Elsa.Activities.Http.Connections;
using Elsa.Integrations.Sdk.Delivery;

namespace Elsa.Integrations.Connectors.Microsoft365.Activities;

[Activity("Microsoft365.ListMessages", Icon = "inbox")]
[Version("1.0.1")]
public sealed class ListMessages(
    IHttpClientFactory httpClientFactory,
    IHttpConnectionApplicator connectionApplicator,
    ConnectorRetryPolicy? retryPolicy = null)
    : Microsoft365Activity<IReadOnlyList<GraphMessage>>(httpClientFactory, connectionApplicator, retryPolicy)
{
    [ActivityInput(Key = nameof(Folder), DisplayName = "Folder", Tier = InputTier.Optional, Description = "Mail folder id or well-known name. Default inbox. Requires Mail.Read.")]
    public string? Folder { get; set; }

    [ActivityInput(Key = nameof(Filter), DisplayName = "Filter", Tier = InputTier.Optional, Description = "OData $filter.")]
    public string? Filter { get; set; }

    [ActivityInput(Key = nameof(Top), DisplayName = "Top", Tier = InputTier.Optional, Description = "Page size (1-999). Default 50.")]
    public int? Top { get; set; }

    [ActivityInput(Key = nameof(MaxItems), DisplayName = "Max items", Tier = InputTier.Optional, Description = "How many messages to collect across @odata.nextLink pages. Default 100.")]
    public int? MaxItems { get; set; }

    [ActivityInput(Key = nameof(UserId), DisplayName = "User id", Tier = InputTier.Optional, Description = "User id or UPN for a shared mailbox the signed-in user can access. Default /me.")]
    public string? UserId { get; set; }

    protected override async ValueTask<ActivityTransition> ExecuteAsync(ActivityExecutionContext context)
    {
        try
        {
            var folder = string.IsNullOrWhiteSpace(Folder) ? "inbox" : Folder.Trim();
            var top = Top is > 0 and <= Microsoft365Api.MaxPageSize ? Top.Value : Microsoft365Api.DefaultPageSize;
            var maxItems = MaxItems is > 0
                ? Math.Min(MaxItems.Value, Microsoft365Api.AbsoluteMaxItems)
                : Microsoft365Api.DefaultMaxItems;
            var filter = string.IsNullOrWhiteSpace(Filter) ? null : Filter.Trim();
            var client = CreateClient();
            var token = context.CancellationToken;
            var items = await client.ExecuteGraphAsync(Connection, Microsoft365Scopes.MailRead, token, async graph =>
            {
                var page = string.IsNullOrWhiteSpace(UserId)
                    ? await graph.Me.MailFolders[folder].Messages.GetAsync(options =>
                    {
                        options.QueryParameters.Top = top;
                        options.QueryParameters.Filter = filter;
                    }, token)
                    : await graph.Users[UserId.Trim()].MailFolders[folder].Messages.GetAsync(options =>
                    {
                        options.QueryParameters.Top = top;
                        options.QueryParameters.Filter = filter;
                    }, token);
                return await client.CollectPagesAsync(page, maxItems, result => result.Value, GraphPayloads.ReadMessage,
                    url => graph.Me.MailFolders[folder].Messages.WithUrl(url).GetAsync(cancellationToken: token));
            });
            return Complete(items);
        }
        catch (Microsoft365ApiException exception)
        {
            return GraphFault(exception);
        }
    }
}
