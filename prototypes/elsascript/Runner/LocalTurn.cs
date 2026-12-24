using System.Text.Json;
using System.Text.Json.Nodes;
using ElsaScript.Native;
using Kernel.Foundation.Contracts;
using Kernel.Model.Contracts;
using Kernel.Native;

namespace Innovation;

public sealed record Envelope(long Due, Message Message);

/// <summary>Local JSON snapshot of the public Native model state plus the test host's inbox and clock.</summary>
public sealed class Checkpoint
{
    public string RunId { get; set; } = Guid.NewGuid().ToString("N");
    public int ModelVersion { get; set; }
    public JsonNode State { get; set; } = null!;
    public List<Envelope> Queue { get; set; } = [];
    public Dictionary<string, EventWait> Waits { get; set; } = new();
    public List<Request> Pending { get; set; } = [];
    [System.Text.Json.Serialization.JsonIgnore]
    public Dictionary<string, CallMarker> Live { get; } = new();
    [System.Text.Json.Serialization.JsonIgnore]
    public HashSet<string> Invoked { get; } = new();
    public List<string> History { get; set; } = [];
    public long Now { get; set; }
    public int Serial { get; set; }
    public ActorStatus Status { get; set; } = ActorStatus.Running;
    public JsonNode? Output { get; set; }
    public string? Fault { get; set; }
}

internal sealed class LocalTurn(Checkpoint cp, WorkflowStart start, Message message, object state) : ITurn
{
    public InstanceInfo Instance { get; } = new(new(cp.RunId), "local", start.Model, start.Workflow, null);
    public long Now => cp.Now;
    public IReadOnlyList<Message> Inbox { get; } = [message];
    public object State { get; set; } = state;
    public object? Ambient => null;
    public void Record(object entry)
    {
        if (entry is string marker && marker.StartsWith(CallMarker.Prefix, StringComparison.Ordinal))
        {
            var call = JsonSerializer.Deserialize<CallMarker>(marker[CallMarker.Prefix.Length..])!;
            if (call.Name == null) cp.Live.Remove(call.Frame);
            else cp.Live[call.Frame] = call;
        }
        if (entry is string line && line.StartsWith(Request.Prefix, StringComparison.Ordinal))
        {
            var call = JsonSerializer.Deserialize<Request>(line[Request.Prefix.Length..])!;
            cp.Pending.Add(call);
            cp.History.Add($"{Now} start {call.Operation} {call.Node} {call.Frame}");
        }
    }
    public void SetStatus(ActorStatus status, string? subStatus = null, object? output = null)
    {
        cp.Status = status;
        cp.Output = JsonSerializer.SerializeToNode(output);
        cp.Fault = subStatus;
        if (status != ActorStatus.Running)
        {
            cp.Live.Clear();
            cp.Waits.Clear();
            cp.Pending.Clear();
            cp.Queue.Clear();
        }
    }
    public string Send(ActorRef target, string kind, object? payload = null, long? dueAt = null)
    {
        if (target != Instance.Ref)
            throw Outside();
        var id = $"self-{++cp.Serial}";
        cp.Queue.Add(new(dueAt ?? Now, new(id, kind, JsonSerializer.Serialize(payload), Instance.Ref)));
        return id;
    }
    public void Recall(string id) => cp.Queue.RemoveAll(e => e.Message.Id == id);
    public void Hold(Message item) => cp.Queue.Add(new(Now, item));
    private static NotSupportedException Outside() => new("Capability outside the offline ElsaScript host.");
    public void Emit(string channel, object? item) => throw Outside();
    public void Reply(Message message, string channel, object? item) => throw Outside();
    public ActorRef Start(WorkflowStart spec, Placement placement = Placement.WithParent, bool detached = false) => throw Outside();
    public void StartJob(string key, object? arguments = null, TimeSpan? timeout = null) => throw Outside();
    public void CancelJob(string key) => throw Outside();
    public void Subscribe(string key, string wait, bool keep = false) => throw Outside();
    public void Unsubscribe(string key, string wait) => throw Outside();
    public string Publish(string key, string? payload, TimeSpan keepFor) => throw Outside();
    public void Rebind(string workflow) => throw Outside();
    public void SetLabel(string name, string? value) => throw Outside();
}
