using System.Text.Json.Nodes;
using Elsa.Activities.Scripting.Activities;

namespace Kernel.Native.Run;

internal sealed record PrototypeScriptResult(JsonNode? Value);

/// <summary>
/// A direct script node for the Native prototype harness: a program that sees its <see cref="Arguments"/> as <c>args</c>, and the workflow state its
/// node may use through <see cref="ActivityContext.StepState"/> (spec 1264), run in the turn by the
/// host's engine (<see cref="INativeScripts"/>). Its returned value is the result and never selects an outcome (spec 1208
/// FR-008). It selects only by returning <c>complete(result, outcomes)</c> (FR-007): every name, each <c>Done</c> or one of
/// <see cref="PossibleOutcomes"/>, is followed, as Elsa 3's <c>setOutcomes</c> fired each; <c>complete(result, [])</c>
/// follows none; and no selection is <c>Done</c> (FR-002), as Elsa 3 completed a script that called no <c>setOutcome</c>.
/// There is no <c>Unmatched</c> outcome (FR-009). A blank script returns null.
/// </summary>
internal sealed class PrototypeRunJavaScript : Activity<PrototypeScriptResult>
{
    /// <summary>The fault of an invalid selection (spec 1208 FR-007a, FR-007b, FR-016), as on the default runtime.</summary>
    public const string InvalidSelectionCode = RegisteredScriptInvocation.InvalidSelectionCode;

    /// <summary>The program: a string; null or blank returns null.</summary>
    [Input] public JsonNode? Script { get; set; }
    /// <summary>An object, or null for none.</summary>
    [Input] public JsonNode? Arguments { get; set; }
    /// <summary>A list of outcome names, strings or numbers, or null for the single Done.</summary>
    [Input] public JsonNode? PossibleOutcomes { get; set; }
    /// <summary>Whether the result has the designer's shape, <c>{ value }</c> (spec 1257). The mapper sets it for every published node.</summary>
    [Input] public bool DesignerResult { get; set; }

    protected override async ValueTask<Transition> ExecuteAsync(ActivityContext context)
    {
        var completed = await RegisteredScriptInvocation.RunAsync(Script, Arguments, PossibleOutcomes, context.Scripts,
            context.StepState, context.UndefinedAsNull, context.CancellationToken);
        return completed.Kind == TransitionKind.Complete && !DesignerResult
            ? completed with { Result = new JsonObject { ["Value"] = completed.Result?["value"]?.DeepClone() } }
            : completed;
    }
}
