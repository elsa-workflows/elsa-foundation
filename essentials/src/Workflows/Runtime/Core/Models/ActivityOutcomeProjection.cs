using System.Text.Json;
using Elsa.Workflows.Runtime.Core.Constants;

namespace Elsa.Workflows.Runtime.Core.Models;

/// <summary>Derives outcome keys from the exact authored material shared by publication and later admission.</summary>
public static class ActivityOutcomeProjection
{
    /// <summary>Returns the outcome keys declared by an executable node's structure.</summary>
    public static IEnumerable<string> ForStructure(ExecutableActivityStructure? structure)
    {
        if (structure is { Kind: "elsa.switch.structure" } && structure.Payload.TryGetProperty("cases", out var cases))
            foreach (var item in cases.EnumerateArray())
                if (item.TryGetProperty("match", out var match) && match.GetString() is { } value)
                    // A case with a blank label has no name to select, so its Switch completes as Done.
                    yield return string.IsNullOrWhiteSpace(value) ? ActivityOutcomes.Done : value;

        if (structure is { Kind: "elsa.bpmn.structure" } && structure.Payload.TryGetProperty("isTransaction", out var transaction) &&
            transaction.ValueKind == JsonValueKind.True)
            yield return "Cancelled";
    }

    /// <summary>Adds the outcome keys declared by an executable node's literal collection input.</summary>
    public static void AddLiteralOutcomes(HashSet<string> outcomes, IReadOnlyDictionary<string, RuntimeInputBinding>? bindings,
        string? inputKey, string? unmatchedOutcome, bool selectsOnEveryCompletion)
    {
        if (inputKey is null || bindings is null || !bindings.TryGetValue(inputKey, out var binding))
            return;
        if (binding.Source == RuntimeInputBindingSource.Literal && binding.Literal?.Presence is ValuePresence.Absent or ValuePresence.ExplicitNull)
            return;
        if (binding.LiteralValue is not { ValueKind: JsonValueKind.Array } array)
            throw new ArgumentException($"Outcome input '{inputKey}' requires an authored literal collection.");

        var added = false;
        foreach (var item in array.EnumerateArray())
        {
            var name = item.ValueKind switch
            {
                JsonValueKind.String => item.GetString(),
                JsonValueKind.Number => item.GetRawText(),
                _ => null
            };
            if (!string.IsNullOrWhiteSpace(name) && outcomes.Add(name))
                added = true;
        }
        if (!added)
            return;

        if (unmatchedOutcome is not null)
            outcomes.Add(unmatchedOutcome);
        if (selectsOnEveryCompletion)
            outcomes.Remove("Done");
        else
            outcomes.Add("Done");
    }
}
