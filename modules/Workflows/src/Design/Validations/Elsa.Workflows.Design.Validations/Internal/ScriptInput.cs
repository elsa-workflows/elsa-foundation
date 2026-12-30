using System.Text.Json;
using Elsa.Activities.Design.Core.Contracts;

namespace Elsa.Workflows.Design.Validations.Internal;

/// <summary>The input of a script activity that holds its script, as the activity's <c>elsa.outcomes</c> facet names it.</summary>
internal static class ScriptInput
{
    /// <summary>The reference key of that input, or null when the activity runs no script of its own.</summary>
    public static string? KeyOf(IActivityDefinitionVersion version)
    {
        var facet = version.DesignFacets.FirstOrDefault(item => item.Kind == "elsa.outcomes")?.Payload;
        return facet is { ValueKind: JsonValueKind.Object } payload &&
               payload.TryGetProperty("scriptInput", out var scriptInput) &&
               scriptInput.ValueKind == JsonValueKind.String &&
               scriptInput.GetString() is { Length: > 0 } key
            ? key
            : null;
    }
}
