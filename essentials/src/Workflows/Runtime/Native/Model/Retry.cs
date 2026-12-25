using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Contract = Kernel.Foundation.Contracts;

namespace Kernel.Native;

// The host's operator API can request only an item marked for selective retry.
internal sealed record NativeRetry(string Id, string Source, string Incident, string Reason)
{
    internal const string Kind = "native.retry-intervention";

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool RequireSelective { get; init; }
}
internal sealed record RetryChild(string Source, string Successor, string Node, string? Tag, IReadOnlyDictionary<string, JsonNode?>? Scope = null, string? Parent = null, string? LexicalScope = null, InvocationInbox? Inbox = null);
internal sealed record NativeRetryReceipt(NativeRetry Request, Frame Source, string Successor, string Resolution = "Retried");
internal sealed record NativeRetryResult(string Id, string Result, string? Successor = null);

public sealed partial class NativeState
{
    [JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    internal Dictionary<string, NativeRetryReceipt>? Retries { get; set; }
}
public sealed partial class Frame
{
    [JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    internal JsonObject? RecoveryMaterial { get; set; }
    [JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    internal string? RetrySource { get; set; }
}
public sealed partial class Work
{
    [JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    internal JsonObject? RecoveryInputs { get; set; }
    [JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    internal JsonObject? RecoveryMaterial { get; set; }
    [JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    internal string? OperationKey { get; set; }
    [JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    internal string? RetrySource { get; set; }
}

internal static class NativeRetries
{
    internal static bool Present(NativeState s) => s.Retries is not null || s.Frames.Values.Any(f => f.RecoveryMaterial is not null || f.RetrySource is not null) ||
        s.Agenda.Any(w => w.RecoveryInputs is not null || w.RecoveryMaterial is not null || w.OperationKey is not null || w.RetrySource is not null);
    internal static void Validate(NativeState s, bool cancelled = false)
    {
        // Forced cancellation retires all live handles while retaining forensic source history. Active validation stays exact.
        bool Borrowed(string? current, string? original) => current == original || cancelled && s.LexicalScopes is null && current is null;
        var successors = new HashSet<string>(StringComparer.Ordinal); var sources = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (id, r) in s.Retries ?? [])
        {
            if (r is null || r.Request is null || string.IsNullOrEmpty(id) || id != r.Request.Id || r.Source is null || r.Source.Id != r.Request.Source ||
                r.Source.Intervention?.Id != r.Request.Incident || r.Source.RecoveryInputs is null && (r.Source.InputEvaluation is null || !r.Request.RequireSelective) ||
                r.Source.RecoveryMaterial is null || string.IsNullOrEmpty(r.Source.OperationKey) ||
                r.Resolution != "Retried" || string.IsNullOrEmpty(r.Successor) || r.Successor == r.Source.Id || !successors.Add(r.Successor) || !sources.Add(r.Source.Id) || s.Frames.ContainsKey(r.Source.Id))
                throw new InvalidOperationException("Invalid native retry lineage.");
            NativeInterventions.ValidateIncident(r.Source.Intervention);
            NativeStatefulRecovery.Validate(s, r.Source);
            NativeInputEvaluation.Validate(r.Source);
            if (r.Source.Parent is not null) continue;
            if (NativeInterventions.Policy(s) < 2 || !NativeInterventions.RootDescriptor(r.Source))
                throw new InvalidOperationException("Invalid native root retry lineage.");
            var queued = s.Agenda.Where(w => w.Frame == r.Successor && !w.Resume).ToArray(); s.Frames.TryGetValue(r.Successor, out var current);
            if (queued.Length == 0 && current is null) continue; // completed/superseded forensic receipts need no live root
            var staged = queued.Length == 1 && current is null && s.Frames.Count == 0 && s.Agenda.Count == 1 && !queued[0].Resume && queued[0].RetrySource == r.Source.Id;
            var retained = queued.Length == 0 && current is not null && s.Frames.Count == 1 && (current.RecoveryStateful && current.Intervention is null ? NativeStatefulRecovery.SuspendedRoot(s, current) : s.Agenda.Count == 0 && (!current.RecoveryStateful || s.Waits.Count == 0)) && current.RetrySource == r.Source.Id;
            if (!staged && !retained) throw new InvalidOperationException("Invalid native staged root obligation.");
        }
        NativeRetryReceipt Lineage(string source, string successor) => (s.Retries?.Values.SingleOrDefault(r => r.Source.Id == source && r.Successor == successor))
            ?? throw new InvalidOperationException("Missing native retry lineage.");
        foreach (var f in s.Frames.Values)
        {
            if (f.RecoveryMaterial is not null && f.RecoveryInputs is null && f.InputEvaluation is null)
                throw new InvalidOperationException("Invalid native recovery material ownership.");
            if (f.RetrySource is { } source)
            {
                var old = Lineage(source, f.Id).Source;
                if (f.RecoveryStateful != old.RecoveryStateful || f.SelectiveRetry != old.SelectiveRetry ||
                    f.Node != old.Node || f.Parent != old.Parent || f.Tag != old.Tag || f.OperationKey != old.OperationKey || !Borrowed(f.LexicalScope, old.LexicalScope) ||
                    !JsonNode.DeepEquals(Values.From(f.Scope), Values.From(old.Scope)) ||
                    !SameInputLineage(f, old) || !JsonNode.DeepEquals(f.RecoveryMaterial, old.RecoveryMaterial))
                    throw new InvalidOperationException("Invalid native successor frame provenance.");
            }
        }
        foreach (var w in s.Agenda)
        {
            if (w.RetrySource is null)
            {
                if (w.RecoveryInputs is not null || w.RecoveryMaterial is not null || w.OperationKey is not null) throw new InvalidOperationException("Invalid native successor work provenance.");
                continue;
            }
            var old = Lineage(w.RetrySource, w.Frame).Source;
            if (w.Resume || w.SelectiveRetry != old.SelectiveRetry || w.Node != old.Node || w.Parent != old.Parent || w.Tag != old.Tag ||
                w.OperationKey != old.OperationKey || w.Attempt is < 0 or > 1 || !Borrowed(w.LexicalScope, old.LexicalScope) ||
                !JsonNode.DeepEquals(Values.From(w.Scope), Values.From(old.Scope)) ||
                !JsonNode.DeepEquals(w.RecoveryInputs, old.RecoveryInputs) || !JsonNode.DeepEquals(w.RecoveryMaterial, old.RecoveryMaterial))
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
        var result = Retry(message, request);
        // Selective operator delivery is one-way. Its exact durable lineage is the receipt.
        if (request?.RequireSelective != true) turn.Reply(message, result);
        turn.Record($"recovery:{result.Id}:{result.Result}:{result.Successor}");
    }

    private NativeRetryResult Retry(Contract.Message message, NativeRetry? request)
    {
        NativeRetryResult Result(string result, string? successor = null) => new(request?.Id ?? "", result, successor);
        if (request is null || string.IsNullOrEmpty(request.Id) || request.Id.Length > 128 || string.IsNullOrEmpty(request.Source) ||
            string.IsNullOrEmpty(request.Incident) || string.IsNullOrEmpty(request.Reason) || request.Reason.Length > 1024) return Result("Invalid");
        if (!turn.TargetsCurrentLife(message)) return Result("CreationMismatch");
        if (_s.Retries?.GetValueOrDefault(request.Id) is { } previous)
            return previous.Request == request ? Result("Duplicate", previous.Successor) : Result("Conflict");
        if (!_s.InterventionEnabled || !_s.Frames.TryGetValue(request.Source, out var source) ||
            request.RequireSelective && !source.SelectiveRetry ||
            source.Intervention is not { Outcome: "WaitForIntervention" } incident || incident.Id != request.Incident)
            return Result("NotEligible");
        if (source.RecoveryMaterial is null) return Result("MaterialIdentityUnavailable"); // v5 incidents are not blessed by the newest registry
        Frame? parent = null;
        if (source.Parent is { } parentId)
        { if (!_s.Frames.TryGetValue(parentId, out parent) || Blocked(parent.Id)) return Result("ParentUnavailable"); }
        else if (!NativeInterventions.Root(_s, source)) return Result("RootUnavailable");
        if (!_wf.Nodes.TryGetValue(source.Node, out var node) ||
            !RecoverableKind(node) && source.InputEvaluation?.Composite is null)
            return Result("UnsupportedBoundary");
        // Refuse before preparing the parent or copying any pinned inputs from the incident.
        if (node.PreExecutionRefusal is not null) return Result("NotEligible");
        if (!JsonNode.DeepEquals(source.RecoveryMaterial, NativeRecoveryMaterial.Describe(_wf))) return Result("MaterialUnavailable");
        if (node.Background && !source.SelectiveRetry || !InterventionBoundary(source)) return Result("UnsupportedBoundary");
        if (source.RecoveryInputs is { } inputs
            ? Hydrator.Of(node.Type).Any(p => !inputs.ContainsKey(p.Name))
            : source.InputEvaluation is not { Completed: false } || !request.RequireSelective || !CanRetryInputEvaluation(source, node))
            return Result("UnsupportedBoundary");
        if (_s.Waits.Values.Any(w => w.Frame == source.Id) || _s.Frames.Values.Any(f => f.Parent == source.Id) ||
            _s.Agenda.Any(w => w.Frame == source.Id || w.Parent == source.Id) || (_s.LexicalScopes?.Values.Any(s => s.Owner == source.Id) ?? false)) return Result("SourceBusy");
        if (source.LexicalScope is { } scope) _ = LexicalScopes.Accessible(_s, parent!.Id, scope);
        if (_s.Next == long.MaxValue) return Result("IdentityExhausted");
        var successor = "f" + (_s.Next + 1);
        if (_s.Frames.ContainsKey(successor) || _s.Agenda.Any(w => w.Frame == successor)) return Result("IdentityConflict");
        JsonNode? prepared = null;
        try
        {
            // Known structural parents have pure, value-only preparation; no source or parent input binding is evaluated.
            if (parent is not null)
            {
                var parentNode = _wf.Nodes[parent.Node];
                if (parentNode.Type == typeof(HostedComposite))
                {
                    if (!TryPrepareHostedRetry(parentNode, parent, source, out prepared))
                        return Result("ParentObligationUnavailable");
                }
                else
                {
                    var scheduling = source.Scope?.ToDictionary(p => p.Key, p => p.Value?.DeepClone(), StringComparer.Ordinal);
                    var inbox = _s.Inboxes?.GetValueOrDefault(parent.Id);
                    prepared = ((IInterventionParent)Activator.CreateInstance(parentNode.Type)!).PrepareRetry(parentNode, parent.State?.DeepClone(), new(source.Id, successor, source.Node, source.Tag, scheduling, parent.Id, source.LexicalScope,
                        inbox is null ? null : System.Text.Json.JsonSerializer.Deserialize<InvocationInbox>(System.Text.Json.JsonSerializer.Serialize(inbox))!));
                }
            }
        }
        catch (Exception error) when (error is InvalidOperationException or System.Text.Json.JsonException) { return Result("ParentObligationUnavailable"); }
        var archived = System.Text.Json.JsonSerializer.Deserialize<Frame>(System.Text.Json.JsonSerializer.Serialize(source))!;
        // Only a retry of the callback for a completed child goes on with the results; any other runs the pass again.
        if (source.InputEvaluation?.Composite?.CompletedChild is null) archived.Results = null;
        var work = new Work { Frame = successor, Node = source.Node, Parent = source.Parent, Tag = source.Tag, LexicalScope = source.LexicalScope,
            SelectiveRetry = source.SelectiveRetry,
            Scope = source.Scope?.ToDictionary(p => p.Key, p => p.Value?.DeepClone(), StringComparer.Ordinal), RetrySource = source.Id,
            RecoveryInputs = (JsonObject?)source.RecoveryInputs?.DeepClone(), RecoveryMaterial = (JsonObject)source.RecoveryMaterial.DeepClone(), OperationKey = source.OperationKey };
        // All preparation completed. One normal checkpoint owns resolution, parent rebind and the owed successor.
        (_s.Retries ??= new(StringComparer.Ordinal)).Add(request.Id, new(request, archived, successor));
        _s.Frames.Remove(source.Id); if (parent is not null) parent.State = prepared; _s.Next++; _s.Agenda.Add(work); _retryAccepted = true;
        // The successor carries the source's scope under its own id, and its variables' versions with it (spec 1221 FR-014, #6796).
        MoveVersions(source.Id, successor);
        turn.Record($"retry:{request.Id}:{source.Id}:{successor}");
        return Result("Accepted", successor);
    }
}
