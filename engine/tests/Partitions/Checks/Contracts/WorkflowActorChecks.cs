using System.Text.Json;
using System.Text.Json.Nodes;

namespace Elsa.Workflows.Engine.Partitions.Checks.Contracts;

// Inside the namespace, so that these win over the same names in the project's global usings.
using Elsa.Actors.Core;
using Elsa.Workflows.Engine.Core;
using Elsa.Workflows.Engine.Model.WorkflowActors;

internal static class WorkflowActorChecks
{
    private const long Now = 1_700_000_000_000;

    public static async Task<int> RunAsync()
    {
        var faults = 0;
        void Check(bool ok, string title)
        {
            Console.WriteLine($"{(ok ? "ok" : "FAIL")} {title}");
            if (!ok) faults++;
        }

        var actor = new WorkflowActor([new Probe()]);
        var start = WorkflowActor.Start(new WorkflowStart("probe", "initial", "\"input\""));
        var header = new ActorHeader(new("a297"), start.Type, "acme", ActorStatus.Running, null, null, null, start.TypeData,
            new Dictionary<string, string>());
        var ordinary = new PlainTurn(header, null, [new("s", Kinds.Suspend)]) { Memory = "unchanged" };
        var refused = false;
        try { await actor.TurnAsync(ordinary, CancellationToken.None); }
        catch (InvalidOperationException) { refused = true; }
        Check(refused && Equals(ordinary.Memory, "unchanged") && ordinary.Header == header,
            "a workflow requires the sink before even a command can change the turn");

        var turn = new RecordingTurn(header, null, [new("birth", Kinds.Start, start.Input)]);
        await actor.TurnAsync(turn, CancellationToken.None);
        Check(actor.ContributionTypes is [var type, var output] && type == typeof(ActorValueRecord) && output == typeof(WorkflowOutputProjection) &&
            turn.Contributions is [ActorValueRecord { Status: ActorRecordedValueStatus.Withheld, Key: "secret" }],
            "the model records a value through the current workflow actor's declared sink");
        Check(turn.State == "\"input\"" && turn.Header.Labels.GetValueOrDefault("definition") == "rebound",
            "the workflow actor creates typed state and persists its rebound definition through the contract");
        Check(turn.Sent is { Target.Id: "a297", Payload: "[1,2]", DueAt: Now + 1 },
            "the workflow actor serializes a model send and carries the opaque target and due time unchanged");
        Check(turn.Job is { Key: "job", Timeout: var timeout } && timeout == TimeSpan.FromSeconds(2),
            "the model's background job timeout crosses the actor boundary");

        var plan = actor.RestoreWaits(turn.Header, turn.State!);
        Check(turn.Job is { } job && plan.Jobs is [{ Key: "job" } restored] && restored.Arguments == job.Arguments &&
            plan.Timers is [{ Due: Now + 1 }] && plan.Subscriptions is [{ Keep: true }],
            "restoration uses the same invocation recipe as the first job start");
        var result = await actor.ExecuteJobAsync(new Job(header.Ref, turn.Job?.Arguments), CancellationToken.None);
        Check(Equals(result, "a297:job:e803:1:100:job-args"), "background execution preserves the job attempt context and model arguments");

        var suspend = new RecordingTurn(turn.Header, turn.State, [new("s", Kinds.Suspend)]);
        await actor.TurnAsync(suspend, CancellationToken.None);
        var resume = new RecordingTurn(suspend.Header, suspend.State, [new("r", Kinds.Resume)]);
        await actor.TurnAsync(resume, CancellationToken.None);
        Check(actor.Withholds(suspend.Header) && !actor.Withholds(resume.Header) && suspend.State == turn.State && resume.State == turn.State,
            "suspend and resume change withholding through the header and leave workflow state intact");
        var finish = new RecordingTurn(resume.Header, resume.State, [new("end", "finish")]);
        await actor.TurnAsync(finish, CancellationToken.None);
        Check(finish.Ended is { Status: ActorStatus.Finished, Output: "input" }, "the model's terminal result crosses the actor boundary");
        var named = new RecordingTurn(resume.Header, resume.State, [new("end", "named")]);
        await actor.TurnAsync(named, CancellationToken.None);
        Check(named.Ended?.Output is JsonObject full && (string?)full["secret"] == "private" &&
            named.Contributions is [WorkflowOutputProjection { Names: """["public","secret"]""", Value: { } body }] &&
            body.AsSpan().SequenceEqual("""{"public":7}"""u8),
            "the actor ends with the whole result while the workflow records all names and only the permitted values");
        var unsupported = new RecordingTurn(resume.Header, resume.State, [new("end", "unsupported")]);
        await actor.TurnAsync(unsupported, CancellationToken.None);
        Check(unsupported.Ended?.Output is JsonObject opaque && (string?)opaque["secret"] == "private" &&
            unsupported.Notice == "receipt" &&
            unsupported.Contributions is [WorkflowOutputProjection { Names: """["public","secret"]""", Value: null }],
            "an unsupported replacement retains names only without changing the result or child notice");
        var malformed = new RecordingTurn(resume.Header, resume.State, [new("end", "malformed")]);
        await actor.TurnAsync(malformed, CancellationToken.None);
        Check(malformed.Ended is { Status: ActorStatus.Finished, Output: JsonObject } &&
            malformed.Contributions is [WorkflowOutputProjection { Names: """["public","secret"]""", Value: null }],
            "a malformed filtered body cannot abort completion or expose the unfiltered result");
        var newer = new WorkflowActor([new Probe(2)]);
        var newerTurn = new RecordingTurn(header, null, [new("birth", Kinds.Start, start.Input)]);
        await newer.TurnAsync(newerTurn, CancellationToken.None);
        var newerEnded = newerTurn.Header with { Status = ActorStatus.Finished };
        var metadata = new RecordingTurn(newerEnded, newerTurn.State, [new("q", "metadata"), new("d", "late")]);
        await actor.TurnAsync(metadata, CancellationToken.None);
        Check(metadata.ReplyCount == 1 && metadata.LastRecord is not null && metadata.State == newerTurn.State && metadata.Ended is null,
            "an older workflow actor answers a future-state metadata question without rewriting the model state");

        var missingModel = WorkflowActor.Start(new("unknown", "one"));
        var terminate = new RecordingTurn(header with { TypeData = missingModel.TypeData }, JsonSerializer.Serialize("saved"), [new("t", Kinds.Terminate)]);
        await actor.TurnAsync(terminate, CancellationToken.None);
        Check(terminate.Ended is { Status: ActorStatus.Cancelled }, "the workflow actor handles terminate without entering a missing model");
        Check(actor.TerminalGrowth(terminate.Header, terminate.State!) == 0 &&
              actor.TerminalGrowth(newerTurn.Header, newerTurn.State!) == 0 &&
              newer.TerminalGrowth(newerTurn.Header, newerTurn.State!) == 1,
            "the workflow actor reserves model growth only when this version can enter the model's termination code");
        return faults == 0 ? 0 : 1;
    }

