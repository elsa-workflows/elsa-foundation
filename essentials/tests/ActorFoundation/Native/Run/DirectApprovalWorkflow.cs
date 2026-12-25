using System.Text.Json;

namespace Kernel.Native.Preview;

/// <summary>An approval that waits in its own frame for two direct, creation-bound messages.</summary>
internal sealed class DirectApprovalWorkflow : CompositeActivity, ISignalledComposite
{
    internal const string Definition = "direct-approval";
    internal const string JobDefinition = "direct-approval-with-job";
    internal const string TimedDefinition = "direct-approval-with-timed-job";
    internal const string TimeoutDefinition = "direct-approval-with-timeout";
    internal const string TakeoverDefinition = "direct-approval-with-timed-takeover";
    internal const string TakeoverCompletionDefinition = "direct-approval-with-timed-takeover-completion";
    internal const string ActiveJobEntry = "core-preview-timed-job-entered: ";
    internal const string TimeoutBoundary = "catch-timeout";
    internal const string JobNode = "approval-job";
    internal const string SuccessorJobNode = "approval-follow-up";
    internal const string JobResult = "approval processed";
    internal const string WaitEntry = "awaiting-approval:";
    public DirectApprovalWorkflow() { }

    internal static Workflow Build() => Wf.Workflow(Definition, TestWf.Node<DirectApprovalWorkflow>("approve"));

    internal static Workflow BuildWithJob() => Wf.Workflow(JobDefinition, TestWf.Sequence("main",
        TestWf.Node<DirectApprovalWorkflow>("approve"), TestWf.Job<ProcessApproval>(JobNode)));

    internal static Workflow BuildWithTimedJob(bool timesOut = false)
    {
        var work = TestWf.Job(JobNode, timesOut ? typeof(WaitForCancellation) : typeof(ProcessApproval), TimeSpan.FromSeconds(timesOut ? 2 : 20));
        var approve = TestWf.Node<DirectApprovalWorkflow>("approve");
        if (timesOut)
            return Wf.Workflow(TimeoutDefinition, TestWf.Sequence("main", approve, TestWf.Node<CatchTimeout>(TimeoutBoundary).With(work)));

        var followUp = TestWf.Job<ProcessApproval>(SuccessorJobNode, TimeSpan.FromSeconds(20));
        return Wf.Workflow(TimedDefinition, TestWf.Sequence("main", approve, work, followUp));
    }

    internal static Workflow BuildWithTimedTakeover(string? releaseFile = null)
    {
        var work = TestWf.Job<WaitForTakeover>(JobNode, TimeSpan.FromSeconds(releaseFile is null ? 15 : 45));
        if (releaseFile is not null)
            work.Inputs[nameof(WaitForTakeover.ReleaseFile)] = releaseFile;
        return Wf.Workflow(releaseFile is null ? TakeoverDefinition : TakeoverCompletionDefinition, TestWf.Sequence("main", TestWf.Node<DirectApprovalWorkflow>("approve"),
            TestWf.Node<CatchTimeout>(TimeoutBoundary).With(work)));
    }

    public sealed class WaitForTakeover : Activity<string>
    {
        [Input] public string? ReleaseFile { get; set; }

        protected override async ValueTask<Transition> ExecuteAsync(TestContext context)
        {
            Console.WriteLine($"{ActiveJobEntry}{context.Instance.Id} {context.EffectKey}");
            if (ReleaseFile is null)
                await Task.Delay(Timeout.InfiniteTimeSpan, context.CancellationToken);
            else
                while (!File.Exists(ReleaseFile))
                    await Task.Delay(TimeSpan.FromMilliseconds(50), context.CancellationToken);
            context.CancellationToken.ThrowIfCancellationRequested();
            return Complete(JobResult);
        }
    }

    public sealed class WaitForCancellation : Activity<string>
    {
        protected override async ValueTask<Transition> ExecuteAsync(TestContext context)
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, context.CancellationToken);
            return Complete(JobResult);
        }
    }

    public sealed class CatchTimeout : CompositeActivity
    {
        protected override void Execute(CompositeContext context) => context.Schedule(context.Children.Single());
        protected override void OnChildCompleted(CompositeContext context, ChildCompleted child) => context.Complete(result: child.Result);
        protected override void OnChildFaulted(CompositeContext context, ChildFaulted child) => context.Complete(result: Values.From(child.Fault.Message));
    }

    public sealed class ProcessApproval : Activity<string>
    {
        protected override ValueTask<Transition> ExecuteAsync(TestContext context) => ValueTask.FromResult(Complete(JobResult));
    }

    protected override void Execute(CompositeContext context)
    {
        context.SetState(Array.Empty<string>());
        context.Record(WaitEntry + context.FrameId);
    }

    public bool CanAccept(CompositeContext context) => true;

    public void Accept(CompositeContext context, string messageId, CompositeSignal signal)
    {
        if (signal.Name != "approve" || string.IsNullOrEmpty(signal.Value))
        {
            context.Record("ignored:" + messageId);
            return;
        }

        var approvals = context.ReadState<List<string>>()!;
        approvals.Add(signal.Value);
        context.Record("approved:" + messageId);
        if (approvals.Count == 2)
            context.Complete(result: JsonSerializer.SerializeToNode(approvals));
        else
            context.SetState(approvals);
    }

    protected override void OnChildCompleted(CompositeContext context, ChildCompleted child) =>
        throw new InvalidOperationException("The direct approval activity has no children.");
}
