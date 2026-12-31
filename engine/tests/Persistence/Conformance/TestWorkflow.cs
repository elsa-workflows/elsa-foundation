using System.Text.Json;
using Elsa.Actors.Core;
using Elsa.Workflows.Engine.Core;
using IActorType = Elsa.Actors.Core.IActorType;
using IJob = Elsa.Actors.Core.IJob;
using Kinds = Elsa.Actors.Durable.Kinds;
using Message = Elsa.Actors.Core.Message;

namespace Elsa.Workflows.Engine.Persistence.Conformance;

/// <summary>A workflow that remembers what it received, and does what the kind of a message says with the message's payload.</summary>
internal sealed class TestWorkflow(string type) : IActorType, IActorContributions
{
    internal const string End = "end", Fail = "fail", Wait = "wait", Publish = "publish", Write = "write", Label = "label", Step = "step",
        Value = "value", ShortValue = "short-value", Job = "job", Child = "child";
    internal const string Paid = "event:paid";
    /// <summary>The job that may take two seconds.</summary>
    internal const string ShortJob = "short";
    /// <summary>The activity execution that records the values.</summary>
    internal const string Recorder = "recorder";

    public string Type => type;
    public IReadOnlyList<Type> ContributionTypes { get; } = [typeof(ActorValueRecord), typeof(WorkflowOutputProjection)];
    internal List<(ActorRef Actor, Message Message)> Received { get; } = [];
    internal bool Fails { get; set; } = true;
    internal ActorRef? Protected { get; set; }
    /// <summary>What a turn waits for that ends the workflow or takes the result of a job.</summary>
    internal Task Gate { get; set; } = Task.CompletedTask;

    public async ValueTask TurnAsync(IActorTurn turn, CancellationToken cancellationToken)
    {
        if (Fails && turn.Inbox.Any(message => message.Kind == Fail)) throw new InvalidOperationException("The message says so.");
        Received.AddRange(turn.Inbox.Select(message => (turn.Header.Ref, message)));
        if (turn.Inbox.Any(message => message.Kind is End or Kinds.JobFinished)) await Gate.WaitAsync(cancellationToken);
        if (Fails && turn.Inbox.Any(message => message is { Kind: Kinds.JobFinished, Payload: { } result } && result.Contains(Fail))) throw new InvalidOperationException("The message says so.");
        foreach (var message in turn.Inbox) Follow(message, turn, (IActorContributionSink)turn);
        if (turn.Inbox.Any(message => message.Kind == Kinds.Terminate)) turn.End(ActorStatus.Cancelled);
    }

    private static void Follow(Message message, IActorTurn turn, IActorContributionSink contributions)
    {
        switch (message.Kind)
        {
            case Wait: turn.Subscribe(message.Payload!, "wait", keep: true); break;
            case Publish: turn.Publish(Paid, message.Payload, TimeSpan.Zero); break;
            case Write:
                turn.State = JsonSerializer.Serialize(message.Payload);
                turn.Record(new { Wrote = message.Payload });
                break;
            case Label: turn.SetHeader("labelled", new Dictionary<string, string> { ["color"] = message.Payload! }); break;
            case Step: turn.Record(new { NativeStructure = 1, Kind = 2, At = 1, Frame = message.Payload, Node = "node", Parent = (string?)null }); break;
            case Value: Record(retention: null); break;
            case ShortValue: Record(retention: 1); break;
            case Job: turn.StartJob(message.Payload!, "arguments of " + message.Payload, message.Payload == ShortJob ? TimeSpan.FromSeconds(2) : TimeSpan.FromHours(1)); break;
            case Child: turn.Start(new(HostSide.Workflow, "child", message.Payload)); break;
            // The parent names the job of its child.
            case Kinds.Start when message.Payload is { } job: turn.StartJob(job, null, TimeSpan.FromHours(1)); break;
            case End:
                contributions.Add(new WorkflowOutputProjection("""["total"]""", """{"total":1}"""u8.ToArray()));
                turn.End(ActorStatus.Finished);
                break;
        }

        void Record(long? retention)
        {
            var value = JsonSerializer.SerializeToUtf8Bytes(message.Payload);
            contributions.Add(new ActorValueRecord(ActorRecordedValueKind.Variable, message.Payload!, Recorder, ActorRecordedValueStatus.Recorded,
                value.Length, value, retention));
        }
    }

    public bool Withholds(ActorHeader header) => false;
    public ValueTask<object?> ExecuteJobAsync(IJob job, CancellationToken cancellationToken) => throw new NotSupportedException();
    public RestorePlan RestoreWaits(ActorHeader header, string state) => new([], [], []);
    public long TerminalGrowth(ActorHeader header, string state) => 0;
    public bool ProtectsDeletion(ActorHeader header, string state, long now) => header.Ref == Protected;
}