    private sealed class Probe(int version = 1) : IExecutionModel, IModelMetadata
    {
        public string Key => "probe";
        public Type StateType => typeof(string);
        public int StateVersion => version;
        public object CreateState(WorkflowStart start) => JsonSerializer.Deserialize<string>(start.Input!)!;
        public object UpgradeState(string state, int fromVersion) => throw new InvalidOperationException("Unexpected version.");

        public ValueTask TurnAsync(ITurn turn, CancellationToken cancellationToken)
        {
            if (turn.Inbox[0].Kind == Kinds.Start)
            {
                turn.RecordValue(new(ActorRecordedValueKind.Input, "secret", "step", ActorRecordedValueStatus.Withheld, 0, null, null));
                turn.Rebind("rebound");
                turn.Send(turn.Instance.Ref, "timer", new[] { 1, 2 }, turn.Now + 1);
                turn.StartJob("job", "job-args", TimeSpan.FromSeconds(2));
            }
            else if (turn.Inbox[0].Kind is "named" or "unsupported" or "malformed")
            {
                turn.SetChildNoticeMetadata("receipt");
                turn.RecordOutput(turn.Inbox[0].Kind switch
                {
                    "named" => new JsonObject { ["public"] = 7 },
                    "malformed" => JsonNode.Parse("""{"public":"\uD800"}""")!,
                    _ => new { Visible = 7 }
                });
                turn.SetStatus(ActorStatus.Finished, output: new JsonObject { ["public"] = 7, ["secret"] = "private" });
            }
            else if (turn.Inbox[0].Kind == "finish")
                turn.SetStatus(ActorStatus.Finished, output: turn.State);
            else throw new InvalidOperationException("Unexpected input.");
            return default;
        }

