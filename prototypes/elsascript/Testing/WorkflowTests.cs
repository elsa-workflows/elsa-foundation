using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using ElsaScript.Native;
using Kernel.Foundation.Contracts;
using Kernel.Native;

namespace ElsaScript.Testing;

public sealed record Response(string Call, JsonArray Args, JsonElement Returns = default, string? Fault = null,
    long AfterMs = 0, long? AtMs = null);
public sealed record Scenario(string Name, JsonObject Inputs, Response[] Calls, JsonElement Result, long? ElapsedMs = null);
public sealed record Invocation(string Name, int Line, int Column, long AtMs, JsonArray Args);
public sealed record Step(Invocation Call, long ReplyAtMs, JsonNode? Value, string? Fault);
public sealed record TestResult(string Name, bool Passed, string? Error, long ElapsedMs, JsonNode? Result,
    IReadOnlyList<Step> Steps, Invocation? Failure);

/// <summary>Executes a checked script. Imported activities and published workflows have no live fallback.</summary>
public sealed class WorkflowTests(Script script, string entry)
{
    private static readonly JsonSerializerOptions Format = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true
    };

    public static Scenario[] Read(string json)
    {
        var cases = JsonSerializer.Deserialize<Scenario[]>(json, Format);
        var names = new HashSet<string>(StringComparer.Ordinal);
        if (cases is not { Length: > 0 }) throw new InvalidDataException("Expected a non-empty array of scenarios.");
        foreach (var test in cases)
        {
            if (test == null || string.IsNullOrWhiteSpace(test.Name) || !names.Add(test.Name) || test.ElapsedMs < 0)
                throw new InvalidDataException("Use unique scenario names and non-negative elapsed times.");
            foreach (var reply in test.Calls)
                if (reply == null || string.IsNullOrWhiteSpace(reply.Call) || reply.AfterMs < 0 || reply.AtMs < 0 ||
                    (reply.Returns.ValueKind == JsonValueKind.Undefined) == (reply.Fault == null) ||
                    reply.Fault != null && string.IsNullOrWhiteSpace(reply.Fault))
                    throw new InvalidDataException($"{test.Name}: each call needs a name, non-negative times and either returns or a fault code.");
        }
        return cases;
    }

    private readonly Workflow workflow = new Compiler(script, (id, name, args) =>
        name == "delay" ? Wf.Node<Delay>(id, (nameof(Delay.Milliseconds), args[0])) : Operation.Bind(id, name, args))
        .Build(entry, "scenario");

    public Task<TestResult> RunAsync(Scenario test, Func<Invocation, CancellationToken, Task>? beforeCall = null,
        CancellationToken token = default) => ExecuteAsync(test, beforeCall, null, null, token);

    /// <summary>Simulate arbitrary inputs with a host-supplied response for every external call.</summary>
    public Task<TestResult> SimulateAsync(JsonObject inputs, Func<Invocation, Task<Response>> respond,
        Func<long, long, Task>? advance = null, CancellationToken token = default) =>
        ExecuteAsync(new Scenario(entry, inputs, [], default), null, respond, advance, token);

    private async Task<TestResult> ExecuteAsync(Scenario test, Func<Invocation, CancellationToken, Task>? beforeCall,
        Func<Invocation, Task<Response>>? respond, Func<long, long, Task>? advance, CancellationToken token)
    {
        var model = new NativeExecutionModel(new WorkflowRegistry().Add(workflow));
        var start = NativeExecutionModel.Start(workflow, Modes.Durable, test.Inputs);
        var turn = new VirtualTurn(start, model.CreateState(start));
        var steps = new List<Step>();
        Invocation? current = null;
        TestResult Finish(string? error) => new(test.Name, error == null, error, turn.Now, turn.Output, steps,
            error == null ? null : current);
        var parameters = script.Workflows[entry].Parameters.Keys.ToArray();
        if (test.Inputs.Count != parameters.Length || parameters.Where((name, i) =>
                !test.Inputs.TryGetPropertyValue(name, out var arg) || !script.Signatures[entry].Inputs[i].Matches(arg)).Any())
            return Finish($"Invalid inputs for {entry}. Expected {string.Join(", ", parameters)}.");

        turn.Begin();
        var index = 0;
        for (var n = 0; turn.Status == ActorStatus.Running; n++)
        {
            token.ThrowIfCancellationRequested();
            if (n >= 4096) return Finish("Exceeded 4096 Native turns.");
            var previous = turn.Now;
            turn.Advance();
            if (advance != null && previous < turn.Now) await advance(previous, turn.Now);
            await model.TurnAsync(turn, token);
            while (turn.Calls.TryDequeue(out var request))
            {
                var name = request.Operation;
                var signature = script.Signatures[name];
                var args = new JsonArray(Enumerable.Range(0, signature.Inputs.Length).Select(i => request[i]?.DeepClone()).ToArray());
                var parts = request.Node.Split('_', 3);
                current = new(name, int.Parse(parts[0].AsSpan(1)), int.Parse(parts[1]), turn.Now, args);
                if (beforeCall != null) await beforeCall(current, token);

                JsonNode? value;
                string? fault = null;
                long due = turn.Now;
                if (script.Bindings.TryGetValue(name, out var export) && export.Function != null)
                    value = export.Function(args.Select(a => a?.DeepClone()).ToArray());
                else
                {
                    if (respond == null && index >= test.Calls.Length) return Finish($"Unexpected call {name}{args.ToJsonString()}.");
                    var expected = respond == null ? test.Calls[index++] : await respond(current);
                    if (expected.Call != name || !JsonNode.DeepEquals(expected.Args, args))
                        return Finish($"Expected {expected.Call}{expected.Args.ToJsonString()}, got {name}{args.ToJsonString()}.");
                    if (expected.AtMs is long at && at != turn.Now)
                        return Finish($"Expected {name} at {at} ms, got {turn.Now} ms.");
                    if (expected.AfterMs < 0 || expected.AfterMs > long.MaxValue - turn.Now) return Finish("Simulated response time overflow.");
                    due += expected.AfterMs;
                    fault = expected.Fault;
                    value = fault == null ? expected.Returns.Deserialize<JsonNode>() : null;
                }
                if (fault == null && !signature.Result.Matches(value))
                    return Finish($"Invalid response to {name}. Expected {signature.Result}, got {Show(value)}.");
                steps.Add(new(current, due, value, fault));
                var signal = fault == null ? new CompositeSignal(request.Frame, "completed", Show(value)) :
                    new CompositeSignal(request.Frame, "failed", JsonSerializer.Serialize(new ActivityFault(fault, $"Simulated {name} fault")));
                turn.Send(turn.Instance.Ref, CompositeSignal.Kind, signal, due);
                current = null;
            }
        }
        if (turn.Status != ActorStatus.Finished) return Finish($"{turn.Status} {turn.Fault} {Show(turn.Output)}");
        if (respond != null) return Finish(null);
        if (index < test.Calls.Length) return Finish($"Missing call {index + 1}, expected {test.Calls[index].Call}.");
        if (!JsonNode.DeepEquals(test.Result.Deserialize<JsonNode>(), turn.Output))
            return Finish($"Expected result {test.Result.GetRawText()}, got {Show(turn.Output)}.");
        if (test.ElapsedMs is long elapsed && elapsed != turn.Now)
            return Finish($"Expected {elapsed} ms, got {turn.Now} ms.");
        return Finish(null);
    }

    private static string Show(JsonNode? value) => value?.ToJsonString() ?? "null";
}
