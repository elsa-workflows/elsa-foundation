using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Contract = Elsa.Workflows.Engine.Contracts;

namespace Elsa.Workflows.Engine.Model;

/// <summary>Where a declared variable, input or output keeps its value when the run's own state does not.</summary>
public sealed record NativeValueStorage
{
    private NativeValueStorage() { }

    /// <summary>
    /// The process that runs the workflow keeps the value, for one burst: the work from a start or a resume until the
    /// workflow waits or ends. No checkpoint holds it. The next burst starts from the declared default.
    /// </summary>
    public static NativeValueStorage Memory { get; } = new();

    /// <summary>The host's storage driver under <paramref name="driver"/> keeps the value; a checkpoint holds what the driver returned for it.</summary>
    public static NativeValueStorage In(string driver) => new() { Driver = driver };

    /// <summary>The storage driver's key, or null for <see cref="Memory"/>.</summary>
    public string? Driver { get; private init; }
}

/// <summary>The storage drivers a host registered. Each keeps a value where it likes and returns what finds it again.</summary>
public interface INativeValueStorage
{
    /// <summary>Stores <paramref name="value"/>. A turn can run again after a failed commit, so this never replaces what an earlier call stored.</summary>
    ValueTask<JsonNode> EncodeAsync(NativeStoredValue target, JsonNode value, CancellationToken cancellationToken);

    /// <summary>Reads the value <paramref name="encoding"/> was returned for.</summary>
    ValueTask<JsonNode?> DecodeAsync(NativeStoredValue source, JsonNode encoding, CancellationToken cancellationToken);
}

/// <summary>A value a storage driver keeps: the driver's key, the run, and the value's place in the run.</summary>
public sealed record NativeStoredValue(string Driver, string Instance, string Location);

/// <summary>What a storage driver returned for a value, with the driver's key, so that a later read asks the same driver.</summary>
internal sealed record NativeValueEncoding(string Driver, JsonNode Encoding);

/// <summary>A workflow input that the run's own state does not keep, and its declared default.</summary>
public sealed record NativeStoredInput(NativeValueStorage Storage, JsonNode? Default);

public sealed partial class NativeState
{
    /// <summary>What the storage drivers returned for the values they keep, by location. The value itself is null in the state.</summary>
    [JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    internal Dictionary<string, NativeValueEncoding>? StoredValues { get; set; }
}

internal sealed partial class Burst
{
    /// <summary>The location prefixes of a workflow input, a workflow output, a node's result, its result in one loop pass and a GraphActivity's assigned output.</summary>
    internal const string InputLocation = "i:/", OutputLocation = "o:/", ResultLocation = "r:", PassResultLocation = "p:", AssignedLocation = "a:";

    /// <summary>
    /// One value the state does not keep: its place, the dictionary that holds it while a turn runs, and what a memory-only
    /// one starts a burst with. Without an <paramref name="Initial"/> it starts a burst absent, as before it is first set.
    /// Only a reusable activity's <paramref name="Initial"/> can be an expression that fails; <paramref name="Owner"/> is its frame.
    /// </summary>
    private sealed record Place(string Location, NativeValueStorage Storage, IDictionary<string, JsonNode?> Holder, string Name, Func<JsonNode?>? Initial = null,
        Frame? Owner = null);

    // The reusable activities that have a value which did not start over, with the first failure of each.
    private readonly Dictionary<Frame, NativeExpressionException> _notStartedOver = [];

    // The values as this turn found them, so that a driver stores a value again only after it changed.
    private readonly Dictionary<string, JsonNode?> _restored = new(StringComparer.Ordinal);
    private bool _keepsStoredValues;
    private bool _burstContinues;

    /// <summary>Ends this turn at a boundary inside the burst: the next turn goes on where this one stopped.</summary>
    private void ContinueBurst()
    {
        _burstContinues = true;
        turn.SendToSelf(NativeKinds.Continue);
    }

