using Elsa3.Mapping.Conversion;
using Elsa3.Models;

namespace Elsa3.Mapping.ActivityMap.Rewrites;

/// <summary>
/// ExecuteWorkflow becomes a DispatchWorkflow that always waits (spec 1245 FR-008). Elsa 3 ran the child in process and
/// continued once it completed, or, with <c>WaitForCompletion</c> unset or false, as soon as it suspended; Elsa 4 runs the
/// child as a durable dispatch and waits for it to finish in every case. The rewrite emits <c>WaitForCompletion</c>
/// literal <c>true</c> and raises <c>ELS3-BEHAVIOUR-EXECUTE-WORKFLOW-DURABLE</c> once, adding that Elsa 4 also waits for a
/// child that suspends unless the Elsa 3 value was literal true (Elsa 3 ran an unset value as false).
/// </summary>
internal sealed class Elsa3ExecuteWorkflowAsDispatchRewrite : IElsa3NodeRewrite
{
    private const string WaitForCompletion = "WaitForCompletion";

    internal const string SuspendedChildSentence =
        " Wait for completion was not on here, so Elsa 3 went on at once when the child paused (on a Delay or an Event, for example); Elsa 4 waits until the child has finished.";

    /// <summary>The same for a wait given by an expression, whose value the conversion cannot see.</summary>
    internal const string ComputedWaitSentence =
        " An expression gives Wait for completion here. Whenever it gave false, Elsa 3 went on at once when the child paused (on a Delay or an Event, for example); Elsa 4 waits until the child has finished, whatever the expression gives.";

    public Elsa3NodeRewriteKind Kind => Elsa3NodeRewriteKind.ExecuteWorkflowAsDispatch;

    public ValueTask ApplyAsync(Elsa3RewriteContext context, CancellationToken cancellationToken)
    {
        var waited = context.TryGetProperty(WaitForCompletion, out _, out var value) &&
                     value.ValueKind != System.Text.Json.JsonValueKind.Null &&
                     !Elsa3TypedValues.IsNullLiteral(value) &&
                     Elsa3TypedValues.TryGetLiteral(value, out var literal) &&
                     bool.TryParse(literal, out var parsed) && parsed;

        // An expression or a captured value: the conversion cannot say whether Elsa 3 waited.
        var computed = context.TryGetProperty(WaitForCompletion, out _, out var given) &&
                       Elsa3TypedValues.IsBound(given) && !Elsa3TypedValues.TryGetLiteral(given, out _);

        var type = context.Node.Resolved?.FindInput(WaitForCompletion)?.Type.Alias ?? "Boolean";
        context.SetProperty(WaitForCompletion, Elsa3TypedValues.CreateLiteral(type, "true"));
        context.Warning(
            Elsa3ActivityDiagnosticCodes.ExecuteWorkflowDurable,
            Elsa3ActivityNormalizer.ExecuteWorkflowDurableMessage +
            (waited ? string.Empty : computed ? ComputedWaitSentence : SuspendedChildSentence),
            Elsa3ActivityNormalizer.ExecuteWorkflowDurableGuidance,
            null);
        return ValueTask.CompletedTask;
    }
}
