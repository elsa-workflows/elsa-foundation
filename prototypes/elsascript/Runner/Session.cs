using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using ElsaScript;
using ElsaScript.Native;
using Kernel.Foundation.Contracts;
using Kernel.Model.Contracts;
using Kernel.Native;

namespace Innovation;

// Test boundary only. The caller owns the files. A snapshot is not a trusted external authorization token.
public sealed partial class Session
{
    public required string Source { get; set; }
    public required string Entry { get; set; }
    public required string Version { get; set; }
    public string? PinnedContract { get; set; }
    public required JsonObject Inputs { get; set; }
    public Fixture World { get; set; } = new();
    public Checkpoint Run { get; set; } = new();
    public static string Revision(string source, string entry) =>
        "elsascript-01-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(entry + "\n" + source)));

    public static Session Create(string source, string entry, JsonObject inputs, Fixture world)
    {
        var session = new Session { Source = source, Entry = entry, Version = Revision(source, entry), Inputs = inputs, World = world };
        var (script, model, start) = session.Load();
        session.PinnedContract = WorkflowSources.Fingerprint(script, script.Workflows[entry]);
        session.Run.ModelVersion = model.StateVersion;
        session.Run.State = JsonSerializer.SerializeToNode(model.CreateState(start), model.StateType)!;
        session.Run.Queue.Add(new(0, new("start", Kinds.Start, start.Input)));
        return session;
    }

    private (Script, NativeExecutionModel, WorkflowStart) Load()
    {
        if (Version != Revision(Source, Entry))
            throw new InvalidDataException("Definition revision changed.");
        var script = Script.Compile(Source, Contracts.Create());
        if (PinnedContract != null && PinnedContract != WorkflowSources.Fingerprint(script, script.Workflows[Entry]))
            throw new InvalidDataException("A pinned activity or extension contract changed. Restore the matching host.");
        var workflow = new Compiler(script, Contracts.Bind).Build(Entry, Version);
        var parameters = script.Workflows[Entry].Parameters.Keys.ToArray();
        if (Inputs.Count != parameters.Length || parameters.Where((name, index) =>
            !Inputs.TryGetPropertyValue(name, out var arg) || !script.Signatures[Entry].Inputs[index].Matches(arg)).Any())
            throw new InvalidDataException("Invalid entry inputs. Expected " + string.Join(", ", parameters) + ".");
        return (script, new NativeExecutionModel(new WorkflowRegistry().Add(workflow)),
            NativeExecutionModel.Start(workflow, Modes.Durable, Inputs));
    }

    public async Task Pump(Func<Checkpoint, Task>? progress = null)
    {
        var (script, model, start) = Load();
        if (Run.ModelVersion != model.StateVersion)
            throw new InvalidDataException("Native model version changed.");
        for (int turns = 0; turns < 4096; turns++)
        {
            if (Run.Status != ActorStatus.Running)
            {
                if (Run.Status != ActorStatus.Faulted)
                    DiscardRecovery();
                return;
            }
            var envelope = Run.Queue.MinBy(e => e.Due);
            var active = Run.Pending.Where(x => !Run.Waits.ContainsKey(x.Frame) && !World.NeedsInput(x)).MinBy(World.Due);
            if (envelope != null && (active == null || envelope.Due <= World.Due(active)))
            {
                await Deliver(envelope, model, start);
                if (progress != null && Run.Live.Count > 0) await progress(Run);
                foreach (var pending in Run.Pending.ToArray())
                {
                    if (Run.Waits.ContainsKey(pending.Frame)) continue;
                    if (script.Bindings.TryGetValue(pending.Operation, out var item))
                    {
                        var reply = await Contracts.Activities.Execute(item, pending, Run);
                        if (reply == null) continue;
                        Observe(pending, reply);
                        SendResponse(pending, reply, script);
                    }
                    else World.Admit(pending, Run);
                }
                continue;
            }
            if (active == null)
            { DiscardRecovery(); return; }
            Run.Now = Math.Max(Run.Now, World.Due(active));
            var answer = World.Answer(active, Run);
            if (answer == null)
                continue; // still waiting after a reassignment
            Observe(active, answer);
            SendResponse(active, answer, script);
        }
        throw new InvalidDataException("Local turn limit exceeded.");
    }

