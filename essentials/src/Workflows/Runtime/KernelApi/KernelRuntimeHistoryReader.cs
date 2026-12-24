using System.Data.Common;
using System.Text.Json;
using Elsa.Workflows.Runtime.Api.Handlers;
using Elsa.Workflows.Runtime.Api.Models;
using Elsa.Workflows.Runtime.Api.Requests;
using Elsa.Workflows.Runtime.Core.Exceptions;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Inspection.Core;
using Elsa.Workflows.Runtime.KernelHost;
using Kernel.Foundation.Contracts;

namespace Elsa.Workflows.Runtime.KernelApi;

internal sealed class KernelRuntimeHistoryReader(KernelRunReader runs, KernelRuns host, KernelHistoryCursor cursor,
    IActivityInspectionContextAsync authorization, TimeProvider time) : IRuntimeHistoryReader
{
    private const string VocabularyLimitation = "History shows retained activity starts and outcomes with structural records.";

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
        if (request.Category is { } category && !Enum.IsDefined(category))
            throw new ArgumentException("Unknown history category.", nameof(request));
        var query = new RuntimeHistoryQuery(request.WorkflowExecutionId, request.Limit, request.Cursor,
            request.ActivityExecutionId, request.IncludeDescendants, request.BookmarkId, request.Category, request.Name, request.Search, access);
        var source = run.IsolatedReads ?? host;
        var tenant = source.Tenant.Tenant;
        var position = cursor.Open(query, tenant, header.Workflow);
        var page = KernelActivityTimeline.Supports(header)
            ? await ReadKernelAsync(source, query, tenant, header.Workflow, position, cancellationToken)
            : Unsupported();
        if (page is null) return (null, null);

        var verified = await ReauthorizedRunAsync(request.WorkflowExecutionId, run, access, cancellationToken);
        if (verified is null) return (null, null);
        if (currentPermission is not null && await currentPermission(verified.State) is { } revoked)
            return (null, revoked);
        return (page, null);
    }

    public async Task<RuntimeHistoryEventDetailsView?> ReadEventAsync(string workflowExecutionId, string historyEventId,
        CancellationToken cancellationToken = default)
    {
        if (KernelHistoryJournal.SequenceOf(historyEventId) is not { } sequence) return null;
        var run = await AuthorizedRunAsync(workflowExecutionId, cancellationToken);
        if (run is null || !KernelActivityTimeline.Supports(run.Header)) return null;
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
        if (snapshot is null || await ReauthorizedRunAsync(workflowExecutionId, run, access, cancellationToken) is null) return null;
        // A retained journal that starts after the sequence answers with a later entry.
        if (snapshot.Items is not [{ Entry: { } content } entry] || entry.Sequence != sequence) return null;
        try
        {
            var item = KernelHistoryJournal.Project(workflowExecutionId, entry.Sequence, entry.Revision, entry.CommitOrdinal,
                content, entry.RecordedAt);
            return item?.HistoryEventId == historyEventId
                ? new(Coverage(snapshot), item, DateTimeOffset.FromUnixTimeMilliseconds(snapshot.AsOf))
                : null;
        }
        catch (Exception error) when (error is JsonException or ArgumentOutOfRangeException)
        {
            throw new RuntimeHistoryIntegrityException(workflowExecutionId, "the recorded event could not be decoded", error);
        }
    }

    private async ValueTask<RuntimeHistoryPageView?> ReadKernelAsync(KernelRuns source, RuntimeHistoryQuery query, string tenant, string workflow,
        KernelHistoryCursor.Position position, CancellationToken cancellationToken)
    {
        if (!await ProviderAsync(query.WorkflowExecutionId, "read-sequenced-journal",
                () => source.SupportsSequencedJournalAsync(cancellationToken), cancellationToken))
            return Unsupported();
        var snapshot = await ProviderAsync(query.WorkflowExecutionId, "read-sequenced-journal",
            () => source.ReadSequencedJournalAsync(new ActorRef(query.WorkflowExecutionId),
                position.AfterSequence, position.UpperSequence, query.Limit, cancellationToken), cancellationToken);
        return snapshot is null ? null : Project(query, tenant, workflow, position, snapshot);
    }

    private RuntimeHistoryPageView Project(RuntimeHistoryQuery query, string tenant, string workflow,
        KernelHistoryCursor.Position position, ActorSequencedJournalPage snapshot)
    {
        var readAt = time.GetUtcNow();
        RuntimeHistoryCoverageView coverage;
        try
        {
            readAt = DateTimeOffset.FromUnixTimeMilliseconds(snapshot.AsOf);
            coverage = Coverage(snapshot);
        }
        catch (ArgumentOutOfRangeException)
        {
            return Invalid(readAt);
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
                var item = KernelHistoryJournal.Project(query.WorkflowExecutionId, entry.Sequence, entry.Revision,
                    entry.CommitOrdinal, entry.Entry, entry.RecordedAt);
                if (item is not null && KernelHistoryJournal.Matches(query, item))
                    events.Add(item);
            }
        }
        catch (Exception error) when (error is JsonException or ArgumentOutOfRangeException)
        {
            return Invalid(readAt);
        }
        if (previous != snapshot.ScannedThroughSequence) return Invalid(readAt);

        var scopeLimitation = query.IncludeDescendants ? "Some descendant activity history is unavailable." :
            query.BookmarkId is not null ? "Kernel bookmark history is unavailable." :
            omitted ? "Some retained journal entries could not be projected." :
            query.Category is not (null or RuntimeHistoryEventCategory.ActivityLifecycle) ||
                query.Name is { } name && !KernelHistoryJournal.SupportedKinds.Contains(name, StringComparer.Ordinal)
                ? VocabularyLimitation : null;
        var hasNext = snapshot.ScannedThroughSequence < snapshot.UpperSequence;
        var next = hasNext
            ? cursor.Seal(query, tenant, workflow, new(snapshot.ScannedThroughSequence, snapshot.UpperSequence, revision, ordinal))
            : null;
        var catchUp = cursor.Seal(query, tenant, workflow, hasNext
            ? new(snapshot.UpperSequence, null)
            : new(snapshot.UpperSequence, null, revision, ordinal));
        return new(coverage, events, snapshot.UpperSequence, snapshot.ScannedThroughSequence, snapshot.Items.Count, next, catchUp,
            scopeLimitation is null, scopeLimitation, readAt);
    }

    // A complete raw sequence alone cannot establish that structural recording was enabled from the run's start.
    private static RuntimeHistoryCoverageView Coverage(ActorSequencedJournalPage snapshot) =>
        new("partial", VocabularyLimitation, KernelHistoryJournal.Policy, 1, KernelHistoryJournal.SupportedKinds,
            CapturedFromStart: false, HasGaps: true, snapshot.RetainedFromSequence, snapshot.UpperSequence, snapshot.UpperSequence,
            Math.Max(0, snapshot.RetainedFromSequence - 1), null,
            snapshot.LastRecordedAt is { } recorded ? DateTimeOffset.FromUnixTimeMilliseconds(recorded) : null);

    private async ValueTask<KernelRunReader.Run?> AuthorizedRunAsync(string runId, CancellationToken cancellationToken)
    {
        var run = await ProviderAsync(runId, "read-run", () => runs.GetAsync(runId, cancellationToken), cancellationToken);
        return run is not null && await authorization.CanInspectStructureAsync(run.State, cancellationToken) ? run : null;
    }

    /// <summary>Returns the run again only when it is still the same run and the caller's access did not change during the read.</summary>
    private async ValueTask<KernelRunReader.Run?> ReauthorizedRunAsync(string runId, KernelRunReader.Run run, string access,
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
        catch (Exception error) when (error is TimeoutException or DbException { IsTransient: true })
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
        new(new(state, limitation, null, null, [], false, state == "invalid", 0, 0, 0, 0, null, null),
            [], 0, 0, 0, null, null, false, limitation, readAt);
}
