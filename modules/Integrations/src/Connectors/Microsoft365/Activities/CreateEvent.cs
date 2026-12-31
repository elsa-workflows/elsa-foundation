using System.Security.Cryptography;
using System.Text;
using Elsa.Activities;
using Elsa.Activities.Http.Connections;
using Elsa.Integrations.Sdk.Delivery;
using Microsoft.Graph.Models;

namespace Elsa.Integrations.Connectors.Microsoft365.Activities;

[Activity("Microsoft365.CreateEvent", Icon = "calendar-plus")]
[Version("1.0.1")]
[RefusesSecretBinding(nameof(Subject), SecretBindingRefusalReason.EchoedToOutput)]
[RefusesSecretBinding(nameof(Body), SecretBindingRefusalReason.EchoedToOutput)]
public sealed class CreateEvent(
    IHttpClientFactory httpClientFactory,
    IHttpConnectionApplicator connectionApplicator,
    ConnectorRetryPolicy? retryPolicy = null)
    : Microsoft365Activity<GraphEvent>(httpClientFactory, connectionApplicator, retryPolicy)
{
    [ActivityInput(Key = nameof(Subject), DisplayName = "Subject", Tier = InputTier.Essential, Description = "Requires Calendars.ReadWrite.")]
    [Required]
    public string Subject { get; set; } = "";

    [ActivityInput(Key = nameof(Start), DisplayName = "Start", Tier = InputTier.Essential)]
    [Required]
    public DateTimeOffset Start { get; set; }

    [ActivityInput(Key = nameof(End), DisplayName = "End", Tier = InputTier.Essential)]
    [Required]
    public DateTimeOffset End { get; set; }

    [ActivityInput(Key = nameof(TimeZone), DisplayName = "Time zone", Tier = InputTier.Optional, Description = "Windows or IANA time zone. Default UTC. Start and End are converted into this zone before they are sent.")]
    public string? TimeZone { get; set; }

    [ActivityInput(Key = nameof(Body), DisplayName = "Body", Tier = InputTier.Optional, UIHint = ActivityInputUIHints.MultiLine)]
    public string? Body { get; set; }

    [ActivityInput(Key = nameof(Location), DisplayName = "Location", Tier = InputTier.Optional)]
    public string? Location { get; set; }

    [ActivityInput(Key = nameof(Attendees), DisplayName = "Attendees", Tier = InputTier.Optional, Description = "JSON array of email addresses or {address, name, type} objects.", UIHint = ActivityInputUIHints.MultiLine)]
    public string? Attendees { get; set; }

    [ActivityInput(Key = nameof(UserId), DisplayName = "User id", Tier = InputTier.Optional, Description = "User id or UPN for a shared calendar the signed-in user can access. Default /me.")]
    public string? UserId { get; set; }

    protected override async ValueTask<ActivityTransition> ExecuteAsync(ActivityExecutionContext context)
    {
        if (string.IsNullOrWhiteSpace(Subject) || Start == default || End == default)
        {
            return Fault(Microsoft365ErrorCodes.InvalidInput, "Create Event requires Subject, Start and End.");
        }

        try
        {
            var timeZone = GraphPayloads.ResolveTimeZone(TimeZone);
            var attendees = GraphPayloads.Attendees(Attendees);
            var body = new Event
            {
                // Graph creates one event for every attempt that sends the same id.
                TransactionId = new Guid(SHA256.HashData(Encoding.UTF8.GetBytes(context.EffectKey)).AsSpan(0, 16)).ToString(),
                Subject = Subject,
                Start = GraphPayloads.DateTime(Start, timeZone),
                End = GraphPayloads.DateTime(End, timeZone),
                Body = string.IsNullOrWhiteSpace(Body) ? null : new ItemBody { ContentType = BodyType.Text, Content = Body },
                Location = string.IsNullOrWhiteSpace(Location) ? null : new Location { DisplayName = Location },
                Attendees = attendees.Count == 0 ? null : attendees
            };
            var token = context.CancellationToken;
            var item = await CreateClient().ExecuteGraphAsync(Connection, Microsoft365Scopes.CalendarsReadWrite, token,
                graph => string.IsNullOrWhiteSpace(UserId)
                    ? graph.Me.Events.PostAsync(body, cancellationToken: token)
                    : graph.Users[UserId.Trim()].Events.PostAsync(body, cancellationToken: token));
            if (item is null)
                return Fault(Microsoft365ErrorCodes.InvalidResponse, "Microsoft Graph returned no event.");
            return Complete(GraphPayloads.ReadEvent(item));
        }
        catch (Microsoft365ApiException exception)
        {
            return GraphFault(exception);
        }
    }
}
