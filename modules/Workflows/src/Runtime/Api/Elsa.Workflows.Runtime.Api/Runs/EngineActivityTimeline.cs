using Elsa.Expressions.Core.Models;
using System.Collections.Frozen;
using System.Globalization;
using System.Text.Json;
using Elsa.Workflows.Runtime.Core.Constants;
using Elsa.Workflows.Runtime.Core.Incidents;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Engine.Serving;
using Elsa.Actors.Core;
using Elsa.Workflows.Engine.Core;
using Elsa.Workflows.Engine.Model;
using Elsa.Workflows.Engine.Model.WorkflowActors;

namespace Elsa.Workflows.Runtime.Api;

internal sealed class EngineActivityTimeline(EngineRuns runs)
{
    /// <summary>The causation kind of an incident a container raised because its child faulted.</summary>
    internal const string ChildFault = "child-fault";

    /// <param name="Incidents">Each incident of <paramref name="Activities"/> with the step it is on, in the order the journal records them.</param>
    /// <param name="Stopped">The activities without an end of their own, which the cancellation of the run closed.</param>
    internal sealed record Snapshot(RunActivities Activities, long? Revision, IReadOnlyList<StepIncident> Incidents,
        IReadOnlySet<string> Stopped);

    internal sealed record StepIncident(string ActivityExecutionId, string ExecutableNodeId, ActivityExecutionIncidentSummary Incident);

    internal static bool Supports(WorkflowRunHeader? run) =>
        run is { Model: NativeExecutionModel.ModelKey, History: Elsa.Actors.Core.History.Full };