        public ValueTask<object?> ExecuteJobAsync(IJob job, CancellationToken cancellationToken) =>
            new($"{job.Actor.Id}:{job.Key}:{job.AttemptId}:{job.AttemptNumber}:{job.Deadline}:{JsonSerializer.Deserialize<string>(job.Arguments!)}");

        public RestorePlan RestoreWaits(InstanceInfo instance, object state) =>
            new([new("timer", "timer", "[1,2]", Now + 1)], [new("job", "\"job-args\"")], [new("event", "wait", true)]);

        public long TerminalGrowth(InstanceInfo instance, object state) => 1;
        public bool HandlesMetadata(Message message) => message.Kind == "metadata";
        public ValueTask MetadataAsync(ITurn turn, ActorStatus status, long? endedAt, CancellationToken cancellationToken) => throw new InvalidOperationException("The future state is opaque.");
        public void TerminateMetadata(object state) { }
        public bool ProtectsDeletion(object state, long? endedAt, long now) => false;
    }

    private sealed record Job(ActorRef Actor, string? Arguments) : IJob
    {
        public string Key => "job";
        public string AttemptId => "e803";
        public int AttemptNumber => 1;
        public int FailedAttempts => 0;
        public long? Deadline => 100;
    }

    private sealed class RecordingTurn(ActorHeader header, string? state, IReadOnlyList<Message> inbox)
        : PlainTurn(header, state, inbox), IActorContributionSink
    {
        public List<object> Contributions { get; } = [];
        public void Add<T>(T data) where T : notnull => Contributions.Add(data);
    }

    private class PlainTurn(ActorHeader header, string? state, IReadOnlyList<Message> inbox) : IActorTurn
    {
        public ActorHeader Header { get; private set; } = header;
        public ActorStartSettings? StartSettings => null;
        public long Now => WorkflowActorChecks.Now;
        public IReadOnlyList<Message> Inbox { get; } = inbox;
        public string? State { get; set; } = state;
        public object? Memory { get; set; }
        public string? JobPool => null;
        public object? Ambient => null;
        public int ReplyCount { get; private set; }
        public object? LastRecord { get; private set; }
        public (ActorRef Target, string? Payload, long? DueAt)? Sent { get; private set; }
        public (string Key, string? Arguments, TimeSpan? Timeout)? Job { get; private set; }
        public (ActorStatus Status, object? Output)? Ended { get; private set; }

        public string Send(ActorRef target, string kind, string? payload, long? dueAt)
        {
            Sent = (target, payload, dueAt);
            return "timer";
        }

        public void StartJob(string key, string? arguments, TimeSpan? timeout, string? pool) => Job = (key, arguments, timeout);
        public void End(ActorStatus status, object? output) => Ended = (status, output);
        public string? Notice { get; private set; }
        public void EndWithChildNotice(ActorStatus status, object? output, string noticeMetadata)
        {
            Notice = noticeMetadata;
            End(status, output);
        }

        public void SetHeader(string typeData, IReadOnlyDictionary<string, string> labels) => Header = Header with { TypeData = typeData, Labels = labels };

        public void Emit(string channel, object? item) => throw Unexpected();
        public void Reply(Message message, string channel, object? item) => ReplyCount++;
        public void Recall(string id) => throw Unexpected();
        public ActorRef Start(StartSpec spec, Placement placement, bool detached) => throw Unexpected();
        public void CancelJob(string key) => throw Unexpected();
        public void Hold(Message message) => throw Unexpected();
        public void Subscribe(string key, string wait, bool keep) => throw Unexpected();
        public void Unsubscribe(string key, string wait) => throw Unexpected();
        public string Publish(string key, string? payload, TimeSpan keepFor) => throw Unexpected();
        public void Record(object entry) => LastRecord = entry;

        private static InvalidOperationException Unexpected() => new("This call is outside the workflow actor boundary witness.");
    }
}
