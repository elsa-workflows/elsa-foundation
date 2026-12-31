using System.Text.Json;
using System.Text.Json.Nodes;
using ElsaScript.Native;
using Kernel.Foundation.Contracts;
using Kernel.Model.Contracts;
using Kernel.Native;

namespace ElsaScript.Testing;

// Deliver one message per Native turn. The sequence breaks ties between simultaneous replies and timers.
internal sealed class VirtualTurn(WorkflowStart start, object state) : ITurn
{
    private readonly PriorityQueue<Message, (long Due, int Sequence)> queue = new();
    private readonly HashSet<string> recalled = [];
    private int sequence;
    public InstanceInfo Instance { get; } = new(new("scenario"), "test", start.Model, start.Workflow, null);
    public long Now { get; private set; }
    public IReadOnlyList<Message> Inbox { get; private set; } = [];
    public object State { get; set; } = state;
    public object? Ambient => null;
    public ActorStatus Status { get; private set; } = ActorStatus.Running;
    public string? Fault { get; private set; }
    public JsonNode? Output { get; private set; }
    public Queue<Request> Calls { get; } = new();

    public void Begin() => queue.Enqueue(new("start", Kinds.Start, start.Input), (0, 0));

    public void Advance()
    {
        while (queue.TryDequeue(out var message, out var time))
        {
            if (recalled.Remove(message.Id)) continue;
            Now = Math.Max(Now, time.Due);
            Inbox = [message];
            return;
        }
        throw new InvalidDataException("Workflow suspended without an outstanding timer or response.");
    }

    public void Record(object entry)
    {
        if (entry is string marker && marker.StartsWith(Request.Prefix, StringComparison.Ordinal))
            Calls.Enqueue(JsonSerializer.Deserialize<Request>(marker[Request.Prefix.Length..])!);
    }

    public void SetStatus(ActorStatus status, string? subStatus = null, object? output = null)
    {
        Status = status;
        Output = JsonSerializer.SerializeToNode(output);
        Fault = subStatus;
    }

    public string Send(ActorRef target, string kind, object? payload = null, long? dueAt = null)
    {
        if (target != Instance.Ref) throw Outside();
        var id = $"self-{++sequence}";
        queue.Enqueue(new(id, kind, JsonSerializer.Serialize(payload), Instance.Ref), (dueAt ?? Now, sequence));
        return id;
    }

    public void Recall(string id) => recalled.Add(id);
    public void Hold(Message item) => queue.Enqueue(item, (Now, ++sequence));
    private static NotSupportedException Outside() => new("External effects are unavailable in a scenario.");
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
