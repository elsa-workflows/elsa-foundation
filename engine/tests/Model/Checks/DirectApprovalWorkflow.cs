using System.Text.Json;
using Elsa.Activities;

namespace Elsa.Workflows.Engine.Model.Checks;

using CompositeContext = Elsa.Activities.CompositeContext;
using ChildCompleted = Elsa.Activities.ChildCompleted;
using ChildFaulted = Elsa.Activities.ChildFaulted;

/// <summary>An approval that waits for two direct, creation-bound messages, one for each of its gates.</summary>
[Activity("Tests.DirectApproval"), Version("1.0.0"), ActivityOutcome("Done")]
[ActivityChildSlot("Items", "items", "Items", ActivityChildSlotCardinalities.Many)]
internal sealed class DirectApprovalWorkflow : Elsa.Activities.CompositeActivity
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
    internal const string First = "first", Second = "second";

    internal static Node Approval(string id) => TestWf.Container<DirectApprovalWorkflow>(id, TestWf.Node<Gate>(First), TestWf.Node<Gate>(Second));

    internal static Workflow Build() => Wf.Workflow(Definition, Approval("approve"));

    internal static Workflow BuildWithJob() => Wf.Workflow(JobDefinition, TestWf.Sequence("main",
        Approval("approve"), TestWf.Job<ProcessApproval>(JobNode)));

    internal static Workflow BuildWithTimedJob(bool timesOut = false)
    {
        var work = TestWf.Job(JobNode, timesOut ? typeof(WaitForCancellation) : typeof(ProcessApproval), TimeSpan.FromSeconds(timesOut ? 2 : 20));
        var approve = Approval("approve");
        if (timesOut)
            return Wf.Workflow(TimeoutDefinition, TestWf.Sequence("main", approve, TestWf.Container<CatchTimeout>(TimeoutBoundary, work)));

        var followUp = TestWf.Job<ProcessApproval>(SuccessorJobNode, TimeSpan.FromSeconds(20));
        return Wf.Workflow(TimedDefinition, TestWf.Sequence("main", approve, work, followUp));
    }

    internal static Workflow BuildWithTimedTakeover(string? releaseFile = null)
    {
        var work = TestWf.Job<WaitForTakeover>(JobNode, TimeSpan.FromSeconds(releaseFile is null ? 15 : 45));
        if (releaseFile is not null)
            work.Inputs[nameof(WaitForTakeover.ReleaseFile)] = releaseFile;
        return Wf.Workflow(releaseFile is null ? TakeoverDefinition : TakeoverCompletionDefinition, TestWf.Sequence("main", Approval("approve"),
            TestWf.Container<CatchTimeout>(TimeoutBoundary, work)));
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

    [Activity("Tests.CatchTimeout"), Version("1.0.0"), ActivityOutcome("Done")]
    [ActivityChildSlot("Items", "items", "Items", ActivityChildSlotCardinalities.Many)]
    public sealed class CatchTimeout : CompositeActivity<string>
    {
        public override void Execute(CompositeContext context) => context.Schedule(context.Children("Items").Single());
        public override void OnChildCompleted(CompositeContext context, ChildCompleted child) => context.Complete(result: child.Result);
        public override void OnChildFaulted(CompositeContext context, ChildFaulted child) =>
            context.Complete(result: JsonSerializer.SerializeToElement(child.Fault.Message));
    }

    public sealed class ProcessApproval : Activity<string>
    {
        protected override ValueTask<Transition> ExecuteAsync(TestContext context) => ValueTask.FromResult(Complete(JobResult));
    }

    /// <summary>The approvals that a run has received, in the order of its gates.</summary>
    internal static IEnumerable<string> Approvals(NativeState state) =>
        new[] { First, Second }.Where(state.Results.ContainsKey).Select(gate => state.Results[gate]!.GetValue<string>());

    /// <summary>The gate that a journal entry records the approval of, or null for any other entry.</summary>
    internal static string? ApprovalOf(string entry) => entry.Split(":approved:") is [_, var gate] ? gate : null;

    public override void Execute(CompositeContext context)
    {
        foreach (var approval in context.Children("Items")) context.Schedule(approval);
    }

    public override void OnChildCompleted(CompositeContext context, ChildCompleted child)
    {
        context.Record(JsonSerializer.SerializeToElement("approved:" + child.Child));
        if (context.Running.Count == 0) context.Complete();
    }
}