    /// <summary>
    /// Puts the values the state does not keep back in their places before the turn's work reads them. Inside a burst this
    /// process still has them all. At the start of one, the drivers are read and the memory-only values start over.
    /// </summary>
    private async ValueTask RestoreStoredValuesAsync()
    {
        _keepsStoredValues = _wf.Storages.Count != 0;
        if (!_keepsStoredValues || !_s.Started) return;
        var kept = (IReadOnlyDictionary<string, JsonNode?>?)turn.Memory;
        // Inputs come before the variables whose defaults read them.
        foreach (var place in Places())
        {
            if (kept is not null)
            {
                // A copy: this turn can run again from the same memory if its commit fails.
                if (kept.TryGetValue(place.Location, out var value)) place.Holder[place.Name] = value?.DeepClone();
            }
            else if (_s.StoredValues?.GetValueOrDefault(place.Location) is { } stored)
                place.Holder[place.Name] = await ValueStorage.DecodeAsync(StoredValue(stored.Driver, place), stored.Encoding, cancellationToken);
            else if (place.Storage.Driver is null && place.Initial is { } initial)
            {
                try { place.Holder[place.Name] = initial(); }
                catch (NativeExpressionException failed) when (place.Owner is { } owner)
                {
                    place.Holder[place.Name] = null;
                    _notStartedOver.TryAdd(owner, failed);
                }
            }
            _restored[place.Location] = place.Holder.TryGetValue(place.Name, out var restored) ? restored : null;
        }
    }

    /// <summary>
    /// Faults the reusable activities whose memory-only input has a default that failed when the burst started. This waits for
    /// work to do, so that a message which only reads or labels the run does not fault it. The body ends with its activity: it
    /// never runs without the value.
    /// </summary>
    private void FaultNotStartedOver()
    {
        if (_s.Agenda.Count == 0) return;
        foreach (var (frame, failed) in _notStartedOver)
        {
            // An activity around this one may have faulted first, or a fault of its own waits for an operator.
            if (!Live(frame) || Blocked(frame.Id)) continue;
            CancelChildren(frame.Id);
            Fail(frame, ExpressionFault(frame, failed));
        }
    }

    /// <summary>
    /// Takes those values out of the state before it is saved. The process keeps them while the burst goes on. A driver
    /// stores what changed, and the state holds what it returned.
    /// </summary>
    private async ValueTask KeepStoredValuesAsync()
    {
        if (!_keepsStoredValues) return;
        var kept = _burstContinues && _status == Contract.ActorStatus.Running ? new Dictionary<string, JsonNode?>(StringComparer.Ordinal) : null;
        var stored = new Dictionary<string, NativeValueEncoding>(StringComparer.Ordinal);
        foreach (var place in Places())
        {
            ForgetReadValue(VariableOf(place));
            if (kept is null && place.Storage.Driver is null) ForgetVersion(place.Location);
            if (!place.Holder.TryGetValue(place.Name, out var value)) continue;
            if (place.Storage.Driver is { } driver)
            {
                if (value is not null)
                    stored[place.Location] = _s.StoredValues?.GetValueOrDefault(place.Location) is { } earlier && JsonNode.DeepEquals(value, _restored.GetValueOrDefault(place.Location))
                        ? earlier
                        : new(driver, await ValueStorage.EncodeAsync(StoredValue(driver, place), value, cancellationToken));
                place.Holder[place.Name] = null;
            }
            else place.Holder.Remove(place.Name);
            if (kept is not null) kept[place.Location] = value;
        }
        _s.StoredValues = stored.Count == 0 ? null : stored;
        turn.Memory = kept;
    }

    /// <summary>The outputs a terminal record may hold. A driver is never given a null, so the record is what tells that the output is empty.</summary>
    private static JsonObject Recordable(JsonObject outputs, IReadOnlyDictionary<string, NativeValueStorage> storage) =>
        new(outputs.Where(output => !storage.TryGetValue(output.Key, out var kept) || kept.Driver is not null && output.Value is null)
            .Select(output => KeyValuePair.Create(output.Key, output.Value?.DeepClone())));

    private INativeValueStorage ValueStorage => options.ValueStorage ?? throw new InvalidOperationException("This host has no storage drivers.");

    private NativeStoredValue StoredValue(string driver, Place place) => new(driver, turn.Actor.Id, place.Location);

