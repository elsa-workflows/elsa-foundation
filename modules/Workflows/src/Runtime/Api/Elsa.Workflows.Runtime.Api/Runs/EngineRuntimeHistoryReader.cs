using System.Text.Json;
using Elsa.Primitives.Exceptions;
using Elsa.Workflows.Runtime.Api.Models;
using Elsa.Workflows.Runtime.Api.Requests;
using Elsa.Workflows.Runtime.Core.Exceptions;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Inspection.Core;
using Elsa.Workflows.Engine.Serving;
using Elsa.Actors.Core;
using Elsa.Workflows.Engine.Core;

namespace Elsa.Workflows.Runtime.Api;

/// <summary>Reads run history from the engine's journal, for a caller who may see the exact run.</summary>
internal sealed class EngineRuntimeHistoryReader(EngineRunReader runs, EngineRuns host, EngineActivityTimeline timeline,
    EngineHistoryCursor cursor, IActivityInspectionContextAsync authorization, TimeProvider time)
{
    private const string VocabularyLimitation = "History shows activity starts and outcomes, and the cancellation of a run.";

    /// <summary>Returns a page, or null when the run is unavailable to this caller.</summary>
    public async Task<RuntimeHistoryPageView?> ReadAsync(GetRuntimeHistory request, CancellationToken cancellationToken = default) =>
        (await ReadPageAsync(request, currentPermission: null, cancellationToken)).Page;

    internal async Task<(RuntimeHistoryPageView? Page, int? Status)> ReadPageAsync(GetRuntimeHistory request,
        Func<WorkflowExecutionState, Task<int?>>? currentPermission, CancellationToken cancellationToken)
    {
        var run = await AuthorizedRunAsync(request.WorkflowExecutionId, cancellationToken);
        if (run is null) return (null, null);
        var access = await AccessBindingAsync(cancellationToken);
        var header = run.Header;

        if (currentPermission is not null && await currentPermission(run.State) is { } denied)
            return (null, denied);
        var query = new RuntimeHistoryQuery(request.WorkflowExecutionId, request.Limit, request.Cursor,
            request.ActivityExecutionId, request.IncludeDescendants, request.Name, request.Search, access);
        var source = run.IsolatedReads ?? host;
        var tenant = source.Tenant.Tenant;
        var position = cursor.Open(query, tenant, header.Workflow);
        var supported = EngineActivityTimeline.Supports(header) && await ProviderAsync(request.WorkflowExecutionId,
            "read-sequenced-journal", () => source.SupportsSequencedJournalAsync(cancellationToken), cancellationToken);
        var snapshot = supported
            ? await ProviderAsync(request.WorkflowExecutionId, "read-sequenced-journal",
                () => source.ReadSequencedJournalAsync(new ActorRef(request.WorkflowExecutionId),
                    position.AfterSequence, position.UpperSequence, query.Limit, cancellationToken), cancellationToken)
            : null;
        if (supported && snapshot is null) return (null, null);

        var verified = await ReauthorizedRunAsync(request.WorkflowExecutionId, run, access, cancellationToken);
        if (verified is null) return (null, null);
        if (currentPermission is not null && await currentPermission(verified.State) is { } revoked)
            return (null, revoked);
        if (snapshot is null) return (Unsupported(), null);

        // The run was read again after its journal, so a page with the entry that ended the run is read with the way it ended.
        var page = Project(query, tenant, header.Workflow, position, snapshot, CancelledAt(verified));
        if (request.ActivityExecutionId is { } activity && page.Items.Any(IsOfRun) && !await WasStoppedAsync(verified, activity, cancellationToken))
            page = page with { Items = [.. page.Items.Where(item => !IsOfRun(item))] };
        return (page, null);

        static bool IsOfRun(RuntimeHistoryEventView item) => item.ActivityExecutionId is null;
    }

    /// <summary>Returns one event, or null when the run or the event is unavailable to this caller.</summary>
    public async Task<RuntimeHistoryEventDetailsView?> ReadEventAsync(string workflowExecutionId, string historyEventId,
        CancellationToken cancellationToken = default)
    {
        if (EngineHistoryJournal.SequenceOf(historyEventId) is not { } sequence) return null;
        var run = await AuthorizedRunAsync(workflowExecutionId, cancellationToken);
        if (run is null || !EngineActivityTimeline.Supports(run.Header)) return null;
        var access = await AccessBindingAsync(cancellationToken);
        var source = run.IsolatedReads ?? host;
        ActorSequencedJournalPage? snapshot;
        try
        {
            snapshot = await ProviderAsync(workflowExecutionId, "read-sequenced-journal", async () =>
                await source.SupportsSequencedJournalAsync(cancellationToken)
                    ? await source.ReadSequencedJournalAsync(new ActorRef(workflowExecutionId), sequence - 1, null, 1, cancellationToken)
                    : null, cancellationToken);
        }
        catch (ArgumentException)
        {
            // The store refuses to read from a position after the end of the journal, so this event was never recorded.
            return null;
        }
        if (snapshot is null || await ReauthorizedRunAsync(workflowExecutionId, run, access, cancellationToken) is not { } verified) return null;
        if (snapshot.Items is not [{ Entry: not null } entry]) return null;
        try
        {
            var item = Project(workflowExecutionId, entry, CancelledAt(verified));
            return item?.HistoryEventId == historyEventId
                ? new(Coverage(snapshot), item, DateTimeOffset.FromUnixTimeMilliseconds(snapshot.AsOf))
                : null;
        }
        catch (Exception error) when (error is JsonException or ArgumentOutOfRangeException)
        {
            throw new RuntimeHistoryIntegrityException(workflowExecutionId, "the recorded event could not be decoded", error);
        }
    }

    private static long? CancelledAt(EngineRunReader.Run run) =>
        run.View.Header is { Status: ActorStatus.Cancelled, EndedAt: { } endedAt } ? endedAt : null;

    /// <summary>Whether the cancellation of the run stopped the activity, which then has no end of its own.</summary>
    private async ValueTask<bool> WasStoppedAsync(EngineRunReader.Run run, string activity, CancellationToken cancellationToken)
    {
        var snapshot = await ProviderAsync(run.State.WorkflowExecutionId, "read-activity",
            async () => await timeline.OpenAsync(run, null, activity, cancellationToken), cancellationToken);
        return snapshot?.Stopped.Contains(activity) == true;
    }

    private static RuntimeHistoryEventView? Project(string run, SequencedJournalEntry entry, long? cancelledAt) =>
        EngineHistoryJournal.Project(run, entry.Sequence, entry.Revision, entry.CommitOrdinal, entry.Entry!, entry.RecordedAt) ??
        (cancelledAt is { } at ? EngineHistoryJournal.ProjectCancellation(run, entry, at) : null);

    private RuntimeHistoryPageView Project(RuntimeHistoryQuery query, string tenant, string workflow,
        EngineHistoryCursor.Position position, ActorSequencedJournalPage snapshot, long? cancelledAt)
    {
        DateTimeOffset readAt;
        try
        {
            readAt = DateTimeOffset.FromUnixTimeMilliseconds(snapshot.AsOf);
        }
        catch (ArgumentOutOfRangeException)
        {
            return Invalid(time.GetUtcNow());
        }
        if (snapshot.UpperSequence < position.AfterSequence ||
            position.UpperSequence is { } pinned && pinned != snapshot.UpperSequence ||
            snapshot.ScannedThroughSequence < position.AfterSequence || snapshot.ScannedThroughSequence > snapshot.UpperSequence ||
            snapshot.Items.Count > query.Limit || snapshot.RetainedFromSequence < 0 ||
            snapshot.RetainedFromSequence > snapshot.UpperSequence ||
            snapshot.RetainedFromSequence == 0 && snapshot.UpperSequence > 0 ||
            snapshot.ScannedThroughSequence == position.AfterSequence && snapshot.ScannedThroughSequence < snapshot.UpperSequence)
            return Invalid(readAt);

        var events = new List<RuntimeHistoryEventView>();
        var previous = Math.Max(position.AfterSequence, snapshot.RetainedFromSequence - 1);
        var revision = position.LastRevision;
        var ordinal = position.LastCommitOrdinal;
        var omitted = false;
        try
        {
            foreach (var entry in snapshot.Items)
            {
                var expectedOrdinal = entry.Revision == revision && ordinal is { } priorOrdinal ? (long)priorOrdinal + 1 : 0;
                if (entry.Sequence != previous + 1 || entry.Sequence > snapshot.ScannedThroughSequence ||
                    entry.Revision <= 0 || entry.Revision < revision || entry.CommitOrdinal != expectedOrdinal)
                    return Invalid(readAt);
                previous = entry.Sequence;
                revision = entry.Revision;
                ordinal = entry.CommitOrdinal;
                if (entry.Entry is null)
                {
                    omitted = true;
                    continue;
                }
                var item = Project(query.WorkflowExecutionId, entry, cancelledAt);
                if (item is not null && EngineHistoryJournal.Matches(query, item))
                    events.Add(item);
            }
        }
        catch (Exception error) when (error is JsonException or ArgumentOutOfRangeException)
        {
            return Invalid(readAt);
        }
        if (previous != snapshot.ScannedThroughSequence) return Invalid(readAt);

        var scopeLimitation = query.IncludeDescendants ? "Some descendant activity history is unavailable." :
            omitted ? "Some retained journal entries could not be projected." :
            query.Name is { } name && !EngineHistoryJournal.SupportedKinds.Contains(name, StringComparer.Ordinal)
                ? VocabularyLimitation : null;
        var hasNext = snapshot.ScannedThroughSequence < snapshot.UpperSequence;
        var next = hasNext
            ? cursor.Seal(query, tenant, workflow, new(snapshot.ScannedThroughSequence, snapshot.UpperSequence, revision, ordinal))
            : null;
        var catchUp = cursor.Seal(query, tenant, workflow, hasNext
            ? new(snapshot.UpperSequence, null)
            : new(snapshot.UpperSequence, null, revision, ordinal));
        return new(Coverage(snapshot), events, snapshot.UpperSequence, snapshot.ScannedThroughSequence, snapshot.Items.Count, next, catchUp,
            scopeLimitation is null, scopeLimitation, readAt);
    }

    // Recording starts with a run's first entry, so only a removed start makes it partial.
    private static RuntimeHistoryCoverageView Coverage(ActorSequencedJournalPage snapshot)
    {
        var purgedThrough = Math.Max(0, snapshot.RetainedFromSequence - 1);
        (string state, string? limitation) = purgedThrough > 0
            ? ("partial", "The start of this run's history was removed.")
            : ("complete", null);
        return new(state, limitation, EngineHistoryJournal.Policy, 1, EngineHistoryJournal.SupportedKinds,
            snapshot.RetainedFromSequence, snapshot.UpperSequence, purgedThrough);
    }

    private async ValueTask<EngineRunReader.Run?> AuthorizedRunAsync(string runId, CancellationToken cancellationToken)
    {
        var run = await ProviderAsync(runId, "read-run", () => runs.GetAsync(runId, cancellationToken), cancellationToken);
        return run is not null && await authorization.CanInspectStructureAsync(run.State, cancellationToken) ? run : null;
    }

    /// <summary>Returns the run again only when it is still the same run and the caller's access did not change during the read.</summary>
    private async ValueTask<EngineRunReader.Run?> ReauthorizedRunAsync(string runId, EngineRunReader.Run run, string access,
        CancellationToken cancellationToken)
    {
        var current = await AuthorizedRunAsync(runId, cancellationToken);
        return current is not null && current.Header.Workflow == run.Header.Workflow &&
            current.Header.Model == run.Header.Model && current.Header.History == run.Header.History &&
            current.Header.TestStart == run.Header.TestStart && current.State.TenantId == run.State.TenantId &&
            await AccessBindingAsync(cancellationToken) == access ? current : null;
    }

    private static async ValueTask<T> ProviderAsync<T>(string runId, string operation, Func<ValueTask<T>> read,
        CancellationToken cancellationToken)
    {
        try { return await read(); }
        catch (Exception error) when (DatabaseFailures.IsTemporary(error))
        {
            cancellationToken.ThrowIfCancellationRequested();
            throw new RuntimeHistoryUnavailableException(runId, operation, error);
        }
    }

    private async ValueTask<string> AccessBindingAsync(CancellationToken cancellationToken) => RuntimeHistoryIdentity.CreateBinding(
        [authorization.TenantScope, authorization.AuditSubject, await authorization.GetAuthorizationProfileAsync(cancellationToken)]);

    private static RuntimeHistoryPageView Invalid(DateTimeOffset readAt) =>
        Empty("invalid", "The committed journal boundary could not be established.", readAt);

    private RuntimeHistoryPageView Unsupported() =>
        Empty("unsupported", "The run does not have sequenced structural history on this host.", time.GetUtcNow());

    private static RuntimeHistoryPageView Empty(string state, string limitation, DateTimeOffset readAt) =>
        new(new(state, limitation, null, null, [], 0, 0, 0),
            [], 0, 0, 0, null, null, false, limitation, readAt);
}
