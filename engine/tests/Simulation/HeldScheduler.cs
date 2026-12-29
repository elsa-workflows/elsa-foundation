namespace Elsa.Workflows.Engine.Simulation;

// A deterministic scheduler which does not execute a queued body until the witness releases it.
internal sealed class HeldScheduler : TaskScheduler
{
    private readonly Queue<Task> _tasks = new();
    public int Count => _tasks.Count;
    protected override void QueueTask(Task task) => _tasks.Enqueue(task);
    protected override bool TryExecuteTaskInline(Task task, bool previouslyQueued) => false;
    protected override IEnumerable<Task> GetScheduledTasks() => _tasks.ToArray();
    public void RunAll() { while (_tasks.TryDequeue(out var task)) TryExecuteTask(task); }
}