    private IEnumerable<Place> Places()
    {
        if (_s.Variables.GetValueOrDefault("input") is JsonObject inputs)
            foreach (var (name, input) in _wf.StoredInputs)
                yield return new(InputLocation + name, input.Storage, inputs, name, () => input.Default?.DeepClone());
        foreach (var (name, storage) in _wf.VariableStorage)
            yield return new(WorkflowLocation + name, storage, _s.Variables, name, () => _wf.Variables[name]?.DeepClone());
        if (_s.Variables.GetValueOrDefault("output") is JsonObject outputs)
            foreach (var (name, storage) in _wf.OutputStorage)
                yield return new(OutputLocation + name, storage, outputs, name);
        foreach (var node in _wf.Nodes.Values.Where(node => node.ResultStorage.Count != 0))
        {
            foreach (var place in ResultPlaces(node, ResultLocation, _s.Results))
                yield return place;
            // A retry hands the results of the pass it replaces to its successor (NativeRetryReceipt).
            foreach (var pass in _s.Frames.Values.Concat(_s.Retries?.Values.Select(retry => retry.Source) ?? []).Where(frame => frame.Results is not null))
                foreach (var place in ResultPlaces(node, $"{PassResultLocation}{pass.Id}/", pass.Results!))
                    yield return place;
        }
        foreach (var frame in _s.Frames.Values)
        {
            var node = _wf.Nodes[frame.Node];
            if (node.CompositeVariables is { Count: > 0 } declared && OwnedLexicalScopes(frame) is [var owned])
                foreach (var (name, variable) in declared.Where(pair => pair.Value.Storage is not null))
                    yield return new($"s:{owned}/{name}", variable.Storage!, _s.LexicalScopes![owned].Values, name, () => variable.InitialValue?.DeepClone());
            else if (node.Graph is { } graph && graph.Storages.Any() && frame.State is JsonObject state)
                foreach (var place in GraphPlaces(frame, graph, state))
                    yield return place;
        }
    }

    private static IEnumerable<Place> ResultPlaces(Node node, string prefix, Dictionary<string, JsonNode?> results)
    {
        var at = prefix + node.Id + "/";
        if (node.ResultStorage.TryGetValue("", out var whole)) yield return new(at, whole, results, node.Id);
        else
            foreach (var (path, storage) in node.ResultStorage)
            {
                // A reusable activity's output is one member, whatever its key looks like.
                var dot = node.Graph is null ? path.LastIndexOf('.') : -1;
                if (Values.Path(results.GetValueOrDefault(node.Id), dot < 0 ? null : path[..dot]) is JsonObject holder)
                    yield return new(at + path, storage, holder, path[(dot + 1)..]);
            }
    }

    private IEnumerable<Place> GraphPlaces(Frame frame, GraphBoundary graph, JsonObject state)
    {
        var scope = state[nameof(GraphState.Scope)]!.GetValue<string>();
        var variables = _s.LexicalScopes![scope];
        var inputs = variables.Parent!;
        var inputValues = _s.LexicalScopes[inputs].Values;
        foreach (var input in graph.Inputs.Where(input => input.Storage is not null))
            yield return new($"s:{inputs}/{input.Name}", input.Storage!, inputValues, input.Name,
                () => input.Default is { } fallback
                    ? GraphActivity.ReadBoundaryMember("input default", input.Name, () => Evaluate(fallback, new ValuesScope(this, frame, inputValues)))
                    : null, frame);
        foreach (var variable in graph.Variables.Where(variable => variable.Storage is not null))
            yield return new($"s:{scope}/{variable.Name}", variable.Storage!, variables.Values, variable.Name,
                () => variable.Value is { } value ? EvaluateInScope(frame, value, inputs, closed: true) : null);
        if (state[nameof(GraphState.Assigned)] is JsonObject assigned)
            foreach (var output in graph.Outputs.Where(output => output.Storage is not null))
                yield return new($"{AssignedLocation}{frame.Id}/{output.Name}", output.Storage!, assigned, output.Name);
    }

    // A step reads all the workflow's inputs as one variable.
    private static string VariableOf(Place place) =>
        place.Location.StartsWith(InputLocation, StringComparison.Ordinal) ? WorkflowLocation + "input" : place.Location;

    /// <summary>
    /// Drops the copies a strict step keeps of the value it read (spec 1221 FR-012). Without one, a write whose base another write
    /// replaced is refused, as the step can no longer prove that the value came back.
    /// </summary>
    private void ForgetReadValue(string location)
    {
        foreach (var frame in ReadingFrames()) frame.VariableReadValues?.Remove(location);
    }

    /// <summary>The next burst's value is another one, so what was read or written in this burst says nothing about it.</summary>
    private void ForgetVersion(string location)
    {
        _s.VariableVersions?.Remove(location);
        foreach (var frame in ReadingFrames()) frame.VariableReads?.Remove(location);
    }

    // A retried step's frame is kept with its retry.
    private IEnumerable<Frame> ReadingFrames() => _s.Frames.Values.Concat(_s.Retries?.Values.Select(retry => retry.Source) ?? []);
}
