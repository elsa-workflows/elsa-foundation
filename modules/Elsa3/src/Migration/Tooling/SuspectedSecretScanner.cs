using System.Text.Json;
using Elsa.Workflows.Design.Validations.Core.SuspectedSecrets;
using Elsa3.Migration.Tooling.Report;
using static Elsa.Serialization.Core.LenientJson;

namespace Elsa3.Migration.Tooling;

/// <summary>
/// Finds the fields of an Elsa 3 definition that appear to hold a secret: activity inputs, variables, default values,
/// descriptions and metadata, in fixed values and in scripts. It reads the export's JSON rather than the import's model,
/// so it also searches a definition the import cannot read and members the import ignores. What it returns names
/// the place and the kind only; how a secret is recognised is <see cref="SuspectedSecretSearch"/>'s to decide.
/// </summary>
internal static class SuspectedSecretScanner
{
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

        void Search(JsonElement value, string? name, string path, SortedSet<string> kinds)
        {
            switch (value.ValueKind)
            {
                case JsonValueKind.Object when IsActivity(value):
                    AddActivity(value, path);
                    break;
                case JsonValueKind.Object when Member(value, "expression") is not { ValueKind: JsonValueKind.Object }:
                    foreach (var (member, itemName, item) in SuspectedSecretSearch.NamedMembers(value, name))
                        Search(item, itemName, path + Elsa3NodePaths.Member(member), kinds);
                    break;
                case JsonValueKind.Array:
                    foreach (var (index, item) in value.EnumerateArray().Index())
                        Search(item, name, $"{path}[{index}]", kinds);
                    break;
                default:
                    kinds.UnionWith(SuspectedSecretSearch.Find(value, expressionType: null, name));
                    break;
            }
        }
    }

    private static bool IsActivity(JsonElement value) =>
        Text(value, "type") is not null && Text(value, "id") is not null && Member(value, "version") is { ValueKind: JsonValueKind.Number };

    private sealed record Activity(string? Type, string? NodeId);

    private sealed record Field(Activity? Activity, string Name, string Path, JsonElement Value);
}
