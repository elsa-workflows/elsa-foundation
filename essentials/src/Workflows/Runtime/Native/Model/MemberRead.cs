using System.Text.Json;
using System.Text.Json.Nodes;

namespace Kernel.Native;

/// <summary>
/// The member an author picked out of a source value, by a dotted path of exact names (spec 1215, binding contract
/// section 4). The binding's own path finds the source; this says what must be in it.
/// </summary>
/// <param name="Path">The picked names, outermost first.</param>
/// <param name="AbsentAsNull">Whether the input that reads it is optional and accepts null, so a missing member reads as null.</param>
public sealed record MemberRead(string Path, bool AbsentAsNull = false)
{
    /// <summary>An object on the path has no member of the picked name, and the input needs a value.</summary>
    public const string AbsentCode = "VF-SEL-001";

    /// <summary>A name was looked up in a list, text, number or Boolean, which has no members.</summary>
    public const string NotAnObjectCode = "VF-SEL-003";

    /// <summary>
    /// The member of <paramref name="source"/>, or the source itself when none is picked. A null source, or a null on the
    /// way, reads as null: whether the input accepts that is its own contract's. A message names members, never values.
    /// </summary>
    internal static JsonNode? Of(JsonNode? source, MemberRead? member, Binding from)
    {
        if (member is null) return source;
        var names = member.Path.Split('.');
        for (var index = 0; index < names.Length; index++)
        {
            if (source is null || source.GetValueKind() == JsonValueKind.Null) return null;
            if (source is not JsonObject parent)
                throw Failed(NotAnObjectCode, member, from, $"{(index == 0 ? "it" : $"'{names[index - 1]}'")} is {Kind(source)}, which has no fields");
            if (parent.TryGetPropertyValue(names[index], out source)) continue;
            if (member.AbsentAsNull) return null;
            throw Failed(AbsentCode, member, from, $"there is no field '{names[index]}'{(index == 0 ? "" : $" in '{names[index - 1]}'")}");
        }
        return source;
    }

    private static NativeExpressionException Failed(string code, MemberRead member, Binding from, string reason) =>
        new($"{code}: The field '{member.Path}' of {Source(from)} cannot be read: {reason}. Field names are case-sensitive.") { Code = code };

    private static string Source(Binding from) => from switch
    {
        VariableBinding { Name: "input", Path: { } input } => $"workflow input '{input}'",
        VariableBinding variable => $"variable '{variable.Name}'",
        ResultBinding { Path: { Length: > 0 } path } result => $"'{path}' in the result of '{result.Node}'",
        ResultBinding result => $"the result of '{result.Node}'",
        _ => "its source",
    };

    private static string Kind(JsonNode value) => value.GetValueKind() switch
    {
        JsonValueKind.Array => "a list",
        JsonValueKind.String => "a string",
        JsonValueKind.Number => "a number",
        JsonValueKind.True or JsonValueKind.False => "a Boolean",
        _ => "a plain value",
    };
}
