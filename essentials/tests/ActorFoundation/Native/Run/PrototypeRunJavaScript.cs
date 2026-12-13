using System.Text.Json;
using System.Text.Json.Nodes;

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
    public const string InvalidSelectionCode = "VF-ACT-006";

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
        var completed = await RunScriptAsync(context);
        return completed.Kind == TransitionKind.Complete && !DesignerResult
            ? completed with { Result = new JsonObject { ["Value"] = completed.Result?["value"]?.DeepClone() } }
            : completed;
    }

    // The prototype supplies its own Native activity and only the Native script port. The shipped registration has
    // a separate typed binder and runs through the Workbench path.
    private async ValueTask<Transition> RunScriptAsync(ActivityContext context)
    {
        string? script = null;
        if (Script is not null && !(Script is JsonValue text && text.GetValueKind() == JsonValueKind.String && text.TryGetValue(out script)))
            return Fault("javascript.script.invalid", "RunJavaScript's script must be a string.");
        if (PossibleOutcomes is not (null or JsonArray) || PossibleOutcomes is JsonArray names && names.Any(name => Name(name) is null))
            return Fault("javascript.outcomes.invalid", "RunJavaScript's possible outcomes must be a list of strings or numbers.");

        var evaluation = new NativeScriptResult(null);
        if (!string.IsNullOrWhiteSpace(script))
        {
            // A blank script reads no arguments.
            if (Arguments is not (null or JsonObject))
                return Fault("javascript.arguments.invalid", "RunJavaScript's arguments must be an object.");
            if (context.Scripts is not { } scripts)
                return Fault("javascript.unavailable", "The host composes no script engine for RunJavaScript.");
            try
            {
                evaluation = await scripts.EvaluateAsync(script, (JsonObject?)Arguments ?? [], context.UndefinedAsNull,
                    context.StepState, context.CancellationToken);
            }
            catch (Exception) when (context.CancellationToken.IsCancellationRequested) { throw; }
            catch (NativeScriptCompletionException invalid) { return Fault(invalid.Code, invalid.Message); }
            catch (Exception error)
            {
                var message = error.GetType().Name + ": " + error.Message;
                return Fault("javascript.failed", message[..Math.Min(message.Length, 2048)]);
            }
        }

        // An explicit null carries the value member. An undefined return omits it.
        JsonObject result = evaluation.Value is null && !evaluation.Returned
            ? []
            : new JsonObject { ["value"] = evaluation.Value?.DeepClone() };
        if (evaluation.Selection == NativeScriptSelection.Unspecified) return new(TransitionKind.Complete, result);
        if (evaluation.Selection == NativeScriptSelection.Empty) return Transition.Selecting(result, []);

        foreach (var selected in evaluation.Outcomes)
            if (!(selected == "Done" || PossibleOutcomes is JsonArray declared && declared.Any(name => Name(name) == selected)))
                return Fault(InvalidSelectionCode, $"The script selected outcome '{selected}', which is not Done or one of this node's possible outcomes.");
        if (evaluation.Outcomes.Count > 1 && evaluation.Outcomes.Contains("Done"))
            return Fault(InvalidSelectionCode, $"The script selected Done together with other outcomes ({string.Join(", ", evaluation.Outcomes)}); Done stands alone.");
        return Transition.Selecting(result, evaluation.Outcomes);
    }

    private static string? Name(JsonNode? node) => node is JsonValue value
        ? value.GetValueKind() switch
        {
            JsonValueKind.String => value.GetValue<string>(),
            JsonValueKind.Number => value.ToJsonString(),
            _ => null
        }
        : null;

    private static Transition Fault(string code, string message) =>
        new(TransitionKind.Fault, Fault: new ActivityFault(code, message));
}
