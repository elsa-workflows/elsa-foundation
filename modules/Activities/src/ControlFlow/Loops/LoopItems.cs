using System.Text.Json;

namespace Elsa.Activities.ControlFlow.Loops;

/// <summary>What the loops over a collection share: how they read it, and the two variables each pass gets.</summary>
internal static class LoopItems
{
    internal const string ItemVariableName = "currentItem";
    internal const string IndexVariableName = "currentIndex";
    internal const int MaxItems = 1_000;

    /// <summary>Reads the items, or faults the loop and returns null when there are too many.</summary>
    internal static JsonElement[]? Read(CompositeContext context, string inputKey, string activity)
    {
        var items = RegisteredLoop.Read<JsonElement[]>(context, inputKey, []);
        if (items.Length <= MaxItems) return items;
        context.Fault(new($"{activity.ToLowerInvariant()}.items.limit", $"{activity} accepts at most {MaxItems} items. It received {items.Length}."));
        return null;
    }

    internal static bool HidesIndex(CompositeContext context, string inputKey)
    {
        var expose = context.Input(inputKey);
        return expose is { ValueKind: JsonValueKind.False } ||
            expose is { ValueKind: JsonValueKind.String } text && bool.TryParse(text.GetString(), out var parsed) && !parsed;
    }

    internal static Dictionary<string, JsonElement> Variables(JsonElement item, int index, bool hidesIndex)
    {
        var variables = new Dictionary<string, JsonElement>(StringComparer.Ordinal) { [ItemVariableName] = item };
        if (!hidesIndex) variables.Add(IndexVariableName, JsonSerializer.SerializeToElement(index));
        return variables;
    }

    /// <summary>Whether <paramref name="child"/> is the pass for this item.</summary>
    internal static bool IsPass(ChildActivation child, string body, JsonElement item, int index, bool hidesIndex) =>
        child.Child == body && child.Tag == RegisteredLoop.Iteration(index) &&
        child.Variables.Count == (hidesIndex ? 1 : 2) &&
        child.Variables.TryGetValue(ItemVariableName, out var current) && JsonElement.DeepEquals(current, item) &&
        (hidesIndex || child.Variables.TryGetValue(IndexVariableName, out var position) &&
            position.ValueKind == JsonValueKind.Number && position.TryGetInt32(out var read) && read == index);
}
