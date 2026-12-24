using System.Text.Json;
using Elsa3.Models;

namespace Elsa3.Mapping.Conversion;

/// <summary>
/// The wrapped values of a definition that have a <c>memoryReference</c> and no <c>expression</c> (#6434). On an output that
/// is a capture. On an input Elsa 3 read nothing from it.
/// </summary>
internal sealed class Elsa3MemoryOnlyValues
{
    public static readonly Elsa3MemoryOnlyValues None = new();

    private readonly HashSet<string> _variableIds = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _uses = new(StringComparer.Ordinal);

    private Elsa3MemoryOnlyValues()
    {
    }

    public static Elsa3MemoryOnlyValues Collect(Elsa3WorkflowDefinition definition)
    {
        var values = new Elsa3MemoryOnlyValues();
        foreach (var variable in definition.Variables)
            if (!string.IsNullOrEmpty(variable.Id))
                values._variableIds.Add(variable.Id);
        if (definition.Root is not null)
            values.Visit(JsonSerializer.SerializeToElement(definition.Root, Elsa.Serialization.Core.JsonBaseline.Options));
        return values;
    }

    /// <summary>
    /// Whether an input that is only a reference to <paramref name="memoryId"/> is certainly unset: the id is a workflow
    /// variable's, or nothing else in the definition uses it, so no activity stores an output under it.
    /// </summary>
    public bool IsUnsetInput(string memoryId) => _variableIds.Contains(memoryId) || _uses.GetValueOrDefault(memoryId) <= 1;

    /// <summary>Whether <paramref name="value"/> is a wrapped value with a memory reference and no expression.</summary>
    public static bool TryRead(JsonElement value, out string memoryId)
    {
        memoryId = string.Empty;
        return !(value.ValueKind == JsonValueKind.Object && value.TryGetProperty("expression", out _)) && TryReadMemoryId(value, out memoryId);
    }

    private static bool TryReadMemoryId(JsonElement value, out string memoryId)
    {
        memoryId = string.Empty;
        if (value.ValueKind != JsonValueKind.Object || !value.TryGetProperty("memoryReference", out var reference) || reference.ValueKind != JsonValueKind.Object ||
            !reference.TryGetProperty("id", out var id) || id.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(id.GetString()))
            return false;

        memoryId = id.GetString()!;
        return true;
    }

    private void Visit(JsonElement element)
    {
        // An output may share its property, and so its expression, with an input of the same name.
        if (TryReadMemoryId(element, out var memoryId))
            _uses[memoryId] = _uses.GetValueOrDefault(memoryId) + 1;
        if (element.ValueKind == JsonValueKind.Object)
            foreach (var property in element.EnumerateObject())
                Visit(property.Value);
        else if (element.ValueKind == JsonValueKind.Array)
            foreach (var item in element.EnumerateArray())
                Visit(item);
    }
}
