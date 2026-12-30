using System.Security.Cryptography;
using System.Text;
using Elsa.Persistence.Core.Contracts;
using Elsa.Workflows.Runtime.Api.Handlers;
using Elsa.Workflows.Runtime.Api.Models;
using Elsa.Workflows.Runtime.Api.Requests;
using Elsa.Workflows.Runtime.Api.ValueAccess;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Inspection.Core;
using Elsa.Workflows.Engine.Serving;
using Elsa.Actors.Core;
using Elsa.Workflows.Engine.Core;
using Elsa.Workflows.Engine.Model.WorkflowActors;

namespace Elsa.Workflows.Runtime.Api;

/// <summary>
/// An engine shell's workflow-instance list (Studio's Runs page): the runs in the host's bound tenant that the caller may
/// inspect, newest first by their end or, while they run, their start. The foundation filters by status, definition,
/// correlation id, time and the need for attention. An artifact, a suspended run and the caller's authorization are
/// tested here, on the runs it returns.
/// </summary>
internal sealed class EngineWorkflowInstanceListService(
    EngineRuns runs,
    IWorkflowExecutableStore executables,
    IPersistenceAccessContextAccessor access,
    IActivityInspectionContextAsync authorization,
    EngineRunManagementAccess management,
    WorkflowValueAccessAudit audit) : IWorkflowInstanceListService
{
    /// <summary>
    /// The foundation pages one request reads at most. A request that reaches it returns the runs it found, perhaps none,
    /// and a cursor that goes on from there. The array route returns no cursor, so it has no such limit.
    /// </summary>
    private const int MaxReads = 20;

    public async Task<WorkflowInstanceListView> ListAsync(ListWorkflowInstances request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var knownStatus = TryParse<WorkflowExecutionStatus>(request.Status, out var status);
        if (!TryParse<WorkflowRunKind>(request.RunKind, out var kind))
            throw new ArgumentException($"The workflow run kind '{request.RunKind}' is invalid.", nameof(request));
        var query = new WorkflowExecutionStatePageQuery(request.PageSize, DefinitionId: EmptyToNull(request.DefinitionId), Status: status,
            RunKind: kind, From: request.From, To: request.To, CorrelationId: EmptyToNull(request.CorrelationId),
            WorkflowExecutionId: EmptyToNull(request.WorkflowExecutionId), ArtifactId: EmptyToNull(request.ArtifactId),
            NeedsAttention: request.NeedsAttention ?? false, Cursor: EmptyToNull(request.Cursor));
        query.Validate();
        if (!knownStatus || !EngineRunStates.CanReadTenant(access.Current, runs.Tenant)) return new([], null, false, 0);

        var identities = new Dictionary<string, WorkflowExecutableIdentity?>(StringComparer.Ordinal);
        var (states, next) = query.WorkflowExecutionId is { } id
            ? (await FindAsync(new(id), query, identities, cancellationToken), null)
            : await ReadAsync(query, request.IsLegacyArray ? int.MaxValue : MaxReads, identities, cancellationToken);
        return new(await SummarizeAsync(states, cancellationToken), next is { } position ? HostFilters(query) + position : null, next is not null, states.Count);
    }

    private async ValueTask<IReadOnlyList<WorkflowExecutionState>> FindAsync(ActorRef actor, WorkflowExecutionStatePageQuery query,
        Dictionary<string, WorkflowExecutableIdentity?> identities, CancellationToken cancellationToken) =>
        (await runs.GetAsync(actor, cancellationToken)).Run is { Run.TestStart: null } found &&
        await SelectAsync(found.View, found.Run, query, identities, cancellationToken) is { } state ? [state] : [];

    private async ValueTask<(IReadOnlyList<WorkflowExecutionState> States, string? Next)> ReadAsync(WorkflowExecutionStatePageQuery query, int maxReads,
        Dictionary<string, WorkflowExecutableIdentity?> identities, CancellationToken cancellationToken)
    {
        var lists = EngineRunLists.Open(runs, Filters(query), ContinueFrom(query));
        // The foundation tested the time, on the moment it listed the run. That is slightly after the start a run records.
        var rest = query with { From = null, To = null };
        var states = new List<WorkflowExecutionState>(query.PageSize);
        while (states.Count < query.PageSize && await lists.TakeNewestAsync(maxReads, cancellationToken) is { } candidate)
            if (await SelectAsync(candidate.View, candidate.Run, rest, identities, cancellationToken) is { } state)
                states.Add(state);
        return (states, lists.Position);
    }

    /// <summary>
    /// The foundation's lists that together hold the runs. A list tests one status, and the label is only quick to find among
    /// the few runs that have not ended, so the runs that need attention are two lists.
    /// </summary>
    private static IReadOnlyList<ActorQuery> Filters(WorkflowExecutionStatePageQuery query)
    {
        var filter = new ActorQuery(Status: ActorStatusOf(query.Status), Labels: Labels(query),
            From: query.From?.ToUnixTimeMilliseconds(), To: query.To?.ToUnixTimeMilliseconds(), Order: ActorListOrder.NewestFirst);
        if (!query.NeedsAttention) return [filter];
        ActorQuery[] attention =
        [
            filter with { Status = ActorStatus.Faulted },
            filter with
            {
                Status = ActorStatus.Running,
                Labels = new Dictionary<string, string>(filter.Labels ?? new Dictionary<string, string>())
                    { [Elsa.Workflows.Engine.Model.NativeLabels.AwaitsRetry] = Elsa.Workflows.Engine.Model.NativeLabels.Yes }
            }
        ];
        return [.. attention.Where(list => filter.Status is null || filter.Status == list.Status)];
    }

    /// <summary>The foundation refuses a cursor of another query, but it does not know the filters the host tests itself.</summary>
    private static string? ContinueFrom(WorkflowExecutionStatePageQuery query)
    {
        if (query.Cursor is not { } cursor) return null;
        var filters = HostFilters(query);
        return cursor.StartsWith(filters, StringComparison.Ordinal)
            ? cursor[filters.Length..]
            : throw new ArgumentException("The cursor does not match this list of workflow instances.", nameof(query));
    }

    private static string HostFilters(WorkflowExecutionStatePageQuery query) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"{query.Status}|{query.RunKind}|{query.ArtifactId}|{query.NeedsAttention}")))[..16] + ".";

    /// <summary>The run's state when it matches the query and the caller may see it there.</summary>
    private async ValueTask<WorkflowExecutionState?> SelectAsync(ActorView view, WorkflowRunHeader run, WorkflowExecutionStatePageQuery query,
        Dictionary<string, WorkflowExecutableIdentity?> identities, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!identities.TryGetValue(run.Workflow, out var identity))
            identities[run.Workflow] = identity = (await executables.FindAsync(run.Workflow, cancellationToken))?.Identity;
        var state = EngineRunStates.From(view, run, identity, runs.Tenant.Tenant);
        return WorkflowExecutionStateHistory.Matches(state, query) &&
            await authorization.CanInspectStructureAsync(state, cancellationToken) &&
            // A correlation id is a sensitive value: a filter on it must not reveal which run has it.
            (query.CorrelationId is null || await authorization.CanInspectSensitiveValuesAsync(state, cancellationToken)) ? state : null;
    }

    private async ValueTask<IReadOnlyCollection<WorkflowInstanceSummaryView>> SummarizeAsync(IReadOnlyList<WorkflowExecutionState> states,
        CancellationToken cancellationToken)
    {
        if (states.Count == 0) return [];
        var caller = await management.GetCallerAsync(cancellationToken);
        var items = new List<WorkflowInstanceSummaryView>(states.Count);
        foreach (var state in states)
        {
            var values = await authorization.CanInspectSensitiveValuesAsync(state, cancellationToken);
            items.Add(WorkflowInstanceSummaryView.From(state, canInspectSensitiveValues: values) with
            {
                CanManage = await management.CanManageAsync(caller, state, cancellationToken)
            });
        }
        var disclosed = items.Where(item => item.CorrelationId is not null || item.InstanceName is not null).Select(item => item.WorkflowExecutionId).ToArray();
        if (disclosed.Length > 0) await audit.RunsListedAsync(disclosed, runs.Tenant.Tenant, cancellationToken);
        return items;
    }

    private static ActorStatus? ActorStatusOf(WorkflowExecutionStatus? status) => status switch
    {
        null => null,
        WorkflowExecutionStatus.Completed => ActorStatus.Finished,
        WorkflowExecutionStatus.Faulted => ActorStatus.Faulted,
        WorkflowExecutionStatus.Cancelled => ActorStatus.Cancelled,
        _ => ActorStatus.Running
    };

    private static Dictionary<string, string>? Labels(WorkflowExecutionStatePageQuery query)
    {
        var labels = new Dictionary<string, string>();
        if (query.DefinitionId is { } definition) labels["definition"] = definition;
        if (query.CorrelationId is { } correlation) labels[Elsa.Workflows.Engine.Model.NativeLabels.CorrelationId] = correlation;
        return labels.Count == 0 ? null : labels;
    }

    private static bool TryParse<T>(string? value, out T? parsed) where T : struct, Enum
    {
        parsed = null;
        if (string.IsNullOrWhiteSpace(value)) return true;
        if (!Enum.TryParse<T>(value, ignoreCase: true, out var result) || !Enum.IsDefined(result)) return false;
        parsed = result;
        return true;
    }

    private static string? EmptyToNull(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;
}
