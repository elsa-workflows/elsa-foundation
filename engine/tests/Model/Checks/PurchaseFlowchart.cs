using Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;
using Contract = Elsa.Workflows.Engine.Contracts;

namespace Elsa.Workflows.Engine.Model.Checks;

/// <summary>A purchase with an optional risk approval, joined with a finance approval.</summary>
internal static class PurchaseFlowchart
{
    internal const string Definition = "purchase-flowchart";

    internal static Workflow Build() => Wf.Workflow(Definition,
        TestWf.Flowchart("purchase",
            [Wf.Set("start", "ready", false), TestWf.If("decision", Binding.Expr("input.manualReview")),
             TestWf.Node<Gate>("risk"), Wf.Set("bypass", "bypassed", true), TestWf.Node<Gate>("finance"),
             Wf.Set("join", "ready", true)],
            [new("start", "decision"), new("start", "finance"), new("decision", "risk", "True"),
             new("decision", "bypass", "False"), new("risk", "join"), new("bypass", "join"), new("finance", "join")],
            ("join", Gateway.ParallelJoin)),
        ("bypassed", false));

    internal static NativeState State(EfStore.RootImage image) => Json.Read<NativeState>(image.State!);
    internal static bool IsJoin(Contract.JournalEntry entry) =>
        entry.Entry.Contains(":j:", StringComparison.Ordinal) && entry.Entry.Contains(":join:", StringComparison.Ordinal);
}
