using System.Text.Json.Nodes;
using Kernel.Native;

namespace Elsa.Activities.Scripting.Activities;

/// <summary>Evaluates the pinned script inputs with the engine and state already selected for this activation.</summary>
internal static class RegisteredScriptInvocation
{
    internal const string InvalidSelectionCode = "VF-ACT-006";

    internal static async ValueTask<Transition> RunAsync(JsonNode? scriptInput, JsonNode? arguments, JsonNode? possibleOutcomes,
        INativeScripts? scripts, INativeStepState? stepState, bool undefinedAsNull, CancellationToken cancellationToken)
    {
        string? script = null;
        if (scriptInput is not null && !(scriptInput is JsonValue text && text.GetValueKind() == System.Text.Json.JsonValueKind.String && text.TryGetValue(out script)))
            return Fault("javascript.script.invalid", "RunJavaScript's script must be a string.");
        if (possibleOutcomes is not (null or JsonArray) || possibleOutcomes is JsonArray names && names.Any(n => Name(n) is null))
            return Fault("javascript.outcomes.invalid", "RunJavaScript's possible outcomes must be a list of strings or numbers.");
        var evaluation = new NativeScriptResult(null);
        if (!string.IsNullOrWhiteSpace(script))
        {
            // As on the old core, the arguments matter only to a program that runs.
            if (arguments is not (null or JsonObject))
                return Fault("javascript.arguments.invalid", "RunJavaScript's arguments must be an object.");
            if (scripts is null) return Fault("javascript.unavailable", "The host composes no script engine for RunJavaScript.");
            try { evaluation = await scripts.EvaluateAsync(script, (JsonObject?)arguments ?? [], undefinedAsNull, stepState, cancellationToken); }
            // A cancelled turn is abandoned, whatever an engine throws for it (an engine's own cancellation need not be an OperationCanceledException).
            catch (Exception) when (cancellationToken.IsCancellationRequested) { throw; }
            catch (NativeScriptCompletionException invalid) { return Fault(invalid.Code, invalid.Message); }
            catch (Exception error)
            {
                var message = error.GetType().Name + ": " + error.Message;
                return Fault("javascript.failed", message[..Math.Min(message.Length, 2048)]);
            }
        }
        // An explicit null is a result; an undefined return does not carry the value member.
        JsonObject result = evaluation.Value is null && !evaluation.Returned ? [] :
            new JsonObject { ["value"] = evaluation.Value?.DeepClone() };
        switch (evaluation.Selection)
        {
            case NativeScriptSelection.Unspecified:
                return new(TransitionKind.Complete, result);
            case NativeScriptSelection.Empty:
                // An explicitly empty selection completes and follows no connection (spec 1208 FR-007).
                return Transition.Selecting(result, []);
            default:
                // The node's outcome set is Done plus its possible outcomes (spec 1208 FR-012); a name outside it faults
                // (FR-016), and so does Done beside another name, as on the default runtime. Every name selected is
                // followed, as Elsa 3's setOutcomes fired every one.
                foreach (var selected in evaluation.Outcomes)
                    if (!(selected == "Done" || possibleOutcomes is JsonArray declared && declared.Any(o => Name(o) == selected)))
                        return Fault(InvalidSelectionCode, $"The script selected outcome '{selected}', which is not Done or one of this node's possible outcomes.");
                if (evaluation.Outcomes.Count > 1 && evaluation.Outcomes.Contains("Done"))
                    return Fault(InvalidSelectionCode, $"The script selected Done together with other outcomes ({string.Join(", ", evaluation.Outcomes)}); Done stands alone.");
                return Transition.Selecting(result, evaluation.Outcomes);
        }
    }

    // A possible outcome is named by a string, or by a number's JSON text, as the old core reads it.
    private static string? Name(JsonNode? node) => node is JsonValue v
        ? v.GetValueKind() switch
        {
            System.Text.Json.JsonValueKind.String => v.GetValue<string>(),
            System.Text.Json.JsonValueKind.Number => v.ToJsonString(),
            _ => null,
        }
        : null;

    private static Transition Fault(string code, string message) => new(TransitionKind.Fault, Fault: new Kernel.Native.ActivityFault(code, message));
}
