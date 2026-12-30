using System.Text.Json;
using System.Text.RegularExpressions;
using Elsa3.Migration.Tooling.Report;

namespace Elsa3.Migration.Tooling.SuspectedSecrets;

/// <summary>
/// Finds the fields of an Elsa 3 definition that appear to hold a secret: activity inputs, variables, default values,
/// descriptions and metadata, in fixed values and in scripts. It reads the export's JSON rather than the import's model,
/// so it also searches a definition the import cannot read and members the import ignores. What it returns names
/// the place and the kind only; how a secret is recognised is <see cref="CredentialText"/>'s to decide.
/// </summary>
internal static partial class SuspectedSecretScanner
{
    // The value of these expressions names something that is read at run time; an Elsa 3 secret is one of them.
    private static readonly HashSet<string> ReferenceExpressions = new(["Variable", "Input", "Output", "Secret"], StringComparer.OrdinalIgnoreCase);
    // A Liquid template is text with expressions in it.
    private static readonly HashSet<string> TextExpressions = new(["Literal", "Object", "Liquid"], StringComparer.OrdinalIgnoreCase);

    public static IReadOnlyList<ReportSuspectedSecret> Scan(JsonElement definition)
    {
        var secrets = new List<ReportSuspectedSecret>();
        var fields = new Queue<Field>();
        foreach (var (name, value) in Members(definition))
        {
            var path = "$" + Elsa3NodePaths.Member(name);
            if (name == "root")
                AddActivity(value, path);
            else if (value.ValueKind == JsonValueKind.Array)
                foreach (var (index, item) in value.EnumerateArray().Index())
                    fields.Enqueue(new(null, Text(item, "name") ?? name, $"{path}[{index}]", item));
            else
                fields.Enqueue(new(null, name, path, value));
        }

        var definitionId = Text(definition, "definitionId")!;
        var definitionName = Text(definition, "name");
        var sourceVersionId = Text(definition, "id")!;
        int? version = Member(definition, "version") is { ValueKind: JsonValueKind.Number } json && json.TryGetInt32(out var number) ? number : null;

        while (fields.TryDequeue(out var field))
        {
            var kinds = new SortedSet<string>(StringComparer.Ordinal);
            Search(field.Value, field.Name, field.Path, kinds);
            secrets.AddRange(kinds.Select(kind => new ReportSuspectedSecret(
                definitionId,
                definitionName,
                version,
                sourceVersionId,
                field.Activity?.Type,
                field.Activity?.NodeId,
                field.Name,
                field.Path,
                kind)));
        }

        return secrets;

        void AddActivity(JsonElement json, string path)
        {
            if (json.ValueKind != JsonValueKind.Object)
                return;
            var activity = new Activity(Text(json, "type"), Text(json, "nodeId") ?? Text(json, "id"));
            foreach (var (name, value) in Members(json))
            {
                if (name == "activities" && value.ValueKind == JsonValueKind.Array)
                    foreach (var (index, child) in value.EnumerateArray().Index())
                        AddActivity(child, $"{path}.activities[{index}]");
                else
                    fields.Enqueue(new(activity, name, path + Elsa3NodePaths.Member(name), value));
            }
        }

        // The path is null inside authored content, where an object is data and never an activity.
        void Search(JsonElement value, string? name, string? path, SortedSet<string> kinds)
        {
            switch (value.ValueKind)
            {
                case JsonValueKind.Object when path is not null && IsActivity(value):
                    AddActivity(value, path);
                    break;
                case JsonValueKind.Object when Member(value, "expression") is { ValueKind: JsonValueKind.Object } expression:
                    SearchExpression(expression, name, kinds);
                    break;
                case JsonValueKind.Object:
                    // { "name": "ApiKey", "value": "..." }: a variable, an argument or a header is named by its sibling.
                    var named = Text(value, "name") ?? Text(value, "Name") ?? Text(value, "key") ?? Text(value, "Key") ?? name;
                    foreach (var (member, item) in Members(value))
                        Search(item, member is "value" or "Value" or "defaultValue" ? named : member, path is null ? null : path + Elsa3NodePaths.Member(member), kinds);
                    break;
                case JsonValueKind.Array:
                    foreach (var (index, item) in value.EnumerateArray().Index())
                        Search(item, name, path is null ? null : $"{path}[{index}]", kinds);
                    break;
                case JsonValueKind.String:
                    SearchText(Text(value), name, kinds);
                    break;
                case JsonValueKind.Number when CredentialText.IsCredentialName(name):
                    kinds.Add(SuspectedSecretKinds.NamedValue);
                    break;
            }
        }

        void SearchExpression(JsonElement expression, string? name, SortedSet<string> kinds)
        {
            if (Member(expression, "value") is not { } value)
                return;
            var type = Text(expression, "type") ?? "Literal";
            var isReference = ReferenceExpressions.Contains(type);
            if (isReference)
                name = null;
            if (value.ValueKind != JsonValueKind.String || isReference || TextExpressions.Contains(type))
                Search(value, name, null, kinds);
            else if (OnlyAValue().Match(Text(value).Trim()) is { Success: true } returned)
                SearchText(returned.Groups["value"].Value, name, kinds);
            else
                kinds.UnionWith(CredentialText.FindInScript(Text(value)));
        }

        void SearchText(string text, string? name, SortedSet<string> kinds)
        {
            if (Parse(text) is { } json)
            {
                Search(json, name, null, kinds);
                return;
            }

            if (CredentialText.IsCredentialName(name) && CredentialText.IsFixed(text))
                kinds.Add(SuspectedSecretKinds.NamedValue);
            kinds.UnionWith(CredentialText.FindInText(text));
        }
    }

    private static bool IsActivity(JsonElement value) =>
        Text(value, "type") is not null && Text(value, "id") is not null && Member(value, "version") is { ValueKind: JsonValueKind.Number };

    private static string? Text(JsonElement value, string member) => Member(value, member) is { ValueKind: JsonValueKind.String } text ? Text(text) : null;

    private static JsonElement? Member(JsonElement value, string name)
    {
        foreach (var member in Members(value))
            if (member.Name == name)
                return member.Value;
        return null;
    }

    private static IEnumerable<(string Name, JsonElement Value)> Members(JsonElement value) =>
        value.ValueKind == JsonValueKind.Object ? value.EnumerateObject().Select(member => (Readable(() => member.Name), member.Value)) : [];

    private static string Text(JsonElement value) => Readable(() => value.GetString()!);

    // Valid JSON can write half of a surrogate pair, which is no text. The import reports that; the rest is still searched.
    private static string Readable(Func<string> read)
    {
        try
        {
            return read();
        }
        catch (InvalidOperationException)
        {
            return string.Empty;
        }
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

    // A script such as "return 'text';", or a bare word: a value typed as a script by mistake.
    [GeneratedRegex("""^(?:return\s+)?(?:(?<quote>["'`])(?<value>(?:(?!\k<quote>)[^\\]|\\.)*)\k<quote>|(?<value>\w+))\s*;?$""", RegexOptions.Singleline)]
    private static partial Regex OnlyAValue();

    private sealed record Activity(string? Type, string? NodeId);

    private sealed record Field(Activity? Activity, string Name, string Path, JsonElement Value);
}
