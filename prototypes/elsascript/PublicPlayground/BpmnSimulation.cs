using System.Text.Json;
using System.Text.Json.Nodes;
using Bpmn.Interchange;
using Bpmn.Runtime.InMemory;
using Bpmn.Model.State;
using Bpmn.Semantics;
using ElsaScript.Testing;

/// <summary>One non-durable BPMN host per run. Only the playground simulation can perform work.</summary>
internal static class BpmnSimulation
{
    internal sealed record Binding(string Name, JsonArray Args);

    public static async Task<object> RunAsync(string xml, string data)
    {
        if (xml.Length > 200000 || data.Length > 40000 || xml.Contains("<!DOCTYPE", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Use a smaller BPMN process without a document type.");
        var document = new BpmnXmlReader().Read(xml);
        var process = document.Definitions.Processes.Single();
        var bindings = JsonSerializer.Deserialize<Dictionary<string, Binding>>(data, Playground.Json)!;
        bool? approved = null;
        var host = new InMemoryBpmnHost(new()
        {
            Conditions = new InMemoryConditions(request => request.Body.Trim() switch
            {
                "approved" when approved.HasValue => approved.Value ? BpmnConditionResult.True : BpmnConditionResult.False,
                _ => throw new InvalidDataException($"Unsupported or unavailable condition on {request.FlowId}.")
            }),
            MaxEvaluationsPerCall = 128
        });
        var instance = host.Start(process);
        long Now() => (long)host.Clock.Now.TotalMilliseconds;
        string[] Route() => instance.Transcript.SelectMany(entry => entry.TokenMoves)
            .Select(move => move.ElementId).Distinct().ToArray();
        string[] Waiting() => instance.Transcript.SelectMany(entry => entry.TokenMoves)
            .GroupBy(move => move.TokenId).Select(group => group.Last())
            .Where(move => move.To is BpmnTokenStatus.WaitingAtJoin or BpmnTokenStatus.AwaitingChild)
            .Select(move => move.ElementId).Distinct().ToArray();
        var steps = new List<Step>();
        var workIds = new List<string>();
        string? active = null;
        var simulation = new Simulation(async message =>
        {
            var prompt = JsonNode.Parse(message)!.AsObject();
            prompt["active"] = active;
            prompt["waiting"] = JsonSerializer.SerializeToNode(Waiting());
            prompt["route"] = JsonSerializer.SerializeToNode(Route());
            return await Playground.Interact(prompt.ToJsonString());
        });
        for (var turn = 0; !instance.IsFinished; turn++)
        {
            if (turn >= 64) throw new InvalidDataException("Stopped after 64 BPMN work items.");
            var work = instance.PendingWork.FirstOrDefault(w => w.DueAt == null);
            if (work == null)
            {
                var from = Now();
                var waiting = Waiting();
                var route = Route();
                if (!host.Clock.AdvanceToNextTimer())
                    throw new InvalidDataException("No work can proceed. Check the incoming paths at each join.");
                await Playground.Interact(JsonSerializer.Serialize(new { kind = "timer", from, to = Now(), waiting, route }, Playground.Json));
                continue;
            }

            active = work.ElementId;
            workIds.Add(active);
            if (!bindings.TryGetValue(active, out var binding))
                throw new InvalidDataException($"Choose a simulated activity for {active}.");
            if (binding.Name != "requestApproval")
                await Playground.Interact(JsonSerializer.Serialize(new { kind = "progress", active, approved, route = Route(), waiting = Waiting() }, Playground.Json));
            var call = new Invocation(binding.Name, steps.Count + 1, 1, Now(), binding.Args);
            var response = await simulation.Respond(binding.Name, call);
            if (binding.Name == "requestApproval")
                approved = response.Returns.GetProperty("action").GetString() == "Approve";
            steps.Add(new(call, Now(), JsonNode.Parse(response.Returns.GetRawText()), null));
            instance.CompleteWork(work);
        }
        if (!instance.IsCompleted) throw new InvalidDataException(instance.Fault?.ToString() ?? "BPMN simulation stopped.");
        return new { passed = true, approved, elapsedMs = Now(), steps, workIds, result = steps.LastOrDefault()?.Value, route = Route() };
    }
}
