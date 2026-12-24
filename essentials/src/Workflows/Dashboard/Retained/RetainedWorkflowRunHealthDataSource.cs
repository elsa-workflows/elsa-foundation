using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Inspection.Core;

namespace Elsa.Workflows.Dashboard;

/// <summary>
/// Counts the runs the selected runtime retains and the caller may inspect. Statistics are unavailable when the shell
/// has no retained run source.
/// </summary>
/// <remarks>
/// Each query reads the tenant's retained runs, up to a fixed limit. The source holds a run's status and times and no
/// incident counts, so those stay unknown.
/// </remarks>
public sealed class RetainedWorkflowRunHealthDataSource(
    IWorkflowRetainedRunSource? runs = null,
    IActivityInspectionContextAsync? inspection = null) : IWorkflowRunHealthDataSource
{
    private const int MaximumSourceRows = 100_000;
    private const int MaximumBucketCount = 744;
    private const int MaximumTopDefinitions = 5;

    public bool IsAvailable => runs is not null && inspection is not null;

    public async ValueTask<WorkflowRunHealthAggregate?> QueryAsync(
        WorkflowRunHealthDataQuery request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (runs is null || inspection is null)
            throw new InvalidOperationException("Unavailable workflow run-health providers cannot execute queries.");
        if (request.Buckets.Count > MaximumBucketCount)
            throw new WorkflowRunHealthQueryException(
                $"At most {MaximumBucketCount} workflow run-health buckets may be queried at once.");

        var query = request.Query;
        var buckets = request.Buckets.Select(range => new Counts(range)).ToArray();
        var failures = new Dictionary<string, int>(StringComparer.Ordinal);
        var running = 0;
        var examined = 0;
        var (counted, refused) = (false, false);
        await foreach (var run in runs.ReadAsync(query.TenantId, cancellationToken))
        {
            if (++examined > MaximumSourceRows)
                throw new WorkflowRunHealthQueryException("The workflow run-health query exceeds its bounded source-row limit.");
            if (run is null || !query.IncludeTestRuns && run.RunKind == WorkflowRunKind.TestRun)
                continue;
            var bucket = run.StartedAt is { } startedAt
                ? Array.Find(buckets, candidate => startedAt >= candidate.Range.From && startedAt < candidate.Range.To)
                : null;
            if (bucket is null && run.Status != WorkflowExecutionStatus.Running)
                continue;
            if (run.TenantId != query.TenantId)
                continue;
            if (!await inspection.CanInspectStructureAsync(run, cancellationToken))
            {
                refused = true;
                continue;
            }
            counted = true;

            if (run.Status == WorkflowExecutionStatus.Running)
                running++;
            if (bucket is null)
                continue;
            bucket.Add(run.Status);
            if (run.Status != WorkflowExecutionStatus.Faulted)
                continue;
            var definition = run.PinnedSource?.DefinitionId ?? run.PinnedExecutable.DefinitionId;
            failures[definition] = failures.GetValueOrDefault(definition) + 1;
        }

        // Zeros would tell a caller who may inspect none of the runs that there were none.
        if (refused && !counted)
            return null;
        return new WorkflowRunHealthAggregate(
            buckets.Sum(bucket => bucket.Started),
            buckets.Sum(bucket => bucket.Succeeded),
            buckets.Sum(bucket => bucket.Failed),
            buckets.Sum(bucket => bucket.Cancelled),
            buckets.Sum(bucket => bucket.Incomplete),
            IncidentBearingRunCount: null,
            IncidentCount: null,
            running,
            [.. buckets.Select(bucket => bucket.ToSnapshot())],
            [.. failures
                .OrderByDescending(pair => pair.Value)
                .ThenBy(pair => pair.Key, StringComparer.Ordinal)
                .Take(MaximumTopDefinitions)
                .Select(pair => new WorkflowFailureDefinitionSnapshot(pair.Key, pair.Value))]);
    }

    private sealed class Counts(WorkflowRunHealthBucketRange range)
    {
        public WorkflowRunHealthBucketRange Range { get; } = range;
        public int Started { get; private set; }
        public int Succeeded { get; private set; }
        public int Failed { get; private set; }
        public int Cancelled { get; private set; }
        public int Incomplete => Started - Succeeded - Failed - Cancelled;

        public void Add(WorkflowExecutionStatus status)
        {
            Started++;
            if (status == WorkflowExecutionStatus.Completed) Succeeded++;
            else if (status == WorkflowExecutionStatus.Faulted) Failed++;
            else if (status == WorkflowExecutionStatus.Cancelled) Cancelled++;
        }

        public WorkflowRunHealthBucket ToSnapshot() =>
            new(Range.From, Range.To, Started, Succeeded, Failed, Cancelled, Incomplete,
                IncidentBearingRunCount: null, IncidentCount: null);
    }
}
