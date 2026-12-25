using Kernel.EntityFramework;
using Contract = Kernel.Foundation.Contracts;

namespace Kernel.Native.Run;

/// <summary>A purchase with an optional risk approval, joined with a finance approval.</summary>
internal static class PurchaseFlowchart
{
    internal const string Definition = "purchase-flowchart";

    internal static Workflow Build() => Wf.Workflow(Definition,
        TestWf.Flowchart("purchase",
            [Wf.Set("start", "ready", false), TestWf.If("decision", Binding.Expr("input.manualReview")),
             TestWf.Node<Approval>("risk"), Wf.Set("bypass", "bypassed", true), TestWf.Node<Approval>("finance"),
             Wf.Set("join", "ready", true)],
            [new("start", "decision"), new("start", "finance"), new("decision", "risk", "True"),
             new("decision", "bypass", "False"), new("risk", "join"), new("bypass", "join"), new("finance", "join")],
            ("join", Gateway.ParallelJoin)),
        ("bypassed", false));

    internal static NativeState State(EfStore.RootImage image) => Json.Read<NativeState>(image.State!);
    internal static string Frame(NativeState state, string node) => state.Frames.Values.Single(frame => frame.Node == node).Id;
    internal static bool IsJoin(Contract.JournalEntry entry) =>
        entry.Entry.StartsWith("\"j:", StringComparison.Ordinal) && entry.Entry.Contains(":join:", StringComparison.Ordinal);

    public sealed class Approval : CompositeActivity, ISignalledComposite
    {
        protected override void Execute(CompositeContext context) { }
        public bool CanAccept(CompositeContext context) => true;
        public void Accept(CompositeContext context, string messageId, CompositeSignal signal)
        {
            if (signal is { Name: "approve", Value: { } value }) context.Complete(result: Values.From(value));
        }
        protected override void OnChildCompleted(CompositeContext context, ChildCompleted child) =>
            throw new InvalidOperationException("An approval has no children.");
    }
}
