using System.Globalization;
using System.Text.Json;
using Elsa.Primitives.Exceptions;
using Elsa.Workflows.Runtime.Api.Handlers;
using Elsa.Workflows.Runtime.Api.Models;
using Elsa.Workflows.Runtime.Api.Requests;
using Elsa.Workflows.Runtime.Api.Services;
using Elsa.Workflows.Runtime.Core.Exceptions;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Inspection.Core;
using Elsa.Workflows.Engine.Serving;
using Elsa.Actors.Core;
using Elsa.Workflows.Engine.Contracts;
using Elsa.Workflows.Engine.Model.WorkflowActors;

namespace Elsa.Workflows.Runtime.Api;

internal sealed class EnginePlaybackPageReader(EngineRunReader runs, EngineRuns host, EnginePlaybackCursor cursor,
    IActivityInspectionContextAsync authorization, TimeProvider time, RuntimeHistoryOccurrenceAuthorization? currentAuthorization = null)
    : IRuntimeHistoryOccurrencePageReader
{
    public async Task<RuntimeHistoryOccurrencePageView?> ReadAsync(GetRuntimeHistoryOccurrences request, CancellationToken cancellationToken = default)
    {
        var run = await FindAsync();
        if (run is null) return null;
        var header = run.Header;
        var query = new RuntimeHistoryOccurrenceQuery(request.WorkflowExecutionId, request.Limit, request.SequenceToken,
            request.Position, request.AnchorActivityExecutionId, request.ActivityExecutionId, request.IncludeDescendants);
        var source = run.IsolatedReads ?? host;

        if (!EngineActivityTimeline.Supports(header) || !await ProviderAsync(() => source.SupportsPlaybackAsync(cancellationToken), "playback-capability"))
            return await StillOwnsAsync(header) ? Unavailable("occurrence-facet-unsupported") : null;

        var access = await AccessAsync(run.State);
        if (access is null)
            return await StillOwnsAsync(header) ? Unavailable("current-authorization-unsupported") : null;
        var binding = EnginePlaybackCursor.Bind(source.Tenant.Tenant, header.Workflow, query, access);
        var window = cursor.Open(query.SequenceToken, binding);

        var snapshot = await ProviderAsync(() => source.ReadPlaybackAsync(new ActorRef(query.WorkflowExecutionId),
            new(query.Limit, query.Position, query.AnchorActivityExecutionId, query.ActivityExecutionId,
                window?.Upper, window?.RetainedAfter) { IncludeDescendants = query.IncludeDescendants }, cancellationToken), "read-playback");
        if (snapshot is null || !await ReauthorizeAsync()) return null;
        try
        {
            return Project(query, binding, window, snapshot);
        }
        catch (Exception error) when (error is JsonException or ArgumentOutOfRangeException or RuntimeHistoryIntegrityException)
        {
            return Unavailable("history-invalid");
        }

        async ValueTask<EngineRunReader.Run?> FindAsync()
        {
            var current = await ProviderAsync(() => runs.GetAsync(request.WorkflowExecutionId, cancellationToken), "read-run");
            return current is not null && await authorization.CanInspectStructureAsync(current.State, cancellationToken) ? current : null;
        }

        async ValueTask<bool> StillOwnsAsync(WorkflowRunHeader expected) =>
            await FindAsync() is { } current && SameRun(current, expected, run!.State.TenantId);

        async ValueTask<bool> ReauthorizeAsync() =>
            await FindAsync() is { } current && SameRun(current, header, run.State.TenantId) && await AccessAsync(current.State) == access;

        async ValueTask<string?> AccessAsync(WorkflowExecutionState state)
        {
            var initial = RuntimeHistoryIdentity.CreateBinding([authorization.TenantScope, authorization.AuditSubject,
                await authorization.GetAuthorizationProfileAsync(cancellationToken)]);
            return currentAuthorization is null ? null : await currentAuthorization.BindAsync(state, initial, cancellationToken);
        }

        async ValueTask<T> ProviderAsync<T>(Func<ValueTask<T>> read, string operation)
        {
            try { return await read(); }
            catch (Exception error) when (DatabaseFailures.IsTemporary(error))
            {
                cancellationToken.ThrowIfCancellationRequested();
                throw new RuntimeHistoryUnavailableException(request.WorkflowExecutionId, operation, error);
            }
        }
    }

    private static bool SameRun(EngineRunReader.Run run, WorkflowRunHeader expected, string? tenant) =>
        run.Header.Workflow == expected.Workflow && run.Header.Model == expected.Model &&
        run.Header.History == expected.History && run.Header.TestStart == expected.TestStart && run.State.TenantId == tenant;

    private RuntimeHistoryOccurrencePageView Project(RuntimeHistoryOccurrenceQuery query, string binding,
        EnginePlaybackCursor.Window? window, ActorPlaybackPage snapshot)
    {
        var readAt = DateTimeOffset.FromUnixTimeMilliseconds(snapshot.AsOf);
        if (snapshot.LatestSequence < 0 || snapshot.UpperSequence < 0 || snapshot.RetainedAfterSequence < 0 ||
            snapshot.RetainedAfterSequence > snapshot.LatestSequence ||
            (window?.Upper ?? snapshot.LatestSequence) != snapshot.UpperSequence)
            return Unavailable("history-invalid");
        if (snapshot.Availability != ActorPlaybackAvailability.Available ||
            window is not null && (window.Count != snapshot.Count || window.RetainedAfter != snapshot.RetainedAfterSequence))
        {
            var state = snapshot.Availability switch
            {
                ActorPlaybackAvailability.Unavailable => "unavailable",
                ActorPlaybackAvailability.TargetUnavailable => "target-unavailable",
                _ => "range-invalidated"
            };
            return Page(state, snapshot.Reason ?? "retained-range-changed", null, null, [], null);
        }

        if (snapshot is not { Count: > 0 and var count, SelectedPosition: { } selected } ||
            snapshot.UpperSequence > snapshot.LatestSequence || snapshot.RetainedAfterSequence >= snapshot.UpperSequence)
            return Unavailable("history-invalid");
        var items = snapshot.Items.Select(row => Occurrence(query.WorkflowExecutionId, row)).ToArray();
        EnsureWindow(query, snapshot, count, selected, items);
        (string recording, string? gap) = snapshot.RetainedAfterSequence > 0 ? ("partial", "retained-prefix-purged") : ("complete", null);
        return Page(recording, gap, count, selected, items,
            query.SequenceToken ?? cursor.Seal(new(binding, snapshot.UpperSequence, snapshot.RetainedAfterSequence, count)));

        RuntimeHistoryOccurrencePageView Page(string state, string? reason, long? total, long? position,
            IReadOnlyList<RuntimeHistoryOccurrenceView> occurrences, string? token) => new(state, reason,
            new(Decimal(snapshot.LatestSequence), Decimal(snapshot.RetainedAfterSequence)),
            Decimal(snapshot.UpperSequence), Decimal(snapshot.RetainedAfterSequence), Decimal(total), Decimal(position), occurrences, token,
            snapshot.LatestSequence > snapshot.UpperSequence, readAt);
    }

    private static RuntimeHistoryOccurrenceView Occurrence(string run, ActorPlaybackEntry row)
    {
        var item = EngineHistoryJournal.Project(run, row.Sequence, row.Revision, row.CommitOrdinal, row.Observation, row.RecordedAt);
        if (item is not { ActivityExecutionId: { } activity, ExecutableNodeId: { } node })
            throw new JsonException("The indexed playback observation could not be decoded.");
        return new(Decimal(row.Position), run, activity, item.HistoryEventId, Decimal(row.Sequence), item.Name,
            item.OccurredAt, item.RecordedAt, node, item.ParentActivityExecutionId, row.PreviousActivity, row.NextActivity);
    }

    /// <summary>Refuses a page whose rows are not one consecutive, correctly linked part of the frozen window.</summary>
    private static void EnsureWindow(RuntimeHistoryOccurrenceQuery query, ActorPlaybackPage snapshot, long count, long selected,
        IReadOnlyList<RuntimeHistoryOccurrenceView> items)
    {
        var rows = snapshot.Items;
        var valid = rows.Count > 0 && rows.Count <= query.Limit && (query.Position is null || query.Position == selected) &&
            rows[0].Position >= 0 && rows[^1].Position < count && selected >= rows[0].Position && selected <= rows[^1].Position &&
            items.DistinctBy(item => item.ActivityExecutionId, StringComparer.Ordinal).Count() == items.Count &&
            (query.AnchorActivityExecutionId is null ||
                items[(int)(selected - rows[0].Position)].ActivityExecutionId == query.AnchorActivityExecutionId);
        var sequence = snapshot.RetainedAfterSequence;
        for (var index = 0; valid && index < rows.Count; index++)
        {
            var row = rows[index];
            valid = row.Position == rows[0].Position + index && row.Sequence > sequence && row.Sequence <= snapshot.UpperSequence &&
                (query.ActivityExecutionId is null || query.IncludeDescendants || items[index].ActivityExecutionId == query.ActivityExecutionId) &&
                (row.Position > 0 || row.PreviousActivity is null) && (row.Position < count - 1 || row.NextActivity is null) &&
                (index == 0 || row.PreviousActivity == items[index - 1].ActivityExecutionId &&
                    rows[index - 1].NextActivity == items[index].ActivityExecutionId);
            sequence = row.Sequence;
        }
        if (!valid)
            throw new RuntimeHistoryIntegrityException(query.WorkflowExecutionId, "occurrence page disagrees with its committed window");
    }

    private RuntimeHistoryOccurrencePageView Unavailable(string reason) => new("unavailable", reason,
        new("0", "0"), "0", "0", null, null, [], null, false, time.GetUtcNow());

    private static string Decimal(long value) => value.ToString(CultureInfo.InvariantCulture);
    private static string? Decimal(long? value) => value?.ToString(CultureInfo.InvariantCulture);
}
