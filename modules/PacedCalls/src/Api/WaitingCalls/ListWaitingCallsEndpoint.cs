using System.Globalization;
using Elsa.Foundation.Identity.Authorization;
using Elsa.PacedCalls.Core;
using Microsoft.AspNetCore.Http;
using MinimalEndpoints;

namespace Elsa.PacedCalls.Api.WaitingCalls;

internal sealed record WaitingCallsQuery(string Name, int Count = 50, string? After = null);

/// <param name="Next">What to pass as <c>after</c> for the next page, or nothing on the last page.</param>
internal sealed record WaitingCallsPage(IReadOnlyList<WaitingCall> Items, string? Next);

[Get("/paced-calls/endpoints/{name}/waiting-calls")]
[RequirePermission(PacedCallsPermissions.Read)]
internal sealed class ListWaitingCallsEndpoint(IPacedCallBacklog backlog) : ApiEndpoint<WaitingCallsQuery, WaitingCallsPage>
{
    private const int MaxCount = 200;

    public override void Configure(ApiEndpointOptions options)
    {
        options.Operation = "PacedCallsListWaitingCalls";
        options.StrictTypedParsing = true;
    }

    public override async Task<WaitingCallsPage> HandleAsync(WaitingCallsQuery request, CancellationToken cancellationToken)
    {
        if (request.Count is < 1 or > MaxCount) throw new PacedCallsApiException(StatusCodes.Status400BadRequest, $"count is 1 to {MaxCount}.");
        var calls = await backlog.GetWaitingAsync(request.Name, request.Count + 1, request.After is null ? null : Parse(request.After), cancellationToken)
            ?? throw PacedCallsApiException.NoSuchEndpoint(request.Name);
        return calls.Count <= request.Count
            ? new(calls, null)
            : new([.. calls.Take(request.Count)], Format(calls[request.Count - 1]));
    }

    private static string Format(WaitingCall last) => $"{last.DueAt.UtcTicks}_{last.Id}";

    private static WaitingCallPosition Parse(string after)
    {
        var parts = after.Split('_', 2);
        return parts is [var ticks, { Length: > 0 } id] && long.TryParse(ticks, NumberStyles.None, CultureInfo.InvariantCulture, out var dueAt)
            && dueAt <= DateTimeOffset.MaxValue.UtcTicks && !id.Contains('\0')
            ? new(new DateTimeOffset(dueAt, TimeSpan.Zero), id)
            : throw new PacedCallsApiException(StatusCodes.Status400BadRequest, "after is not the 'next' of an earlier page.");
    }
}