    internal async Task<Snapshot?> OpenAsync(EngineRunReader.Run run, long? upperRevision, string? activity, CancellationToken cancellationToken)
    {
        var actor = new ActorRef(run.State.WorkflowExecutionId);
        var header = run.Header;
        if (!Supports(header))
            return upperRevision is null ? new Snapshot(new([]), null, [], new HashSet<string>()) : null;

        var source = run.IsolatedReads ?? runs;
        var frames = new Dictionary<string, JournalFrame>(StringComparer.Ordinal);
        var scheduled = new Dictionary<string, DateTimeOffset>(StringComparer.Ordinal);
        var started = new HashSet<string>(StringComparer.Ordinal);
        // Warnings a step raised before its frame started (while its inputs were evaluated), by frame (#6795).
        var early = new Dictionary<string, List<ExecutionWarning>>(StringComparer.Ordinal);
        var incidents = new List<StepIncident>();
        // Of every frame, whichever activity the read is for: how many incidents it raised, and the last blocking one a child of it raised.
        var raisedBy = new Dictionary<string, int>(StringComparer.Ordinal);
        var raisedUnder = new Dictionary<string, (string Frame, string Node, string Incident)>(StringComparer.Ordinal);
        // The retry that made a frame, whichever activity the read is for, because attempts are counted along the chain.
        var retries = new Dictionary<string, ActivityExecutionRetry>(StringComparer.Ordinal);
        long sequence = 0;
        long? revision = null;
        DateTimeOffset? turnTime = null;
        var typedRevision = false;
        DateTimeOffset? cancelledAt = null;
        PageToken? from = null;
        var finished = false;
        var ended = false;
        var held = false;
        while (!finished)
        {
            var page = await source.TailAsync(actor, from, cancellationToken);
            if (from is null)
            {
                if (page.JournalHeadRevision is { } head)
                {
                    upperRevision ??= head;
                    if (upperRevision > head) return null;
                    // A retained termination can bypass the model and therefore has no per-frame cancel entries.
                    if (page.JournalCancellation is { } cancellation && cancellation.Revision <= upperRevision)
                        cancelledAt = ReadTime(cancellation.At);
                }
                else if (page.Items.Count > 0)
                    throw new NotSupportedException("The engine journal reader does not expose its committed revision.");
            }
            if (page.Items.Count == 0) break;
            foreach (var entry in page.Items)
            {
                if (entry.Revision > upperRevision)
                {
                    finished = true;
                    break;
                }
                if (entry.Revision != revision)
                {
                    // A faulted activity read alone is read to the end of the turn that faulted it: its incident follows
                    // its end (#6727). One that waits for a retry is read on until the retry that resolves its incident.
                    if (ended && !(held && HasOpenIncident(activity)))
                    {
                        finished = true;
                        break;
                    }
                    revision = entry.Revision;
                    turnTime = null;
                    typedRevision = false;
                }
                if (Apply(entry.Entry))
                {
                    ended = true;
                    if (activity is not null && frames.GetValueOrDefault(activity)?.Status != ActivityExecutionStatus.Faulted)
                    {
                        finished = true;
                        break;
                    }
                }
            }
            if (page.Next is null) break;
            if (page.Next == from) throw new InvalidOperationException("The engine journal returned the same continuation.");
            from = page.Next;
        }

        // A retired run may lose its journal while pages are being read.
        if ((await source.GetAsync(actor, cancellationToken)).Run is not { } current ||
            current.Run.Workflow != header.Workflow || current.Run.TestStart != header.TestStart)
            return null;

        return new Snapshot(new(frames.Values.Select(Execution)), upperRevision, incidents,
            frames.Values.Where(IsStopped).Select(frame => frame.Id).ToHashSet(StringComparer.Ordinal));

        bool HasOpenIncident(string? id) => id is not null &&
            frames.GetValueOrDefault(id)?.Incidents is { Count: > 0 } raised && raised[^1].Status == IncidentStatus.Open;

        bool IsStopped(JournalFrame frame) => frame.CompletedAt is null && cancelledAt is not null;

        ActivityExecutionInspectionProjection Execution(JournalFrame recorded)
        {
            var frame = IsStopped(recorded)
                ? recorded with { Status = ActivityExecutionStatus.Cancelled, CompletedAt = cancelledAt }
                : recorded;
            var node = run.Executable?.NodesById.GetValueOrDefault(frame.Node);
            return new ActivityExecutionInspectionProjection(
                frame.Id, actor.Id, frame.Node, node?.AuthoredActivityId ?? frame.Node, node?.ActivityType ?? "", node?.ActivityTypeVersion ?? "",
                frame.Status, frame.Sequence, frame.ScheduledAt, frame.StartedAt, frame.CompletedAt,
                frame.CompletedAt ?? frame.StartedAt ?? frame.ScheduledAt, frame.Parent, frame.OutcomeNames ?? [], frame.Incidents ?? [], [], WorkflowStateMetadata(frame.WorkflowStateReceipt))
            {
                Warnings = frame.Warnings is { Count: > 0 } warnings ? warnings : null,
                Retry = retries.GetValueOrDefault(frame.Id)
            };
        }

        bool Apply(string entry)
        {
            using var json = JsonDocument.Parse(entry);
            if (NativeStructuralJournal.Read(json.RootElement, out var record))
            {
                typedRevision = true;
                if (record is { Kind: NativeJournalKind.Warning, Frame: { } warned })
                {
                    AddWarning(warned, new ExecutionWarning(record.Code!, record.Message!,
                        record.Severity == "Information" ? ExecutionWarningSeverity.Information : ExecutionWarningSeverity.Warning, record.Details));
                    return false;
                }
                if (record is { Kind: NativeJournalKind.Incident, Frame: { } faulted })
                {
                    AddIncident(faulted, record.Node, record.Parent, record.Code, record.Message, record.Open, DateTimeOffset.FromUnixTimeMilliseconds(record.At));
                    return false;
                }
                if (record is { Kind: NativeJournalKind.Retried, Frame: { } source })
                {
                    AddRetry(source, record.Successor!, record.Reason!, DateTimeOffset.FromUnixTimeMilliseconds(record.At));
                    return false;
                }
                return record is { Frame: { } frame } &&
                    ApplyFrame(record.Kind, frame, record.Node, record.Parent, DateTimeOffset.FromUnixTimeMilliseconds(record.At),
                        NativeWorkflowStateReceipt.Read(record.WorkflowStateReceipt), ReadTime(record.StartedAt), record.OutcomeNames);
            }
            if (activity is not null && json.RootElement.ValueKind == JsonValueKind.String &&
                json.RootElement.GetString()!.StartsWith($"intervention:{activity}:", StringComparison.Ordinal))
                held = true;
            if (typedRevision || json.RootElement.ValueKind != JsonValueKind.String ||
                json.RootElement.GetString() is not { Length: > 2 } text || text[1] != ':')
                return false;
            if (text[0] == 't')
            {
                turnTime = ReadTime(text.AsSpan(2));
                return false;
            }
            if (turnTime is not { } time) return false;
            var split = text.IndexOf(':', 2);
            if (split <= 2 || split == text.Length - 1) return false;
            var id = text[2..split];
            var value = text[(split + 1)..];
            if (text[0] == 'a') return ApplyFrame(NativeJournalKind.Scheduled, id, null, null, time);
            if (text[0] == 'b')
            {
                var parentAt = value.LastIndexOf(':');
                if (parentAt <= 0) return false;
                var parent = parentAt == value.Length - 1 ? null : value[(parentAt + 1)..];
                return ApplyFrame(NativeJournalKind.Started, id, value[..parentAt], parent, time);
            }
            if (text[0] == 'i')
            {
                AddIncident(id, value, null, null, null, false, time);
                return false;
            }
            var kind = text[0] switch
            {
                'c' => NativeJournalKind.Completed,
                'f' => NativeJournalKind.Faulted,
                'x' => NativeJournalKind.Cancelled,
                _ => NativeJournalKind.Turn
            };
            return ApplyFrame(kind, id, value, null, time);
        }

        // An incident the frame's fault raised under the workflow's incident strategy (#6727), as spec 140 FR-010/FR-011 leave
        // it: blocking under Fault, open under ContinueWithIncidents and while the activity waits for a retry.
        void AddIncident(string id, string? node, string? parent, string? code, string? message, bool open, DateTimeOffset time)
        {
            var incidentId = NativeStructuralJournal.IncidentId(id, raisedBy[id] = raisedBy.GetValueOrDefault(id) + 1);
            // A container is not told of an open incident: its child waits for an operator's retry, or the run continues with it.
            if (!open && parent is not null && node is not null) raisedUnder[parent] = (id, node, incidentId);
            if (!frames.TryGetValue(id, out var frame))
                if (node is null || NeverStarted(id, node, parent, time) is not { } refused) return;
                else frame = refused;
            var metadata = open ? FrozenDictionary<string, string>.Empty : Causation(id);
            var incident = new ActivityExecutionIncidentSummary(incidentId, IncidentSeverity.Error,
                open ? IncidentStatus.Open : IncidentStatus.Blocking, null, code ?? "", message ?? "", time, null, !open, metadata,
                ActivityExecutionIncidentCausation.From(metadata));
            frames[id] = frame with { Incidents = [.. frame.Incidents ?? [], incident] };
            incidents.Add(new(id, frame.Node, incident));
        }

        // A retry resolves the incident it was for. An attempt that fails again raises its own.
        void AddRetry(string id, string successor, string reason, DateTimeOffset time)
        {
            retries[successor] = new((retries.GetValueOrDefault(id)?.Attempt ?? 1) + 1, id, reason);
            if (!HasOpenIncident(id)) return;
            var frame = frames[id];
            var resolved = frame.Incidents![^1] with
            {
                Status = IncidentStatus.Resolved,
                ResolvedAt = time,
                ResolutionOutcome = new(IncidentResolutionActionKinds.OperatorRetry, time, strategy: null, systemSource: "operator")
            };
            frames[id] = frame with { Incidents = [.. frame.Incidents.SkipLast(1), resolved] };
            incidents[incidents.FindLastIndex(item => item.Incident.IncidentId == resolved.IncidentId)] = new(id, frame.Node, resolved);
        }

        // Under Fault a container is told of its child's fault and may fault with it, then or in a later turn: its message can
        // carry the child's text. The last child it was told of is named, so a reader that withholds what may echo a sensitive
        // input looks at that child's inputs too.
        IReadOnlyDictionary<string, string> Causation(string id) => raisedUnder.TryGetValue(id, out var child)
            ? new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [RuntimeMetadataKeys.CausalIncidentId] = child.Incident,
                [RuntimeMetadataKeys.CausalActivityExecutionId] = child.Frame,
                [RuntimeMetadataKeys.CausalExecutableNodeId] = child.Node,
                [RuntimeMetadataKeys.CausationKind] = ChildFault
            }
            : FrozenDictionary<string, string>.Empty;

