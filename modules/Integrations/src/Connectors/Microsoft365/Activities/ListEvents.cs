using Elsa.Activities;
using Elsa.Activities.Http.Connections;
using Elsa.Integrations.Sdk.Delivery;

namespace Elsa.Integrations.Connectors.Microsoft365.Activities;

[Activity("Microsoft365.ListEvents", Icon = "calendar")]
[Version("1.0.1")]
public sealed class ListEvents(
    IHttpClientFactory httpClientFactory,
    IHttpConnectionApplicator connectionApplicator,
    ConnectorRetryPolicy? retryPolicy = null)
    : Microsoft365Activity<IReadOnlyList<GraphEvent>>(httpClientFactory, connectionApplicator, retryPolicy)
{
    [ActivityInput(Key = nameof(StartDateTime), DisplayName = "Start date time", Tier = InputTier.Essential, Description = "calendarView start, converted to UTC. Requires Calendars.Read.")]
    [Required]
    public DateTimeOffset StartDateTime { get; set; }

    [ActivityInput(Key = nameof(EndDateTime), DisplayName = "End date time", Tier = InputTier.Essential, Description = "calendarView end, converted to UTC.")]
    [Required]
    public DateTimeOffset EndDateTime { get; set; }

    [ActivityInput(Key = nameof(Top), DisplayName = "Top", Tier = InputTier.Optional, Description = "Page size (1-999). Default 50.")]
    public int? Top { get; set; }

    [ActivityInput(Key = nameof(MaxItems), DisplayName = "Max items", Tier = InputTier.Optional, Description = "How many events to collect across @odata.nextLink pages. Default 100.")]
    public int? MaxItems { get; set; }

    [ActivityInput(Key = nameof(UserId), DisplayName = "User id", Tier = InputTier.Optional, Description = "User id or UPN for a shared calendar the signed-in user can access. Default /me.")]
    public string? UserId { get; set; }

    protected override async ValueTask<ActivityTransition> ExecuteAsync(ActivityExecutionContext context)
    {
        if (StartDateTime == default || EndDateTime == default)
        {
            return Fault(Microsoft365ErrorCodes.InvalidInput, "List Events requires Start date time and End date time.");
        }

        try
        {
            var top = Top is > 0 and <= Microsoft365Api.MaxPageSize ? Top.Value : Microsoft365Api.DefaultPageSize;
            var maxItems = MaxItems is > 0
                ? Math.Min(MaxItems.Value, Microsoft365Api.AbsoluteMaxItems)
                : Microsoft365Api.DefaultMaxItems;
            var start = GraphPayloads.FormatInZone(StartDateTime, "UTC");
            var end = GraphPayloads.FormatInZone(EndDateTime, "UTC");
            var client = CreateClient();
            var token = context.CancellationToken;
            var items = await client.ExecuteGraphAsync(Connection, Microsoft365Scopes.CalendarsRead, token, async graph =>
            {
                var page = string.IsNullOrWhiteSpace(UserId)
                    ? await graph.Me.CalendarView.GetAsync(options =>
                    {
                        options.QueryParameters.Top = top;
                        options.QueryParameters.StartDateTime = start;
                        options.QueryParameters.EndDateTime = end;
                    }, token)
                    : await graph.Users[UserId.Trim()].CalendarView.GetAsync(options =>
                    {
                        options.QueryParameters.Top = top;
                        options.QueryParameters.StartDateTime = start;
                        options.QueryParameters.EndDateTime = end;
                    }, token);
                return await client.CollectPagesAsync(page, maxItems, result => result.Value, GraphPayloads.ReadEvent,
                    url => graph.Me.CalendarView.WithUrl(url).GetAsync(cancellationToken: token));
            });
            return Complete(items);
        }
        catch (Microsoft365ApiException exception)
        {
            return GraphFault(exception);
        }
    }
}
