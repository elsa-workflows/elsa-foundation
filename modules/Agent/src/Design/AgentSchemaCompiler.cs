using System.Text.Json;
using System.Text.Json.Nodes;
using Elsa.Activities.Design.Core.Models;
using Elsa.Agent.JsonSchema;
using Elsa.Primitives.Models;
using Elsa.Serialization.Core;

namespace Elsa.Agent.Design;

internal sealed class AgentSchemaCompiler(AgentSchemaValidator validator)
{
    private readonly AgentConstraints _constraints = new(validator);

    public AgentSchemaCompilation Compile(ActivityContract contract, AgentManifest manifest)
    {
        var problems = new List<AgentSchemaProblem>();
        var inputs = Build(contract.Inputs.Select(x => new Member(x.ReferenceKey, x.Name, x.Type, x.IsRequired, x.IsNullable)),
            manifest.InputConstraints ?? new Dictionary<string, JsonElement>(), "/inputConstraints", problems);
        var result = Build(contract.Outputs.Select(x => new Member(x.ReferenceKey, x.Name, x.Type, x.IsRequired, x.IsNullable)),
            manifest.ResultConstraints ?? new Dictionary<string, JsonElement>(), "/resultConstraints", problems);
        return new(inputs, result, problems);
    }

    private PreparedAgentSchema? Build(IEnumerable<Member> members,
        IReadOnlyDictionary<string, JsonElement> constraints, string path, List<AgentSchemaProblem> problems)
    {
        var fields = members.ToArray();
        var keys = fields.Select(x => x.Key).ToHashSet(StringComparer.Ordinal);
        foreach (var key in constraints.Keys.Where(x => !keys.Contains(x)))
            problems.Add(new(AgentJsonPath.Append(path, key), "agent.schema.unknown-member", "A constraint must identify an existing public member key."));
        if (fields.Any(x => string.IsNullOrWhiteSpace(x.Key) || string.IsNullOrWhiteSpace(x.Name)) ||
            fields.Select(x => x.Key).Distinct(StringComparer.Ordinal).Count() != fields.Length ||
            fields.Select(x => x.Name).Distinct(StringComparer.Ordinal).Count() != fields.Length)
        {
            problems.Add(new(path, "agent.schema.member", "Public member keys and JSON names must be nonempty and unique."));
            return null;
        }
        if (path == "/resultConstraints" && fields.Any(member =>
        {
            var segments = member.Name.Split('.', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            return member.Name == "$" || segments.Length == 0 || fields.Any(other => other.Key != member.Key && StringComparer.OrdinalIgnoreCase.Equals(other.Name, segments[0]));
        }))
        {
            problems.Add(new(path, "agent.schema.projection-name", "Output names must not overlap another output's dotted-path root ignoring case, use the reserved whole-result name, or collapse to an empty path."));
            return null;
        }
        var properties = new JsonObject();
        var required = new JsonArray();
        foreach (var member in fields)
        {
            var memberPath = AgentJsonPath.Append(path, member.Key);
            try
            {
                var schema = AgentTypeSchema.Create(member.Type, member.Nullable, memberPath);
                if (constraints.TryGetValue(member.Key, out var constraint))
                {
                    var prepared = validator.Prepare(constraint);
                    if (prepared.Schema is null)
                    {
                        problems.AddRange(prepared.Problems.Select(x => x with { Path = memberPath + x.Path[1..] }));
                        continue;
                    }
                    if (prepared.Schema.Schema.ValueKind != JsonValueKind.Object)
                        throw AgentConstraints.Refinement(memberPath);
                    schema = _constraints.Merge(schema, JsonNode.Parse(prepared.Schema.Schema.GetRawText())!.AsObject(), memberPath);
                }
                AgentConstraints.ValidateNativeValues(schema, member.Type, member.Nullable, memberPath);
                properties[member.Name] = schema;
                if (member.Required) required.Add(member.Name);
            }
            catch (AgentSchemaException exception)
            {
                problems.Add(new(exception.Path, exception.Code, exception.Message));
            }
        }
        if (problems.Any(x => x.Path.StartsWith(path, StringComparison.Ordinal))) return null;
        var root = new JsonObject
        {
            ["$schema"] = AgentSchemaValidator.DialectUri,
            ["type"] = "object", ["properties"] = properties, ["required"] = required, ["additionalProperties"] = false
        };
        var compiled = validator.Prepare(JsonSerializer.SerializeToElement(root, JsonBaseline.Options));
        problems.AddRange(compiled.Problems.Select(x => x with { Path = path + x.Path[1..] }));
        return compiled.Schema;
    }

    private sealed record Member(string Key, string Name, TypeReference Type, bool Required, bool Nullable);
}