    private async Task Deliver(Envelope envelope, NativeExecutionModel model, WorkflowStart start)
    {
        Run.Now = Math.Max(Run.Now, envelope.Due);
        Run.Queue.Remove(envelope);
        var state = Run.State.Deserialize(model.StateType)!;
        var turn = new LocalTurn(Run, start, envelope.Message, state);
        await model.TurnAsync(turn, CancellationToken.None);
        Run.State = JsonSerializer.SerializeToNode(turn.State, model.StateType)!;
    }

    private void SendResponse(Request request, Answer answer, Script script)
    {
        if (answer.Error == null && !script.Signatures[request.Operation].Result.Matches(answer.Value))
            throw new InvalidDataException($"Response violates {request.Operation}'s result contract.");
        if (!Run.Pending.Remove(request))
            throw new InvalidDataException("Operation is no longer waiting.");
        World.Deadlines.Remove(request.Frame);
        var signal = answer.Error == null
            ? new CompositeSignal(request.Frame, "completed", answer.Value?.ToJsonString() ?? "null")
            : new CompositeSignal(request.Frame, "failed", JsonSerializer.Serialize(answer.Error));
        Run.History.Add($"{Run.Now} {answer.Error?.Code ?? "done"} {request.Operation} {request.Frame}");
        Enqueue(CompositeSignal.Kind, signal);
    }
    private void Enqueue(string kind, object data) =>
        Run.Queue.Add(new(Run.Now, new($"in-{++Run.Serial}", kind, JsonSerializer.Serialize(data))));

    public async Task Decide(string task, string actor, string decision)
    {
        if (decision is not ("approved" or "held" or "superseded"))
            throw new InvalidDataException("Invalid decision.");
        var (script, _, _) = Load();
        var pending = Run.Pending.SingleOrDefault(r => r.Operation == "requestApproval" && TaskId(r) == task)
            ?? throw new InvalidDataException("Approval task is stale or unknown.");
        if (pending.Text(0) != actor)
            throw new InvalidDataException("Wrong local fixture identity.");
        if (decision == "superseded")
            World.Replace();
        if (pending[1]!["candidate"]!.GetValue<string>() != World.Candidate)
            decision = "superseded";
        SendResponse(pending, new(new JsonObject { ["decision"] = decision }), script);
        await Pump();
    }
    public string TaskId(Request r) => Run.RunId + "-" + r.Frame;

    public async Task Resume(string id, JsonElement payload)
    {
        var wait = Run.Waits.Values.SingleOrDefault(w => w.Id == id)
            ?? throw new InvalidDataException("Stale or unknown event wait.");
        var (script, _, _) = Load();
        var request = Run.Pending.Single(p => p.Frame == wait.Frame);
        var reply = await Contracts.Activities.Execute(script.Bindings[request.Operation], request, Run, wait, payload);
        if (reply == null) return; // callback replaced the previous wait
        Run.Waits.Remove(wait.Frame);
        Observe(request, reply);
        SendResponse(request, reply, script);
        await Pump();
    }

    public async Task Cancel()
    {
        if (Run.Status != ActorStatus.Running)
            throw new InvalidDataException("The run has ended.");
        if (Run.Waits.Count > 0)
        {
            var (script, _, _) = Load();
            foreach (var wait in Run.Waits.Values)
            {
                var request = Run.Pending.Single(p => p.Frame == wait.Frame);
                await Contracts.Activities.Execute(script.Bindings[request.Operation], request, Run, wait, cancel:true);
            }
        }
        Enqueue(NativeKinds.Cancel, new { });
        await Pump();
    }
}
