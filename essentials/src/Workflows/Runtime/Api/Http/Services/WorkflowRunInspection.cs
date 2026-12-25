using Elsa.Workflows.Runtime.Inspection.Core;
using System.Text.Json;
using Elsa.Tasks.Core;
using Elsa.Workflows.Runtime.Api.Contracts;
using Elsa.Workflows.Runtime.Api.Handlers;
using Elsa.Workflows.Runtime.Api.Models;
using Elsa.Workflows.Runtime.Api.Requests;
using Elsa.Workflows.Runtime.Core.Constants;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;
using Microsoft.Extensions.DependencyInjection;

namespace Elsa.Workflows.Runtime.Api.Services;

/// <summary>
/// The default <see cref="IWorkflowRunInspection"/>: the reads the run endpoints make, through the same services, mapped to
/// the Core models. <c>GET runtime/workflows/instances/{id}</c> gives the instance, its incidents and one page of its
/// activity executions; <c>.../activity-executions/{activityExecutionId}</c> the selected execution. Each service applies the
/// run endpoints' own per-run authority for the current request, so this read is never broader than the run page's. It
/// decides no endpoint permission; the consumer does.
/// </summary>
/// <remarks>
/// It is stricter than the run page, because its consumer discloses to a model rather than to the actor's own screen: it
/// resolves no recorded value and reports that as unsupported, and an incident message that could echo a sensitive input,
/// along its causal chain, or that a child-control consumer raised or poisoned scheduler work recorded, is withheld, even
/// with value inspection. An activity execution an incident names but whose inspection record is gone is reported as pruned.
/// </remarks>
internal sealed class WorkflowRunInspection(
    IWorkflowInstanceDetailsService details,
    IActivityExecutionInspectionService activities,
    TimeProvider timeProvider,
    IWorkflowExecutableInspection executables) : IWorkflowRunInspection
{
    internal const string SensitiveIncidentMessage = "Incident details are withheld because their text could echo a sensitive input or data this read cannot inspect.";

    public async ValueTask<WorkflowRunInspectionDetails?> GetAsync(WorkflowRunInspectionRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();
        // The read is attributed to its start: everything it reports is as of this time or later.
        var readAt = timeProvider.GetUtcNow();
        var id = request.WorkflowExecutionId;
        if (string.IsNullOrWhiteSpace(id)) return null;
        var pageSize = Math.Clamp(request.ActivityPageSize, 1, WorkflowRunInspectionRequest.MaxActivityPageSize);
        var view = await details.GetAsync(new GetWorkflowInstance(id, pageSize, request.ActivityContinuationToken), cancellationToken);
        if (view is null || view.Instance.WorkflowExecutionId != id) return null;
        var canInspectValues = view.Permissions?.CanInspectValues == true;
        var sensitive = await SensitiveNodesAsync(view.Instance.ArtifactId, cancellationToken);
        // One verdict per activity execution (its Executable node and its own value evidence), shared by every incident that
        // names it, directly or as its causal child, and bounded in reads.
        var lookups = new Dictionary<string, bool>(StringComparer.Ordinal);
        var chain = new IncidentChain(view.Incidents);
        var selection = string.IsNullOrWhiteSpace(request.ActivityExecutionId) ? null
            : await SelectAsync(view, request.ActivityExecutionId, canInspectValues, sensitive, lookups, chain, cancellationToken);
        var incidents = new List<WorkflowRunInspectionIncident>();
        foreach (var incident in view.Incidents)
        {
            // Only a caller with value inspection reads incident messages at all, so only then is their sensitivity established.
            var sensitiveInputs = canInspectValues && await IncidentSensitiveAsync(id, incident.ActivityExecutionId, incident.ExecutableNodeId,
                incident.Metadata, chain, sensitive, lookups, depth: 0, cancellationToken);
            incidents.Add(Incident(incident.IncidentId, incident.ActivityExecutionId, incident.ExecutableNodeId, incident.Severity, incident.Status,
                incident.FailureType, incident.Message, incident.IsBlocking, incident.CreatedAt, incident.ResolvedAt, canInspectValues, sensitiveInputs));
        }
        return new(
            Instance(view.Instance),
            incidents,
            new(view.Activities.Select(Summary).ToArray(), view.Instance.ActivityCount, view.ActivityNextContinuationToken),
            selection,
            canInspectValues,
            CanResolveValues: false,
            view.PersistenceMode,
            view.InspectionGranularity,
            readAt);
    }

    // The executable nodes with a sensitive input binding; null (every node treated as sensitive) when the Executable cannot be read.
    private async Task<HashSet<string>?> SensitiveNodesAsync(string artifactId, CancellationToken cancellationToken)
    {
        var executable = await executables.GetAsync(artifactId, cancellationToken);
        if (executable is null) return null;
        var nodes = new HashSet<string>(StringComparer.Ordinal);
        void Visit(WorkflowExecutableInspectionNode node)
        {
            if (node.Inputs.Any(input => input.IsSensitive)) nodes.Add(node.ExecutableNodeId);
            foreach (var slot in node.Slots) foreach (var child in slot.Nodes) Visit(child);
        }
        Visit(executable.RootActivity);
        return nodes;
    }

    // Whether a node may carry a sensitive input binding: unknown (no node, or no readable Executable) counts as sensitive.
    private static bool IsSensitiveNode(string? executableNodeId, HashSet<string>? sensitive) =>
        executableNodeId is null || sensitive is null || sensitive.Contains(executableNodeId);

    /// <summary>
    /// At most this many activity executions are read to establish their incidents' sensitivity; every execution beyond it is
    /// withheld, and that verdict is cached, so a Run with thousands of incidents costs a bounded number of reads.
    /// </summary>
    internal const int SensitivityLookupLimit = 32;

    /// <summary>How deep a propagated incident's causal chain is followed before its message counts as sensitive.</summary>
    internal const int CausalDepthLimit = 8;

    // The sub-status the runtime's child-control delivery records on a thrown consumer fault.
    private const string ChildControlFaulted = "ChildControlFaulted";

    /// <summary>
    /// Whether an incident's message may echo a sensitive input. Non-sensitivity must be established from both sources, the
    /// Executable's input bindings and the activity execution's own value evidence, for the activity the incident names and,
    /// when it propagated from a child's fault, for that causal activity execution too (the fault recorder's causal execution,
    /// a structural parent's completed child, or the child whose parent notification the parent was handling), and so on
    /// through that child's own incidents in this Run, because a propagated message can carry a descendant's text. An
    /// incident without an activity execution, whose causal execution is blank or named only partly, whose chain is deeper
    /// than the bound, raised by a child-control consumer, or recorded for poisoned scheduler work, counts as sensitive.
    /// </summary>
    private async Task<bool> IncidentSensitiveAsync(string workflowExecutionId, string? activityExecutionId, string? executableNodeId,
        IReadOnlyDictionary<string, string> metadata, IncidentChain chain, HashSet<string>? sensitive,
        Dictionary<string, bool> lookups, int depth, CancellationToken cancellationToken)
    {
        if (activityExecutionId is null) return true;
        // Withheld outright: a child-control consumer received batches the called workflow's own Run produced, which this
        // one-Run read cannot inspect (every fault arm names the calling child; a thrown arm recorded before that only carries
        // its sub-status), and a poisoned scheduler work item's message embeds an arbitrary handler's exception text.
        if (metadata.ContainsKey(RuntimeMetadataKeys.ChildControlActivityExecutionId)
            || metadata.TryGetValue(RuntimeMetadataKeys.FaultSubStatus, out var subStatus) && subStatus == ChildControlFaulted
            || metadata.TryGetValue(RuntimeMetadataKeys.CheckpointReason, out var reason) && reason == RuntimeIncidentFailureTypes.SchedulerWorkPoisoned)
            return true;
        if (await ActivitySensitiveAsync(workflowExecutionId, activityExecutionId, executableNodeId, sensitive, lookups, cancellationToken)) return true;
        // A causal child: the fault recorder's, a structural parent's completed child, or the child
        // whose notification the parent's handler received. A key that is present but blank, or a causal
        // node or incident without its activity execution, cannot be established non-sensitive.
        foreach (var key in new[]
                 {
                     RuntimeMetadataKeys.CausalActivityExecutionId, RuntimeMetadataKeys.CompletedChildActivityExecutionId,
                     RuntimeMetadataKeys.NotifyingChildActivityExecutionId
                 })
        {
            if (!metadata.TryGetValue(key, out var child)) continue;
            if (string.IsNullOrWhiteSpace(child)) return true;
            var childNode = key == RuntimeMetadataKeys.CausalActivityExecutionId && metadata.TryGetValue(RuntimeMetadataKeys.CausalExecutableNodeId, out var node)
                            && !string.IsNullOrWhiteSpace(node) ? node : null;
            if (await ActivitySensitiveAsync(workflowExecutionId, child, childNode, sensitive, lookups, cancellationToken)) return true;
            if (child != activityExecutionId && await ChainSensitiveAsync(workflowExecutionId, child, chain, sensitive, lookups, depth, cancellationToken))
                return true;
        }
        return !metadata.ContainsKey(RuntimeMetadataKeys.CausalActivityExecutionId)
               && (metadata.ContainsKey(RuntimeMetadataKeys.CausalExecutableNodeId) || metadata.ContainsKey(RuntimeMetadataKeys.CausalIncidentId));
    }

    /// <summary>
    /// Whether a causal child's own incidents make the chain sensitive: its propagated message may carry a deeper descendant's
    /// text (a nested BPMN process copies its child's fault message). Each child's verdict is computed once per read; it reads
    /// as sensitive while it is being computed, which ends a cycle, and a chain deeper than the bound counts as sensitive.
    /// </summary>
    private async Task<bool> ChainSensitiveAsync(string workflowExecutionId, string child, IncidentChain chain, HashSet<string>? sensitive,
        Dictionary<string, bool> lookups, int depth, CancellationToken cancellationToken)
    {
        if (chain.Verdicts.TryGetValue(child, out var known)) return known;
        if (depth + 1 >= CausalDepthLimit) return chain.Verdicts[child] = true;
        chain.Verdicts[child] = true;
        foreach (var incident in chain.ByActivity[child])
        {
            if (await IncidentSensitiveAsync(workflowExecutionId, child, incident.ExecutableNodeId, incident.Metadata, chain, sensitive, lookups,
                    depth + 1, cancellationToken))
                return true;
        }
        return chain.Verdicts[child] = false;
    }

    /// <summary>The Run's incidents by the activity execution each names, with each causal child's chain verdict.</summary>
    private sealed class IncidentChain(IEnumerable<IncidentStateView> incidents)
    {
        public ILookup<string?, IncidentStateView> ByActivity { get; } = incidents.ToLookup(item => item.ActivityExecutionId, StringComparer.Ordinal);
        public Dictionary<string, bool> Verdicts { get; } = new(StringComparer.Ordinal);
    }

    /// <summary>
    /// Whether one activity execution may carry a sensitive input: its node (the one named, and the execution's own) has a
    /// sensitive binding in the Executable, or its value evidence holds a sensitive input. An unreadable Executable or
    /// execution, a backend without activity inspection, or an execution beyond the lookup bound counts as sensitive.
    /// </summary>
    private async Task<bool> ActivitySensitiveAsync(string workflowExecutionId, string activityExecutionId, string? executableNodeId, HashSet<string>? sensitive,
        Dictionary<string, bool> lookups, CancellationToken cancellationToken)
    {
        if (sensitive is null || executableNodeId is not null && sensitive.Contains(executableNodeId)) return true;
        if (lookups.TryGetValue(activityExecutionId, out var known)) return known;
        if (lookups.Count >= SensitivityLookupLimit) return lookups[activityExecutionId] = true;
        var execution = await activities.GetAsync(new GetActivityExecution(workflowExecutionId, activityExecutionId), cancellationToken);
        return lookups[activityExecutionId] = execution is null || execution.WorkflowExecutionId != workflowExecutionId
            || execution.ActivityExecutionId != activityExecutionId || IsSensitiveNode(execution.ExecutableNodeId, sensitive) || HasSensitiveInput(execution);
    }

    private static bool HasSensitiveInput(ActivityExecutionInspectionView execution) =>
        execution.ValueSnapshots.Any(item => item.IsSensitive && item.Subject == nameof(ActivityExecutionInspectionValueSubject.ActivityInput));

    private async Task<WorkflowRunInspectionSelection> SelectAsync(WorkflowInstanceDetailsView run, string activityExecutionId, bool canInspectValues,
        HashSet<string>? sensitive, Dictionary<string, bool> lookups, IncidentChain chain, CancellationToken cancellationToken)
    {
        var workflowExecutionId = run.Instance.WorkflowExecutionId;
        var execution = await activities.GetAsync(new GetActivityExecution(workflowExecutionId, activityExecutionId), cancellationToken);
        if (execution is null || execution.WorkflowExecutionId != workflowExecutionId || execution.ActivityExecutionId != activityExecutionId)
        {
            // Recorded for this Run but no longer inspectable: pruned. "Recorded" does not depend on the caller's page: an
            // incident of the Run names it. Otherwise the Run has no such execution.
            var recorded = run.Incidents.Any(item => item.ActivityExecutionId == activityExecutionId);
            lookups[activityExecutionId] = true;
            return new(activityExecutionId, null, recorded ? WorkflowRunUnavailableReason.Pruned : null);
        }
        var values = execution.ValueSnapshots.Select(Value).ToArray();
        var nodeSensitive = IsSensitiveNode(execution.ExecutableNodeId, sensitive) || HasSensitiveInput(execution);
        lookups[activityExecutionId] = nodeSensitive;
        // Each of its incidents: the selected activity's own sensitivity, and that of a causal child it propagated from.
        var incidents = new List<WorkflowRunInspectionIncident>();
        foreach (var incident in execution.Incidents)
        {
            var sensitiveInputs = canInspectValues && (nodeSensitive || await IncidentSensitiveAsync(workflowExecutionId, activityExecutionId,
                execution.ExecutableNodeId, incident.Metadata, chain, sensitive, lookups, depth: 0, cancellationToken));
            incidents.Add(Incident(incident.IncidentId, execution.ActivityExecutionId, execution.ExecutableNodeId,
                incident.Severity, incident.Status, incident.FailureType, incident.Message, incident.IsBlocking, incident.CreatedAt, incident.ResolvedAt,
                canInspectValues, sensitiveInputs));
        }
        var summary = new WorkflowRunInspectionActivitySummary(execution.ActivityExecutionId, execution.ExecutableNodeId, execution.AuthoredActivityId,
            execution.ActivityType, execution.ActivityTypeVersion, execution.Status, execution.SubStatus, execution.ExecutionSequence, execution.ScheduledAt,
            execution.StartedAt, execution.CompletedAt, execution.OutcomeNames.ToArray(), execution.Bookmarks.Count, execution.Incidents.Count);
        // The selected activity's sensitivity (its Executable node or its own value evidence) covers its incidents and state view.
        return new(activityExecutionId, new(summary, execution.Provenance.ParentActivityExecutionId, execution.Provenance.SchedulingActivityExecutionId,
            execution.Attempt?.AttemptNumber,
            execution.Bookmarks.Select(bookmark => new WorkflowRunInspectionBookmark(bookmark.Identity.BookmarkId, bookmark.StimulusType, bookmark.CreatedAt,
                bookmark.ExpiresAt)).ToArray(),
            incidents,
            values,
            new(false, nodeSensitive ? null : WorkflowRunUnavailableReason.Unsupported, null, null, null, Withheld: nodeSensitive)),
            null);
    }

    // The evidence record as the activity execution read discloses it, without the value: this read resolves none.
    private static WorkflowRunInspectionValue Value(ActivityExecutionInspectionValueSnapshotView snapshot)
    {
        // A withheld record has no value, whatever it carries. A sensitive value is withheld too, even when a capture policy
        // captured it; the run page's own payload read stays the only way to see it.
        var (disclosure, reason) = snapshot.WithheldKind is not null || snapshot.IsSensitive
            ? (WorkflowRunValueDisclosure.Withheld, (WorkflowRunUnavailableReason?)null)
            : (WorkflowRunValueDisclosure.Unavailable, (snapshot.CaptureState, snapshot.AccessState) switch
            {
                ("notCaptured" or "metadataOnly" or "captureFailed" or "unavailable", _) => WorkflowRunUnavailableReason.NotCaptured,
                (_, "redacted" or "resolutionPermissionRequired") => WorkflowRunUnavailableReason.NotPermitted,
                (_, "resolutionAvailable") => WorkflowRunUnavailableReason.Unsupported,
                _ => WorkflowRunUnavailableReason.NotCaptured
            });
        return new(snapshot.EvidenceId, snapshot.Name, snapshot.Subject, snapshot.InputKey, snapshot.CaptureMode, snapshot.CaptureState,
            snapshot.AccessState ?? "unavailable", snapshot.IsSensitive, snapshot.CapturedAt, snapshot.CaptureReason, snapshot.Type?.Kind, snapshot.Type?.Id,
            snapshot.WithheldKind, snapshot.SecretReferenceName, disclosure, reason, null);
    }

    private static WorkflowRunInspectionInstance Instance(WorkflowInstanceSummaryView instance) =>
        new(instance.WorkflowExecutionId, instance.ArtifactId, instance.ArtifactHash, instance.DefinitionId, instance.DefinitionVersionId, instance.ArtifactVersion,
            instance.Status, instance.SubStatus, instance.RunKind,
            Enum.TryParse<WorkflowExecutionStatus>(instance.Status, ignoreCase: false, out var status) && status.IsTerminal(),
            instance.CreatedAt, instance.StartedAt, instance.UpdatedAt, instance.CompletedAt, instance.ParentWorkflowExecutionId, instance.ActivityCount,
            instance.IncidentCount, instance.ActiveIncidentCount, instance.BlockingIncidentCount, instance.SourceReferenceId, instance.PublicationId);

    // Without value inspection the message is the endpoints' own redaction; with it, an incident of an activity with a
    // sensitive input is withheld here as well, because its exception text can echo that input.
    private static WorkflowRunInspectionIncident Incident(string incidentId, string? activityExecutionId, string? executableNodeId, string severity, string status,
        string failureType, string message, bool isBlocking, DateTimeOffset createdAt, DateTimeOffset? resolvedAt, bool canInspectValues, bool sensitiveInputs)
    {
        var withheld = canInspectValues && sensitiveInputs;
        return new(incidentId, activityExecutionId, executableNodeId, severity, status, failureType, withheld ? SensitiveIncidentMessage : message,
            !canInspectValues || withheld, sensitiveInputs, isBlocking, createdAt, resolvedAt);
    }

    private static WorkflowRunInspectionActivitySummary Summary(ActivityExecutionInspectionSummaryView activity) =>
        new(activity.ActivityExecutionId, activity.ExecutableNodeId, activity.AuthoredActivityId, activity.ActivityType, activity.ActivityTypeVersion, activity.Status,
            activity.SubStatus, activity.ExecutionSequence, activity.ScheduledAt, activity.StartedAt, activity.CompletedAt, activity.OutcomeNames.ToArray(),
            activity.BookmarkCount, activity.IncidentCount);
}

/// <summary>Rejects a second <see cref="IWorkflowRunInspection"/> registration at startup (constitution-framework §2.6.2).</summary>
internal sealed class WorkflowRunInspectionStartupTask(IServiceCollection registrations) : IStartupTask
{
    internal bool Owns(IServiceCollection collection) => ReferenceEquals(registrations, collection);

    public Task ExecuteAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Validate(registrations);
        return Task.CompletedTask;
    }

    /// <summary>Throws when the collection holds more than one Run inspection registration.</summary>
    internal static void Validate(IServiceCollection registrations)
    {
        if (registrations.Count(item => item.ServiceType == typeof(IWorkflowRunInspection)) > 1)
            throw new InvalidOperationException("IWorkflowRunInspection has multiple registrations; select one explicit workflow Run inspection.");
    }
}
