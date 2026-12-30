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
    private static readonly HashSet<string> FixedExpressions = new(["Literal", "Object"], StringComparer.OrdinalIgnoreCase);

    public static IReadOnlyList<ReportSuspectedSecret> Scan(JsonElement definition)
    {
        var secrets = new List<ReportSuspectedSecret>();
        var fields = new Queue<Field>();
        foreach (var member in definition.EnumerateObject())
        {
            var path = "/" + member.Name;
            if (member.Name == "root")
                AddActivity(member.Value, path);
            else if (member.Value.ValueKind == JsonValueKind.Array)
                foreach (var (index, item) in member.Value.EnumerateArray().Index())
                    fields.Enqueue(new(null, Text(item, "name") ?? member.Name, $"{path}/{index}", item));
            else
                fields.Enqueue(new(null, member.Name, path, member.Value));
        }

        while (fields.TryDequeue(out var field))
        {
            var kinds = new SortedSet<string>(StringComparer.Ordinal);
            Search(field.Value, field.Name, field.Path, kinds);
            secrets.AddRange(kinds.Select(kind => new ReportSuspectedSecret(
                Text(definition, "definitionId")!,
                Text(definition, "name"),
                definition.TryGetProperty("version", out var version) && version.TryGetInt32(out var number) ? number : null,
                Text(definition, "id")!,
                field.Activity?.Type,
                field.Activity?.NodeId,
                field.Name,
                Elsa3NodePaths.JsonPath(field.Path),
                kind)));
        }

        return secrets;

        void AddActivity(JsonElement json, string path)
        {
            if (json.ValueKind != JsonValueKind.Object)
                return;
            var activity = new Activity(Text(json, "type"), Text(json, "nodeId") ?? Text(json, "id"));
            foreach (var member in json.EnumerateObject())
            {
                if (member is { Name: "activities", Value.ValueKind: JsonValueKind.Array })
                    foreach (var (index, child) in member.Value.EnumerateArray().Index())
                        AddActivity(child, $"{path}/activities/{index}");
                else
                    fields.Enqueue(new(activity, member.Name, $"{path}/{member.Name}", member.Value));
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
                case JsonValueKind.Object when value.TryGetProperty("expression", out var expression) && expression.ValueKind == JsonValueKind.Object:
                    SearchExpression(expression, name, kinds);
                    break;
                case JsonValueKind.Object:
                    // { "name": "ApiKey", "value": "..." }: a variable, an argument or a header is named by its sibling.
                    var named = Text(value, "name") ?? Text(value, "key") ?? name;
                    foreach (var member in value.EnumerateObject())
                        Search(member.Value, member.Name is "value" or "defaultValue" ? named : member.Name, path is null ? null : $"{path}/{member.Name}", kinds);
                    break;
                case JsonValueKind.Array:
                    foreach (var (index, item) in value.EnumerateArray().Index())
                        Search(item, name, path is null ? null : $"{path}/{index}", kinds);
                    break;
                case JsonValueKind.String:
                    SearchFixedText(value.GetString()!, name, kinds);
                    break;
                case JsonValueKind.Number when CredentialText.IsCredentialName(name):
                    kinds.Add(SuspectedSecretKinds.NamedValue);
                    break;
            }
        }

        void SearchExpression(JsonElement expression, string? name, SortedSet<string> kinds)
        {
            if (!expression.TryGetProperty("value", out var value))
                return;
            var type = Text(expression, "type") ?? "Literal";
            if (ReferenceExpressions.Contains(type))
                name = null;
            if (value.ValueKind != JsonValueKind.String)
                Search(value, name, null, kinds);
            else if (FixedExpressions.Contains(type) || ReferenceExpressions.Contains(type))
                SearchFixedText(value.GetString()!, name, kinds);
            else if (OnlyAString().Match(value.GetString()!) is { Success: true } returned)
                SearchFixedText(returned.Groups["value"].Value, name, kinds);
            else
                kinds.UnionWith(CredentialText.Find(value.GetString()!));
        }

        void SearchFixedText(string text, string? name, SortedSet<string> kinds)
        {
            if (Parse(text) is { } json)
            {
                Search(json, name, null, kinds);
                return;
            }

            if (CredentialText.IsCredentialName(name) && CredentialText.IsFixed(text))
                kinds.Add(SuspectedSecretKinds.NamedValue);
            kinds.UnionWith(CredentialText.Find(text));
        }
    }

    private static bool IsActivity(JsonElement value) =>
        Text(value, "type") is not null && Text(value, "id") is not null && value.TryGetProperty("version", out var version) && version.ValueKind == JsonValueKind.Number;

    private static string? Text(JsonElement value, string member) =>
        value.ValueKind == JsonValueKind.Object && value.TryGetProperty(member, out var text) && text.ValueKind == JsonValueKind.String ? text.GetString() : null;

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

    // A script such as "return 'text';".
    [GeneratedRegex("""^\s*(?:return\s+)?(?<quote>["'`])(?<value>(?:(?!\k<quote>)[^\\]|\\.)*)\k<quote>\s*;?\s*$""", RegexOptions.Singleline)]
    private static partial Regex OnlyAString();

    private sealed record Activity(string? Type, string? NodeId);

    private sealed record Field(Activity? Activity, string Name, string Path, JsonElement Value);
}
