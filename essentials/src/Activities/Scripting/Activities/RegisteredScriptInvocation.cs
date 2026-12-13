using System.Text.Json;
using System.Text.Json.Nodes;
using Elsa.Activities.Runtime.Core.Models;
using Kernel.Native;
using ActivityFault = Elsa.Activities.Runtime.Core.Models.ActivityFault;

namespace Elsa.Activities.Scripting.Activities;

/// <summary>Evaluates the typed script inputs with the engine and state selected for this invocation.</summary>
internal static class RegisteredScriptInvocation
{
    private const string InvalidSelectionCode = "VF-ACT-006";

    internal static async ValueTask<ActivityTransition<RunJavaScriptResult>> RunAsync(string? script, JsonElement arguments,
        ICollection<string>? possibleOutcomes, INativeScripts scripts, bool undefinedAsNull, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(script)) return ActivityTransition.Complete(new RunJavaScriptResult(null));
        if (arguments.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null or JsonValueKind.Object))
            return Fault("javascript.arguments.invalid", "RunJavaScript's arguments must be an object.");

        NativeScriptResult evaluation;
        try
        {
            var args = arguments.ValueKind == JsonValueKind.Object ? JsonNode.Parse(arguments.GetRawText())!.AsObject() : new JsonObject();
            evaluation = await scripts.EvaluateAsync(script, args, undefinedAsNull, cancellationToken);
        }
        // A cancelled turn is abandoned, whatever an engine throws for it.
        catch (Exception) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (NativeScriptCompletionException invalid) { return Fault(invalid.Code, invalid.Message); }
        catch (Exception error)
        {
            var message = error.GetType().Name + ": " + error.Message;
            return Fault("javascript.failed", message[..Math.Min(message.Length, 2048)]);
        }

        JsonElement? value = evaluation.Value is not null || evaluation.Returned ? JsonSerializer.SerializeToElement(evaluation.Value) : null;
        var result = new RunJavaScriptResult(value);
        if (evaluation.Selection == NativeScriptSelection.Unspecified) return ActivityTransition.Complete(result);
        if (evaluation.Selection == NativeScriptSelection.Empty) return ActivityTransition.Complete(result, OutcomeSelection.Empty);
        foreach (var selected in evaluation.Outcomes)
            if (!(selected == "Done" || possibleOutcomes?.Contains(selected) == true))
                return Fault(InvalidSelectionCode, $"The script selected outcome '{selected}', which is not Done or one of this node's possible outcomes.");
        if (evaluation.Outcomes.Count > 1 && evaluation.Outcomes.Contains("Done"))
            return Fault(InvalidSelectionCode, $"The script selected Done together with other outcomes ({string.Join(", ", evaluation.Outcomes)}); Done stands alone.");
        return ActivityTransition.Complete(result, OutcomeSelection.Named(evaluation.Outcomes));
    }

    private static ActivityTransition<RunJavaScriptResult> Fault(string code, string message) =>
        ActivityTransition.Fault<RunJavaScriptResult>(new ActivityFault(code, message));
}
