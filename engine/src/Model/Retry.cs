using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Contract = Elsa.Actors.Core;

namespace Elsa.Workflows.Engine.Model;

// The host's operator API can request only an item marked for selective retry.
internal sealed record NativeRetry(string Id, string Source, string Incident, string Reason)
{
    internal const string Kind = "native.retry-intervention";
}
internal sealed record NativeRetryReceipt(NativeRetry Request, Frame Source, string Successor, string Resolution = "Retried");

internal sealed partial class NativeState
{
    [JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    internal Dictionary<string, NativeRetryReceipt>? Retries { get; set; }
}
internal sealed partial class Frame
{
    /// <summary>The <see cref="Workflow.DescriptionHash"/> of the workflow this step was saved for, the only one it can be retried on.</summary>
    [JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    internal string? WorkflowDescriptionHash { get; set; }
    [JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    internal string? RetrySource { get; set; }
}
internal sealed partial class Work
{
    [JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    internal JsonObject? RecoveryInputs { get; set; }
    [JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    internal string? WorkflowDescriptionHash { get; set; }
    [JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    internal string? OperationKey { get; set; }
    [JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    internal string? RetrySource { get; set; }
}

internal static class NativeRetries
{
    internal static bool Present(NativeState s) => s.Retries is not null || s.Frames.Values.Any(f => f.WorkflowDescriptionHash is not null || f.RetrySource is not null) ||
        s.Agenda.Any(w => w.RecoveryInputs is not null || w.WorkflowDescriptionHash is not null || w.OperationKey is not null || w.RetrySource is not null);
    internal static void Validate(NativeState s)
    {
        var successors = new HashSet<string>(StringComparer.Ordinal); var sources = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (id, r) in s.Retries ?? [])
        {
            if (r is null || r.Request is null || string.IsNullOrEmpty(id) || id != r.Request.Id || r.Source is null || r.Source.Id != r.Request.Source ||
                r.Source.Intervention?.Id != r.Request.Incident || r.Source.RecoveryInputs is null && r.Source.InputEvaluation is null ||
                r.Source.WorkflowDescriptionHash is null || string.IsNullOrEmpty(r.Source.OperationKey) ||
                r.Resolution != "Retried" || string.IsNullOrEmpty(r.Successor) || r.Successor == r.Source.Id || !successors.Add(r.Successor) || !sources.Add(r.Source.Id) || s.Frames.ContainsKey(r.Source.Id))
                throw new InvalidOperationException("Invalid native retry lineage.");
            NativeInterventions.ValidateIncident(r.Source.Intervention);
            NativeInputEvaluation.Validate(r.Source);
            if (r.Source.Parent is null) throw new InvalidOperationException("Invalid native retry lineage.");
        }
        NativeRetryReceipt Lineage(string source, string successor) => (s.Retries?.Values.SingleOrDefault(r => r.Source.Id == source && r.Successor == successor))
            ?? throw new InvalidOperationException("Missing native retry lineage.");
        foreach (var f in s.Frames.Values)
        {
            if (f.WorkflowDescriptionHash is not null && f.RecoveryInputs is null && f.InputEvaluation is null)
                throw new InvalidOperationException("Invalid native recovery material ownership.");
            if (f.RetrySource is { } source)
            {
                var old = Lineage(source, f.Id).Source;
                if (f.SelectiveRetry != old.SelectiveRetry ||
                    f.Node != old.Node || f.Parent != old.Parent || f.Tag != old.Tag || f.OperationKey != old.OperationKey || f.LexicalScope != old.LexicalScope ||
                    !JsonNode.DeepEquals(Values.From(f.Scope), Values.From(old.Scope)) ||
                    !SameInputLineage(f, old) || f.WorkflowDescriptionHash != old.WorkflowDescriptionHash)
                    throw new InvalidOperationException("Invalid native successor frame provenance.");
            }
        }
        foreach (var w in s.Agenda)
        {
            if (w.RetrySource is null)
            {
                if (w.RecoveryInputs is not null || w.WorkflowDescriptionHash is not null || w.OperationKey is not null) throw new InvalidOperationException("Invalid native successor work provenance.");
                continue;
            }
            var old = Lineage(w.RetrySource, w.Frame).Source;
            if (w.Resume || w.SelectiveRetry != old.SelectiveRetry || w.Node != old.Node || w.Parent != old.Parent || w.Tag != old.Tag ||
                w.OperationKey != old.OperationKey || w.Attempt is < 0 or > 1 || w.LexicalScope != old.LexicalScope ||
                !JsonNode.DeepEquals(Values.From(w.Scope), Values.From(old.Scope)) ||
                !JsonNode.DeepEquals(w.RecoveryInputs, old.RecoveryInputs) || w.WorkflowDescriptionHash != old.WorkflowDescriptionHash)
                throw new InvalidOperationException("Invalid native successor work provenance.");
        }
    }

    private static bool SameInputLineage(Frame current, Frame previous)
    {
        if (previous.InputEvaluation is { Completed: false } original)
            return current.InputEvaluation is { } evaluation && evaluation.Id == original.Id && evaluation.Version == original.Version;
        return current.InputEvaluation == previous.InputEvaluation &&
            JsonNode.DeepEquals(current.RecoveryInputs, previous.RecoveryInputs);
    }
}

internal sealed partial class Burst
{
    private bool _retryAccepted;
    private void AcceptRetry(Contract.Message message)
    {
        NativeRetry? request;
        try { request = message.Payload is null ? null : Read<NativeRetry>(message); }
        catch (System.Text.Json.JsonException) { request = null; }
        var (result, successor) = Retry(message, request);
        // The caller gets no reply; the saved receipt is its answer.
        turn.Record($"recovery:{request?.Id}:{result}:{successor}");
    }

    private (string Result, string? Successor) Retry(Contract.Message message, NativeRetry? request)
    {
        (string, string?) Result(string result, string? successor = null) => (result, successor);
        if (request is null || string.IsNullOrEmpty(request.Id) || request.Id.Length > 128 || string.IsNullOrEmpty(request.Source) ||
            string.IsNullOrEmpty(request.Incident) || string.IsNullOrEmpty(request.Reason) || request.Reason.Length > 1024) return Result("Invalid");
        if (!turn.TargetsCurrentLife(message)) return Result("CreationMismatch");
        if (_s.Retries?.GetValueOrDefault(request.Id) is { } previous)
            return previous.Request == request ? Result("Duplicate", previous.Successor) : Result("Conflict");
        if (!_s.Frames.TryGetValue(request.Source, out var source) ||
            source.Intervention is not { Outcome: "WaitForIntervention" } incident || incident.Id != request.Incident)
            return Result("NotEligible");
        if (ParentOf(source) is not { } parent || Blocked(parent.Id)) return Result("ParentUnavailable");
        if (!_wf.Nodes.TryGetValue(source.Node, out var node) ||
            node.Type != typeof(RegisteredLeaf) && source.InputEvaluation?.Composite is null)
            return Result("UnsupportedBoundary");
        // Refuse before preparing the parent or copying any pinned inputs from the incident.
        if (node.PreExecutionRefusal is not null) return Result("NotEligible");
        if (source.WorkflowDescriptionHash != _wf.DescriptionHash?.Value) return Result("MaterialUnavailable");
        if (!InterventionParent(source)) return Result("UnsupportedBoundary");
        if (source.RecoveryInputs is null &&
            (source.InputEvaluation is not { Completed: false } || !CanRetryInputEvaluation(source, node)))
            return Result("UnsupportedBoundary");
        if (_s.Waits.Values.Any(w => w.Frame == source.Id) || _s.Frames.Values.Any(f => f.Parent == source.Id) ||
            _s.Agenda.Any(w => w.Frame == source.Id || w.Parent == source.Id) || (_s.LexicalScopes?.Values.Any(s => s.Owner == source.Id) ?? false)) return Result("SourceBusy");
        if (source.LexicalScope is { } scope) _ = LexicalScopes.Accessible(_s, parent.Id, scope);
        if (_s.Next == long.MaxValue) return Result("IdentityExhausted");
        var successor = "f" + (_s.Next + 1);
        if (_s.Frames.ContainsKey(successor) || _s.Agenda.Any(w => w.Frame == successor)) return Result("IdentityConflict");
        // A reusable activity's body runs again in its original scope, so the boundary's state stays as it is.
        var prepared = parent.State;
        if (_wf.Nodes[parent.Node] is { Hosted: not null } composite && !TryPrepareHostedRetry(composite, parent, source, out prepared))
            return Result("ParentObligationUnavailable");
        var archived = System.Text.Json.JsonSerializer.Deserialize<Frame>(System.Text.Json.JsonSerializer.Serialize(source))!;
        // Only a retry of the callback for a completed child goes on with the results; any other runs the pass again.
        if (source.InputEvaluation?.Composite?.CompletedChild is null) archived.Results = null;
        var work = new Work { Frame = successor, Node = source.Node, Parent = source.Parent, Tag = source.Tag, LexicalScope = source.LexicalScope,
            SelectiveRetry = source.SelectiveRetry,
            Scope = source.Scope?.ToDictionary(p => p.Key, p => p.Value?.DeepClone(), StringComparer.Ordinal), RetrySource = source.Id,
            RecoveryInputs = (JsonObject?)source.RecoveryInputs?.DeepClone(), WorkflowDescriptionHash = source.WorkflowDescriptionHash, OperationKey = source.OperationKey };
        // All preparation completed. One normal checkpoint owns resolution, parent rebind and the owed successor.
        (_s.Retries ??= new(StringComparer.Ordinal)).Add(request.Id, new(request, archived, successor));
        _s.Frames.Remove(source.Id); parent.State = prepared; _s.Next++; _s.Agenda.Add(work); _retryAccepted = true;
        // The successor carries the source's scope under its own id, and its variables' versions with it (spec 1221 FR-014, #6796).
        MoveVersions(source.Id, successor);
        turn.Record($"retry:{request.Id}:{source.Id}:{successor}");
        return Result("Accepted", successor);
    }
}
