using System.Text.Json;
using Contract = Elsa.Workflows.Engine.Contracts;
using Models = Elsa.Workflows.Engine.Contracts;

namespace Elsa.Workflows.Engine.Model;

/// <param name="TimeLimit">How long each attempt may run. Nothing waits for the job, so it may stay in the queue for any time.</param>
internal sealed record DetachedRegisteredWorkRequest(string RunId, RegisteredWorkRequest Work, TimeSpan TimeLimit);

// A detached effect uses an ordinary durable birth. Its job can outlive the authored workflow's terminal commit.
internal sealed class DetachedRegisteredWork(
    Func<Contract.IJob, DetachedRegisteredWorkRequest, CancellationToken, ValueTask<object?>> run, Func<string, string?> jobPool,
    Action<DetachedRegisteredWorkRequest, TimeoutException> reportTimeout) : Models.IExecutionModel
{
    internal const string ModelKey = "registered-work";
    internal const string JobKey = "work";

    public string Key => ModelKey;
    public Type StateType => typeof(State);
    public int StateVersion => 1;

    private sealed record State(DetachedRegisteredWorkRequest? Request, long? DueAt = null, string? Pool = null);

    internal static Models.WorkflowStart Start(DetachedRegisteredWorkRequest request) =>
        new(ModelKey, ModelKey, JsonSerializer.Serialize(request));

    public object CreateState(Models.WorkflowStart start)
    {
        if (start.Workflow != ModelKey || start.Ephemeral || start.Input is null ||
            JsonSerializer.Deserialize<DetachedRegisteredWorkRequest>(start.Input) is not
                { RunId.Length: > 0, Work: { Name.Length: > 0, Node.Length: > 0, WaitId.Length: > 0, EffectKey.Length: > 0 } } request)
            throw new InvalidOperationException("The detached activity work has no valid originating effect.");
        return new State(request);
    }

    public object UpgradeState(string state, int fromVersion) =>
        throw new InvalidOperationException($"Detached activity work cannot read checkpoint version {fromVersion}.");

    public ValueTask TurnAsync(Models.ITurn turn, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var state = (State)turn.State;
        if (state.Request is null) return ValueTask.CompletedTask;
        if (state.DueAt is null && turn.Inbox.Any(message => message.Kind == Contract.Kinds.Start))
        {
            var pool = jobPool(state.Request.Work.Name);
            turn.StartJob(JobKey, state.Request, Burst.NoDeadline, pool);
            turn.State = state with { DueAt = checked(turn.Now + (long)Burst.NoDeadline.TotalMilliseconds), Pool = pool };
        }
        else
        {
            foreach (var message in turn.Inbox)
            {
                if (message.Kind != Contract.Kinds.JobFinished || message.Sender != turn.Instance.Ref || message.Payload is not { } payload ||
                    JsonSerializer.Deserialize<Contract.JobFinished>(payload) is not { Key: JobKey } result) continue;
                turn.State = new State(null);
                if (result.Error is null) turn.SetStatus(Contract.ActorStatus.Finished);
                else turn.SetStatus(Contract.ActorStatus.Faulted, "hosted.detached-work-faulted");
                break;
            }
        }
        return ValueTask.CompletedTask;
    }

    public async ValueTask<object?> ExecuteJobAsync(Contract.IJob job, CancellationToken cancellationToken)
    {
        if (job.Key != JobKey || job.Arguments is not { } json ||
            JsonSerializer.Deserialize<DetachedRegisteredWorkRequest>(json) is not { } request)
            throw new InvalidOperationException("The job does not own detached activity work.");
        // Nothing reads the result of detached work, but it can run again.
        if (await TimeLimited.RunAsync(token => run(job, request, token).AsTask(), request.TimeLimit, cancellationToken) is { } work)
            return await work as Contract.RetryableJobFailure;
        var timeout = new TimeoutException($"The background job '{request.Work.Name}' ran for more than {request.TimeLimit}.");
        reportTimeout(request, timeout);
        throw timeout;
    }

    public Contract.RestorePlan RestoreWaits(Models.InstanceInfo instance, object state) =>
        (State)state is { Request: { } request, DueAt: { } deadline } detached
            ? new([], [new Contract.JobSpec(JobKey, JsonSerializer.Serialize(request)) { Deadline = deadline, Pool = detached.Pool }], [])
            : new([], [], []);

    public long TerminalGrowth(Models.InstanceInfo instance, object state) => 0;
}