        // A warning on a step's execution (#6795). One raised while the step's inputs were evaluated precedes its start, so it
        // waits for the frame.
        void AddWarning(string id, ExecutionWarning warning)
        {
            if (activity is not null && activity != id) return;
            if (frames.TryGetValue(id, out var frame)) frames[id] = frame with { Warnings = [.. frame.Warnings ?? [], warning] };
            else if (!started.Contains(id)) (early.TryGetValue(id, out var list) ? list : early[id] = []).Add(warning);
        }

        // A frame whose fault (or incident) the journal records with no start: its inputs were refused before it started. It
        // takes its place in the sequence here, once, whichever activity the read is for.
        JournalFrame? NeverStarted(string id, string node, string? parent, DateTimeOffset time)
        {
            if (!started.Add(id)) return null;
            sequence++;
            if (activity is not null && activity != id) return null;
            var frame = new JournalFrame(id, node, parent, sequence, scheduled.Remove(id, out var at) ? at : time, null,
                Warnings: early.Remove(id, out var raised) ? raised : null);
            frames[id] = frame;
            return frame;
        }

        bool ApplyFrame(NativeJournalKind kind, string id, string? node, string? parent, DateTimeOffset time,
            NativeWorkflowStateReceipt? receipt = null, DateTimeOffset? jobStartedAt = null, IReadOnlyList<string>? outcomeNames = null)
        {
            if (kind == NativeJournalKind.Scheduled)
            {
                if (activity is null || activity == id) scheduled.TryAdd(id, time);
                return false;
            }
            if (kind == NativeJournalKind.Started && node is not null)
            {
                started.Add(id);
                sequence++;
                if (activity is null || activity == id)
                {
                    var start = scheduled.Remove(id, out var earlier) ? earlier : time;
                    frames.TryAdd(id, new JournalFrame(id, node, parent, sequence, start, time, Warnings: early.Remove(id, out var raised) ? raised : null));
                }
                return false;
            }
            var status = kind switch
            {
                NativeJournalKind.Completed => ActivityExecutionStatus.Completed,
                NativeJournalKind.Faulted => ActivityExecutionStatus.Faulted,
                NativeJournalKind.Cancelled => ActivityExecutionStatus.Cancelled,
                _ => ActivityExecutionStatus.Running
            };
            if (status == ActivityExecutionStatus.Running) return false;
            // A step whose inputs were refused faults before it starts (spec 1232 FR-003, #6794).
            if (!frames.TryGetValue(id, out var frame))
                if (status != ActivityExecutionStatus.Faulted || node is null || NeverStarted(id, node, parent, time) is not { } refused) return false;
                else frame = refused;
            if (frame.Node != node || frame.CompletedAt is not null)
                return false;
            frames[id] = frame with
            {
                Status = status,
                // A background activity waits in a queue first. The host that ran it may have a clock of its own.
                StartedAt = jobStartedAt is { } ran && ran > frame.StartedAt ? (ran < time ? ran : time) : frame.StartedAt,
                CompletedAt = time,
                OutcomeNames = status == ActivityExecutionStatus.Completed ? outcomeNames : null,
                WorkflowStateReceipt = status == ActivityExecutionStatus.Completed && frame.Parent == parent && receipt is { } accepted
                    ? new(FormattableString.Invariant($"{id}:attempt:{accepted.Attempt}"), time, "Completion", EffectKinds(accepted.Kinds))
                    : null
            };
            return activity is not null;
        }
    }

    private static IReadOnlyDictionary<string, string> WorkflowStateMetadata(StepWorkflowStateEffectReceipt? receipt) =>
        receipt is null
            ? FrozenDictionary<string, string>.Empty
            : new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [StepWorkflowStateEffects.MetadataKey] = JsonSerializer.Serialize(receipt.Kinds),
                [StepWorkflowStateEffects.ReceiptsMetadataKey] = StepWorkflowStateEffects.WriteReceipts([receipt])
            };

    private static IReadOnlyCollection<string> EffectKinds(NativeWorkflowStateChanges changes)
    {
        var kinds = new List<string>(3);
        if (changes.HasFlag(NativeWorkflowStateChanges.Outputs)) kinds.Add("outputs");
        if (changes.HasFlag(NativeWorkflowStateChanges.CorrelationId)) kinds.Add("correlationId");
        if (changes.HasFlag(NativeWorkflowStateChanges.InstanceName)) kinds.Add("instanceName");
        return kinds;
    }

    private static DateTimeOffset? ReadTime(ReadOnlySpan<char> value) =>
        long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var milliseconds) ? ReadTime(milliseconds) : null;

    private static DateTimeOffset? ReadTime(long? milliseconds) =>
        milliseconds >= DateTimeOffset.MinValue.ToUnixTimeMilliseconds() && milliseconds <= DateTimeOffset.MaxValue.ToUnixTimeMilliseconds()
            ? DateTimeOffset.FromUnixTimeMilliseconds(milliseconds.Value)
            : null;

    private sealed record JournalFrame(string Id, string Node, string? Parent, long Sequence, DateTimeOffset ScheduledAt, DateTimeOffset? StartedAt,
        ActivityExecutionStatus Status = ActivityExecutionStatus.Running, DateTimeOffset? CompletedAt = null,
        IReadOnlyList<ActivityExecutionIncidentSummary>? Incidents = null, IReadOnlyList<ExecutionWarning>? Warnings = null,
        StepWorkflowStateEffectReceipt? WorkflowStateReceipt = null, IReadOnlyList<string>? OutcomeNames = null);
}
