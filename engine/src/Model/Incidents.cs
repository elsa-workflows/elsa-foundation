using System.Reflection;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Contract = Elsa.Actors.Core;

namespace Elsa.Workflows.Engine.Model;

/// <summary>The incident strategies a published workflow may pin and this model runs (#6727).</summary>
internal enum IncidentStrategy
{
    /// <summary>The faulted activity stays faulted; the run ends faulted, with the first incident's fault, once no scheduled work is left.</summary>
    Fault,
    /// <summary>The faulted activity ends with no outcome, its siblings carry on, and the run ends Finished (ADR 0101 decision 3).</summary>
    ContinueWithIncidents,
    /// <summary>
    /// The faulted activity is held until an operator retries it, and other branches carry on. A fault that can't be held
    /// ends the run as <see cref="Fault"/> does.
    /// </summary>
    WaitForRetry,
}

internal sealed record NativeIntervention(string Id, ActivityFault Fault, string Outcome = "WaitForIntervention", int Version = 1);

internal sealed partial class NativeState
{
    [JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    internal bool InterventionEnabled { get; set; }
    /// <summary>Under <see cref="IncidentStrategy.Fault"/>: the first incident's fault, which ends the run once nothing more can run.</summary>
    [JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    internal ActivityFault? PendingFault { get; set; }
}
internal sealed partial class Frame
{
    [JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    internal bool SelectiveRetry { get; set; }

    /// <summary>
    /// The activity type the frame started as (<see cref="Burst.TypeKey"/>), so a turn can tell when the workflow now
    /// runs another type under the same node id. Frames saved before it carry none and are not checked for type.
    /// </summary>
    [JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    internal string? ActivityType { get; set; }
    [JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    internal NativeIntervention? Intervention { get; set; }
    [JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    internal JsonObject? RecoveryInputs { get; set; }
    [JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    internal string? OperationKey { get; set; }
    /// <summary>
    /// A step under this frame faulted under ContinueWithIncidents (ADR 0101 decision 3). A loop so marked starts no further
    /// pass once its current one ends, wherever in its body the fault was.
    /// </summary>
    [JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    internal bool DescendantFaulted { get; set; }
    /// <summary>The fault of an activity that ended in an incident under Fault (#6727): the frame stays, faulted, and hears of no child.</summary>
    [JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    internal ActivityFault? Incident { get; set; }
}

internal static class NativeInterventions
{
    internal static bool Present(NativeState state) => NativeRetries.Present(state) || state.Frames.Values.Any(f =>
        f.Intervention is not null || f.RecoveryInputs is not null || f.InputEvaluation is not null || f.OperationKey is not null);
    internal static void ValidateIncident(NativeIntervention? incident)
    {
        if (incident is null) throw new InvalidOperationException("Invalid native intervention ownership.");
        if (incident.Version != 1) throw new NotSupportedException("Unsupported native intervention version.");
        if (string.IsNullOrEmpty(incident.Id) || incident.Outcome != "WaitForIntervention" || incident.Fault is null || string.IsNullOrEmpty(incident.Fault.Code) || incident.Fault.Message is null)
            throw new InvalidOperationException("Invalid native intervention ownership.");
    }

    internal static void Validate(NativeState state)
    {
        if (!state.InterventionEnabled)
        {
            if (Present(state)) throw new InvalidOperationException("Native recovery data requires a selective retry.");
            return;
        }
        if (!state.Started || state.Mode is not (Modes.Balanced or Modes.Durable))
            throw new InvalidOperationException("Invalid native intervention profile state.");
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var f in state.Frames.Values)
        {
            NativeInputEvaluation.Validate(f);
            if ((f.RecoveryInputs is null && f.InputEvaluation is null) != (f.OperationKey is null) || f.OperationKey is { Length: 0 })
                throw new InvalidOperationException("Invalid native pinned-input ownership.");
            if (f.OperationKey is not null && !f.SelectiveRetry)
                throw new InvalidOperationException("Native recovery data requires a selective retry.");
            if (f.Intervention is not { } incident) continue;
            ValidateIncident(incident);
            if (!ids.Add(incident.Id) ||
                f.RecoveryInputs is null && f.InputEvaluation is null ||
                f.Parent is null || !state.Frames.TryGetValue(f.Parent, out var parent) || parent.Intervention is not null ||
                state.Waits.Values.Any(w => w.Frame == f.Id) || state.Frames.Values.Any(child => child.Parent == f.Id))
                throw new InvalidOperationException("Invalid native intervention ownership.");
        }
        NativeRetries.Validate(state);
    }
}

internal sealed partial class Burst
{
    private void EnableSelectiveRetry()
    {
        if (!turn.HasExactIdentity || _s.Mode is not (Modes.Balanced or Modes.Durable))
            throw new InvalidOperationException("Selective item retry requires a persisted Balanced or Durable workflow.");
        if (_wf.DescriptionHash is null)
            throw new InvalidOperationException("Selective item retry requires a published workflow.");
        _s.InterventionEnabled = true;
    }

    private bool InterventionParent(Frame frame, bool retryAlreadyPrepared = false)
    {
        if (frame.Parent is not { } id || !_s.Frames.TryGetValue(id, out var parent) || parent.Intervention is not null)
            return false;

        var node = _wf.Nodes[parent.Node];
        if (node.Type == typeof(HostedComposite))
        {
            // The successor already owns the state prepared for its source. Asking the callback again here
            // would require a second preparation against the successor rather than checking the committed receipt.
            return retryAlreadyPrepared
                ? node.Hosted is not null && options.HostedComposites is not null
                : TryPrepareHostedRetry(node, parent, frame, out _);
        }

        if (node.Type != typeof(GraphActivity)) return false;

        var lexicalScopeOwner = frame.LexicalScope is { } scope ? _s.LexicalScopes?.GetValueOrDefault(scope)?.Owner : null;
        return GraphActivity.CanRetryBody(node, parent, frame, lexicalScopeOwner);
    }

    private bool TryPrepareHostedRetry(Node node, Frame parent, Frame child, out JsonNode? prepared)
    {
        prepared = null;
        if (node.Hosted is not { } registration || options.HostedComposites is not { } composites) return false;

        var composite = new NativeHostedComposite(registration.Activity, registration.PinnedVersion, registration.Outcomes);
        var activation = new NativeChildActivation(child.Id, child.Node, child.Tag, child.Scope);
        return composites.TryPrepareRetry(composite, parent.State, activation, out prepared);
    }

    private JsonObject? PinRecoveryInputs(Frame frame, Node node, IScope scope)
    {
        if (!frame.SelectiveRetry || node.Type != typeof(RegisteredLeaf) ||
            !InterventionParent(frame, retryAlreadyPrepared: frame.RetrySource is not null)) return null;
        JsonObject snapshot;
        try { snapshot = Hydrator.Snapshot(node, b => Evaluate(b, scope), _wf.DefaultOnNull, target => Warn(frame, NullDefaulted(target))); }
        catch (NativeExpressionException) when (CanRetainUnfinishedInputs(frame, node))
        {
            PinRecoveryIdentity(frame);
            frame.InputEvaluation ??= NativeInputEvaluation.BeforeInputs(frame.OperationKey!);
            throw;
        }
        PinRecoveryIdentity(frame);
        frame.RecoveryInputs = (JsonObject)snapshot.DeepClone();
        if (frame.InputEvaluation is { } evaluation) frame.InputEvaluation = evaluation with { Completed = true };
        return snapshot;
    }

    private bool CanRetainUnfinishedInputs(Frame frame, Node node) =>
        options.RepeatableRegisteredInputs && frame.SelectiveRetry && node.Type == typeof(RegisteredLeaf);

    private void PinRecoveryIdentity(Frame frame)
    {
        frame.WorkflowDescriptionHash ??= _wf.DescriptionHash!.Value;
        frame.OperationKey ??= turn.OperationOrigin + "/activity/" + frame.Id;
    }

    private bool CaptureIntervention(Frame frame, ActivityFault fault)
    {
        // A composite that holds its own failed children, such as Bulk Dispatch Workflows, holds these too: its other children go on.
        if (_wf.IncidentStrategy == IncidentStrategy.WaitForRetry && (fault.IsFinal || frame.HandlesStart)) return false;
        if (frame.RecoveryInputs is null && frame.InputEvaluation is null ||
            frame.InputEvaluation is { Version: NativeInputEvaluation.CompositeVersion, Completed: true } ||
            !InterventionParent(frame)) return false;
        frame.Intervention = new(NewId("i"), fault);
        if (frame.InputEvaluation?.Composite is not null) _s.Frames[frame.Id] = frame;
        else _s.Frames.Add(frame.Id, frame);
        turn.RecordFrameOutcome(NativeJournalKind.Faulted, frame);
        turn.RecordIncident(frame, fault, open: true);
        turn.Record($"intervention:{frame.Id}:{frame.Intervention.Id}");
        return true;
    }

    /// <summary>Lets a list find the running instances that wait for a person.</summary>
    private void LabelAwaitedRetry()
    {
        if (_s.InterventionEnabled)
            turn.SetLabel(NativeLabels.AwaitsRetry, _s.Frames.Values.Any(frame => frame.Intervention is not null) ? NativeLabels.Yes : null);
    }

    /// <summary>The outcome a composite hears for a child that faulted under ContinueWithIncidents (ADR 0101 decision 3).</summary>
    internal const string FaultedOutcome = "Faulted";

    /// <summary>
    /// Under a workflow's incident strategy (#6727). The faulted activity records an incident.
    /// Under ContinueWithIncidents (ADR 0101 decision 3) the activity ends there, with no outcome of its own, so no
    /// connection from it is followed. Its composite is told through <c>OnChildCompleted</c> with outcome
    /// <see cref="FaultedOutcome"/>, sibling branches carry on, and the run ends Finished with its incidents.
    /// Under Fault, and under WaitForRetry for a fault that can't be held, as the designer's runtime, the activity stays faulted; its parent is told through <c>OnChildFaulted</c>
    /// and may fault in turn (its own incident); the first incident's fault ends the run once no scheduled work is left
    /// (DrainAsync).
    /// </summary>
    private bool RaiseIncident(Frame frame, ActivityFault fault)
    {
        if (_wf.IncidentStrategy is not { } strategy) return false;
        foreach (var (id, wait) in _s.Waits.Where(w => w.Value.Frame == frame.Id).ToList())
        {
            _s.Waits.Remove(id);
            Unregister(id, wait, cancel: true);
        }
        _s.Agenda.RemoveAll(w => w.Resume && w.Frame == frame.Id);
        frame.Incident = fault;
        _s.Frames[frame.Id] = frame;
        turn.RecordFrameOutcome(NativeJournalKind.Faulted, frame);
        turn.RecordIncident(frame, fault, open: strategy == IncidentStrategy.ContinueWithIncidents);
        if (strategy == IncidentStrategy.ContinueWithIncidents)
        {
            for (var above = frame.Parent; above is not null && _s.Frames.TryGetValue(above, out var ancestor); above = ancestor.Parent)
                ancestor.DescendantFaulted = true;
            _s.Frames.Remove(frame.Id);
            CancelChildren(frame.Id);
            DisposeLexicalScopes(frame.Id);
            // No outcome is selected, so a Flowchart follows no connection from it, not even one from a port named Faulted.
            NotifyParent(frame, FaultedOutcome, null, [], faulted: true);
            return true;
        }
        _s.PendingFault ??= fault;
        if (frame.Parent is null || !_s.Frames.TryGetValue(frame.Parent, out var parent) || parent.Incident is not null) return true;
        var node = _wf.Nodes[parent.Node];
        Guard(parent, () =>
        {
            var composite = (CompositeActivity)RestoreActivity(parent, node);
            composite.OnChildFaulted(new CompositeContext(this, parent, node), new ChildFaulted(frame.Id, frame.Node, fault, frame.Tag));
        });
        return true;
    }

    /// <summary>Under Fault: ends the run with the first incident's fault once no work that is not held can run.</summary>
    private void EndOnPendingFault()
    {
        if (_s.PendingFault is not { } fault || _status != Contract.ActorStatus.Running ||
            _s.Agenda.Exists(w => !w.Gone && Runnable(w))) return;
        _s.PendingFault = null;
        End(Contract.ActorStatus.Faulted, fault.Code, Values.From(fault));
    }

    private bool Blocked(string? frame)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        while (frame is not null && _s.Frames.TryGetValue(frame, out var value))
        {
            if (!seen.Add(frame)) throw new InvalidOperationException("Native activity ancestry is cyclic.");
            if (value.Intervention is not null) return true;
            frame = value.Parent;
        }
        return false;
    }
    private bool Runnable(Work work) => !Blocked(work.Frame) && !Blocked(work.Parent);
}
