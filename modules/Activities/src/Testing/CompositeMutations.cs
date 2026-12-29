using System.Text.Json;

namespace Elsa.Activities.Testing;

/// <summary>Deliberate faults used to verify that a composite conformance test can detect broken behavior.</summary>
public static class CompositeMutations
{
    /// <summary>Bypasses a module's join guard and reports each completion without ending the activation.</summary>
    public static CompositeContext RepeatJoin(CompositeContext context, Action reportCompletion) =>
        new RepeatedJoinContext(context, reportCompletion);

    /// <summary>Applies graph mutations in a conformance run without changing the registered composite contract.</summary>
    public static CompositeContext MutateFlowchart(CompositeContext context, int graphFlaws, bool turnLocalJoinOrdinal) =>
        new FlowchartMutationContext(context, graphFlaws, turnLocalJoinOrdinal);

    private sealed class RepeatedJoinContext(CompositeContext context, Action reportCompletion)
        : CompositeContextDecorator(context), ICompositeCompletionMutation
    {
        bool ICompositeCompletionMutation.AllowsRepeatedCompletion => true;
        void ICompositeCompletionMutation.ReportCompletionWithoutEndingActivation() => reportCompletion();
    }

    private sealed class FlowchartMutationContext(CompositeContext context, int graphFlaws, bool turnLocalJoinOrdinal)
        : CompositeContextDecorator(context), IFlowchartMutation
    {
        int IFlowchartMutation.GraphFlaws => graphFlaws;
        bool IFlowchartMutation.TurnLocalJoinOrdinal => turnLocalJoinOrdinal;
    }

    private abstract class CompositeContextDecorator(CompositeContext context) : CompositeContext
    {
        public override string ActivityId => context.ActivityId;
        public override string ActivationId => context.ActivationId;
        public override IReadOnlyList<ChildActivation> Running => context.Running;
        public override string? StartAt => context.StartAt;
        public override IReadOnlyList<string> Children(string slot) => context.Children(slot);
        public override T? Structure<T>() where T : default => context.Structure<T>();
        public override JsonElement? Input(string key) => context.Input(key);
        public override T? GetState<T>() where T : default => context.GetState<T>();
        public override void SetState<T>(T state) => context.SetState(state);
        public override void Schedule(string child, string? tag = null, IReadOnlyDictionary<string, JsonElement>? variables = null) =>
            context.Schedule(child, tag, variables);
        public override void Cancel(string activation) => context.Cancel(activation);
        public override void Complete(string outcome = "Done", JsonElement? result = null) => context.Complete(outcome, result);
        public override void CompleteWithOutcomes(IReadOnlyList<string> outcomes, JsonElement? result = null) =>
            context.CompleteWithOutcomes(outcomes, result);
        public override bool CompleteIfDescendantFaulted() => context.CompleteIfDescendantFaulted();
        public override void Fault(ActivityFault fault) => context.Fault(fault);
        public override void PropagateChildFault(ChildFaulted child) => context.PropagateChildFault(child);
        public override void Record(JsonElement entry) => context.Record(entry);
    }
}
