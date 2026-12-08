using Elsa.Workflows.Runtime.Inspection.Core;
using Elsa.Workflows.Runtime.Api.Contracts;

using Elsa.Workflows.Runtime.Api.Models;
using Elsa.Workflows.Runtime.Api.Requests;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;

namespace Elsa.Workflows.Runtime.Api.Handlers;

/// <summary>
/// Pages a snapshot of runs for the Runs list: filtering, keyset paging and per-run authorization. The snapshot's host (a
/// kernel host) counts neither a run's activities nor its incidents, so rows carry null counts and no incident health, and
/// the list refuses an incident health filter it cannot answer.
/// </summary>
internal sealed class WorkflowInstanceListProjection(
    IActivityInspectionContextAsync authorization,
    Func<WorkflowExecutionStatePageQuery, CancellationToken, ValueTask<WorkflowExecutionStatePage>> queryPage)
{
    private const int PagedDefaultTake = 25;
    private const int PagedMaxTake = 100;
    private const int LegacyDefaultTake = 100;
    private const int LegacyMaxTake = 500;

    internal async Task<WorkflowInstanceListView> ListAsync(ListWorkflowInstances request, CancellationToken cancellationToken)
    {
        var (defaultTake, maxTake) = request.PagingContract == WorkflowInstanceListPagingContract.LegacyArray
            ? (LegacyDefaultTake, LegacyMaxTake)
            : (PagedDefaultTake, PagedMaxTake);
        var take = Math.Clamp(request.Take ?? defaultTake, 1, maxTake);

        if (!string.IsNullOrWhiteSpace(request.IncidentHealth))
            throw new ArgumentException("Incident health filtering is not available from this host.", nameof(request.IncidentHealth));

        var hasValidStatus = TryParseStatus(request.Status, out var status);

        WorkflowRunKind? runKind = null;
        if (!string.IsNullOrWhiteSpace(request.RunKind))
        {
            if (!Enum.TryParse<WorkflowRunKind>(request.RunKind, ignoreCase: true, out var parsedRunKind) || !Enum.IsDefined(parsedRunKind))
                throw new ArgumentException($"The workflow run kind '{request.RunKind}' is invalid.", nameof(request.RunKind));
            runKind = parsedRunKind;
        }

        if (!hasValidStatus)
            return Empty();

        var query = new WorkflowExecutionStatePageQuery(
            take,
            DefinitionId: EmptyToNull(request.DefinitionId),
            Status: status,
            RunKind: runKind,
            From: request.From,
            To: request.To,
            CorrelationId: EmptyToNull(request.CorrelationId),
            WorkflowExecutionId: EmptyToNull(request.WorkflowExecutionId),
            ArtifactId: EmptyToNull(request.ArtifactId));
        if (!string.IsNullOrWhiteSpace(request.Cursor))
            query = query with { Cursor = request.Cursor };

        query.Validate();
        var page = authorization is AllowAllActivityExecutionInspectionAuthorizationContext
            ? await queryPage(query, cancellationToken)
            : await QueryAuthorizedPageAsync(query, cancellationToken);
        var items = new WorkflowInstanceSummaryView[page.Items.Count];
        for (var index = 0; index < items.Length; index++)
        {
            var state = page.Items[index];
            var canInspectSensitiveValues = await authorization.CanInspectSensitiveValuesAsync(state, cancellationToken);
            items[index] = WorkflowInstanceSummaryView.From(state, canInspectSensitiveValues: canInspectSensitiveValues);
        }

        return new(
            items,
            page.NextCursor,
            page.HasNext,
            items.Length,
            page.TotalCount >= int.MaxValue ? int.MaxValue : (int)page.TotalCount);
    }

    private static WorkflowInstanceListView Empty() => new([], null, false, 0, 0);

    private async ValueTask<WorkflowExecutionStatePage> QueryAuthorizedPageAsync(WorkflowExecutionStatePageQuery query, CancellationToken cancellationToken)
    {
        // Inspection authorization is not a predicate in the provider-neutral page query. Apply it before canonical keyset
        // paging so unauthorized runs never enter items, counts or cursors.
        var authorized = new Dictionary<string, WorkflowExecutionState>(StringComparer.Ordinal);
        var requiresSensitiveValues = query.CorrelationId is not null;
        string? candidateCursor = null;
        do
        {
            var candidates = await queryPage(query with { PageSize = PagedMaxTake, Cursor = candidateCursor }, cancellationToken);
            foreach (var state in candidates.Items)
            {
                if (!await authorization.CanInspectStructureAsync(state, cancellationToken) ||
                    (requiresSensitiveValues && !await authorization.CanInspectSensitiveValuesAsync(state, cancellationToken)))
                    continue;
                ArgumentException.ThrowIfNullOrWhiteSpace(state.WorkflowExecutionId);
                authorized[state.WorkflowExecutionId] = state;
            }
            candidateCursor = candidates.NextCursor;
        } while (candidateCursor is not null);

        cancellationToken.ThrowIfCancellationRequested();
        return InMemoryWorkflowExecutionHistoryPage.Read(authorized.Values, query);
    }

    internal static Task<WorkflowInstanceListView> ListSnapshotAsync(
        IReadOnlyCollection<WorkflowExecutionState> states,
        IActivityInspectionContextAsync authorization,
        ListWorkflowInstances request,
        CancellationToken cancellationToken) =>
        new WorkflowInstanceListProjection(authorization, (query, token) =>
        {
            token.ThrowIfCancellationRequested();
            return new(InMemoryWorkflowExecutionHistoryPage.Read(states, query));
        }).ListAsync(request, cancellationToken);

    private static bool TryParseStatus(string? value, out WorkflowExecutionStatus? status)
    {
        status = null;
        if (string.IsNullOrWhiteSpace(value))
            return true;
        if (!Enum.TryParse<WorkflowExecutionStatus>(value, ignoreCase: true, out var parsed) || !Enum.IsDefined(parsed))
            return false;
        status = parsed;
        return true;
    }

    private static string? EmptyToNull(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;
}
