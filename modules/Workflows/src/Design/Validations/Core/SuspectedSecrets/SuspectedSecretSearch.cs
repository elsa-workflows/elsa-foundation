using System.Text.Json;
using System.Text.RegularExpressions;
using static Elsa.Serialization.Core.LenientJson;

namespace Elsa.Workflows.Design.Validations.Core.SuspectedSecrets;

/// <summary>
/// Tells which kinds of secret an authored value appears to hold: a fixed value, a script or a template, with the JSON
/// inside it. It answers with <see cref="SuspectedSecretKinds"/> only, never with the value or a part of it. Secrets are
/// recognised by name and by format, so an empty answer does not prove that the value holds none.
/// </summary>
public static partial class SuspectedSecretSearch
{
    // The value of these expressions names something that is read at run time.
    private static readonly HashSet<string> ReferenceExpressions = new(
        ["Variable", "Input", "Output", "Secret", "Connection", "Default", "WorkflowRequest", "ActivityResult", "VariableMember", "InputMember", "WorkflowRequestMember", "ActivityResultMember"],
        StringComparer.OrdinalIgnoreCase);
    // A Liquid template is text with expressions in it.
    private static readonly HashSet<string> TextExpressions = new(["Literal", "Object", "Liquid"], StringComparer.OrdinalIgnoreCase);

    /// <summary>The kinds of secret in <paramref name="value"/>, in ordinal order.</summary>
    /// <param name="value">The authored value: any JSON, or the text of a script or template.</param>
    /// <param name="expressionType">The authored expression type, such as <c>JavaScript</c>; null for a fixed value.</param>
    /// <param name="name">What the value is called, such as the input's name: a password is recognised by it.</param>
    public static IReadOnlyCollection<string> Find(JsonElement value, string? expressionType, string? name)
    {
        var kinds = new SortedSet<string>(StringComparer.Ordinal);
        SearchExpression(value, expressionType, name, kinds);
        return kinds;
    }

    /// <summary>Whether a value with this name would be a credential, such as <c>password</c>, <c>X-Api-Key</c> or <c>accessToken</c>.</summary>
    public static bool IsCredentialName(string? name) => CredentialText.IsCredentialName(name);

    /// <summary>
    /// The members of a JSON object, each with the name that says what its value is. In
    /// <c>{ "name": "ApiKey", "value": "..." }</c>, a variable, an argument or a header, that is the sibling's text.
    /// </summary>
    public static IEnumerable<(string Member, string? Name, JsonElement Value)> NamedMembers(JsonElement value, string? name)
    {
        var named = Text(value, "name") ?? Text(value, "Name") ?? Text(value, "key") ?? Text(value, "Key") ?? name;
        return Members(value).Select(member => (member.Name, member.Name is "value" or "Value" or "defaultValue" ? named : member.Name, member.Value));
    }

    private static void SearchExpression(JsonElement value, string? type, string? name, SortedSet<string> kinds)
    {
        type ??= "Literal";
        if (ReferenceExpressions.Contains(type))
            Search(value, null, kinds);
        else if (!TextExpressions.Contains(type) && value.ValueKind == JsonValueKind.String)
            SearchScript(Text(value), name, kinds);
        else if (!TextExpressions.Contains(type) && Text(value, "source") is { } source)
        {
            SearchScript(source, name, kinds);
            if (Member(value, "parameters") is { } parameters)
                Search(parameters, null, kinds);
        }
        else
            Search(value, name, kinds);
    }

    private static void SearchScript(string script, string? name, SortedSet<string> kinds)
    {
        if (OnlyAValue().Match(script.Trim()) is { Success: true } returned)
            SearchText(returned.Groups["value"].Value, name, kinds);
        else
            kinds.UnionWith(CredentialText.FindInScript(script));
    }

    private static void Search(JsonElement value, string? name, SortedSet<string> kinds)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var (member, itemName, item) in NamedMembers(value, name))
                    if (member == "expression" && Member(item, "value") is { } authored)
                        SearchExpression(authored, Text(item, "type"), name, kinds);
                    else
                        Search(item, itemName, kinds);
                break;
            case JsonValueKind.Array:
                foreach (var item in value.EnumerateArray())
                    Search(item, name, kinds);
                break;
            case JsonValueKind.String:
                SearchText(Text(value), name, kinds);
                break;
            case JsonValueKind.Number when CredentialText.IsCredentialName(name):
                kinds.Add(SuspectedSecretKinds.NamedValue);
                break;
        }
    }

    private static void SearchText(string text, string? name, SortedSet<string> kinds)
    {
        if (Parse(text) is { } json)
        {
            Search(json, name, kinds);
            return;
        }

        if (CredentialText.IsCredentialName(name) && CredentialText.IsFixed(text))
            kinds.Add(SuspectedSecretKinds.NamedValue);
        kinds.UnionWith(CredentialText.FindInText(text));
    }

    /// <summary>The object, array or quoted text that <paramref name="text"/> writes as JSON, or null when it is plain text.</summary>
    private static JsonElement? Parse(string text)
    {
        if (text.AsSpan().TrimStart() is not ['{' or '[' or '"', ..])
            return null;
        try
        {
            return JsonElement.Parse(text);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    // A script such as "return 'text';", or a value typed as a script by mistake: without the space, quote, bracket or dot of code.
    [GeneratedRegex("""^(?:return\s+)?(?:(?<quote>["'`])(?<value>(?:(?!\k<quote>)[^\\]|\\.)*)\k<quote>|(?<value>[^\s"'`()\[\]{}.]+?))\s*;?$""", RegexOptions.Singleline)]
    private static partial Regex OnlyAValue();
}
