using System.Text.Json;
using System.Text.RegularExpressions;
using Elsa.AI.Workflows.Drafts;

namespace Elsa.AI.Workflows.Editing;

/// <summary>Reads the model's arguments strictly: an unknown field, a missing field or a wrong type refuses the whole batch.</summary>
internal static partial class WorkflowBatchParser
{
    /// <summary>A larger batch is refused whole, never split.</summary>
    public const int MaxOperations = 64;

    private const int MaxLiteralLength = 4096;
    private const int MaxDisplayNameLength = 200;
    private const int MaxDescriptionLength = 2000;
    private const double MaxCoordinate = 1_000_000;

    /// <exception cref="WorkflowBatchRefusedException">The arguments don't follow <see cref="WorkflowBatchSchema"/>.</exception>
    public static IReadOnlyList<WorkflowBatchOperation> Parse(JsonElement arguments)
    {
        if (arguments.ValueKind != JsonValueKind.Object)
            throw WorkflowBatchRefusedException.Schema("The arguments must be an object with an 'operations' array.");
        if (FindFieldProblem(arguments, ["operations"], ["operations"]) is { } problem)
            throw WorkflowBatchRefusedException.Schema(problem);
        var items = arguments.GetProperty("operations");
        if (items.ValueKind != JsonValueKind.Array || items.GetArrayLength() == 0)
            throw WorkflowBatchRefusedException.Schema("'operations' must be a non-empty array.");
        if (items.GetArrayLength() > MaxOperations)
            throw WorkflowBatchRefusedException.Schema($"A batch holds at most {MaxOperations} operations; this one has {items.GetArrayLength()}. It is never split, so ask for a smaller change.");
        return items.EnumerateArray().Select((item, index) => ParseOperation(index, item)).ToList();
    }

    private static WorkflowBatchOperation ParseOperation(int index, JsonElement item)
    {
        if (item.ValueKind != JsonValueKind.Object)
            throw WorkflowBatchRefusedException.Schema(index, null, "Each operation must be an object.");
        var kind = WorkflowAssistantSnapshot.Text(item, "kind") ?? throw WorkflowBatchRefusedException.Schema(index, null, "The operation has no string 'kind'.");
        var reader = new OperationReader(index, kind, item);
        return kind switch
        {
            "add" => reader.ReadAdd(),
            "set-root" => reader.ReadSetRoot(),
            "position" => reader.ReadPosition(),
            "set-property" => reader.ReadSetProperty(),
            "update" => reader.ReadUpdate(),
            "remove" => reader.ReadRemove(),
            "connect" => reader.ReadConnect(),
            "disconnect" => reader.ReadDisconnect(),
            _ => throw reader.Invalid("Unknown operation kind. The kinds are add, set-root, position, set-property, update, remove, connect and disconnect.")
        };
    }

    /// <summary>Null when the object has only allowed fields and every required one; otherwise the exact problem.</summary>
    private static string? FindFieldProblem(JsonElement value, IReadOnlyCollection<string> allowed, IReadOnlyCollection<string> required)
    {
        var names = value.EnumerateObject().Select(property => property.Name).ToArray();
        var unknown = names.Where(name => !allowed.Contains(name, StringComparer.Ordinal)).ToArray();
        if (unknown.Length > 0) return $"Unknown field(s): {string.Join(", ", unknown.Take(8).Select(name => $"'{WorkflowBatchText.Clip(name, 64)}'"))}.";
        if (names.Length != names.Distinct(StringComparer.Ordinal).Count()) return "A field is repeated.";
        var missing = required.Where(name => !names.Contains(name, StringComparer.Ordinal)).ToArray();
        return missing.Length > 0 ? $"Missing required field(s): {string.Join(", ", missing.Select(name => $"'{name}'"))}." : null;
    }

    private static string? Bounded(JsonElement value, string property) =>
        WorkflowAssistantSnapshot.Text(value, property) is { Length: > 0 and <= 256 } text && !string.IsNullOrWhiteSpace(text) ? text : null;

    /// <summary>False when the property is there but isn't a usable text.</summary>
    private static bool OptionalBounded(JsonElement value, string property, out string? text)
    {
        text = null;
        if (!value.TryGetProperty(property, out _)) return true;
        text = Bounded(value, property);
        return text is not null;
    }

    private static bool Coordinate(JsonElement value, string property, out double number) =>
        WorkflowAssistantSnapshot.Number(value, property, out number) && Math.Abs(number) <= MaxCoordinate;

    [GeneratedRegex("^[a-z][a-z0-9-]{0,62}$", RegexOptions.CultureInvariant)]
    private static partial Regex ReferencePattern();

    /// <summary>Reads one operation. Every problem names the operation's index and kind.</summary>
    private sealed class OperationReader(int index, string kind, JsonElement item)
    {
        public WorkflowBatchRefusedException Invalid(string problem) => WorkflowBatchRefusedException.Schema(index, kind, problem);

        public WorkflowBatchAdd ReadAdd()
        {
            RequireFields(["kind", "ref", "activityTypeKey", "version", "scopePath", "slot", "position"], ["kind", "ref", "activityTypeKey", "version", "scopePath", "slot"]);
            var reference = Bounded(item, "ref");
            var typeKey = Bounded(item, "activityTypeKey");
            var version = Bounded(item, "version");
            var slot = Bounded(item, "slot");
            if (reference is null || typeKey is null || version is null || slot is null)
                throw Invalid("'ref', 'activityTypeKey', 'version' and 'slot' must be non-empty strings of at most 256 characters.");
            if (!ReferencePattern().IsMatch(reference))
                throw Invalid($"'ref' must match {ReferencePattern()}; it becomes the new activity's node id.");
            return new(index, reference, typeKey, version, ReadScopePath(), slot, ReadOptionalPosition());
        }

        public WorkflowBatchSetRoot ReadSetRoot()
        {
            RequireFields(["kind", "activity"], ["kind", "activity"]);
            return new(index, ReadReference("activity"));
        }

        public WorkflowBatchPosition ReadPosition()
        {
            RequireFields(["kind", "activity", "x", "y"], ["kind", "activity", "x", "y"]);
            var activity = ReadReference("activity");
            if (!Coordinate(item, "x", out var x) || !Coordinate(item, "y", out var y))
                throw Invalid("'x' and 'y' must be finite numbers.");
            return new(index, activity, x, y);
        }

        public WorkflowBatchSetProperty ReadSetProperty()
        {
            RequireFields(["kind", "activity", "property", "value"], ["kind", "activity", "property", "value"]);
            var activity = ReadReference("activity");
            if (Bounded(item, "property") is not { } property)
                throw Invalid("'property' must name the declared input explicitly; there is no default property.");
            var value = item.GetProperty("value");
            if (value.ValueKind == JsonValueKind.Object && value.TryGetProperty("expression", out _))
                throw new WorkflowBatchRefusedException(WorkflowBatchRefusedException.ExpressionUnsupported, $"Operation {index} (set-property): expression edits belong to the owning Expression Module's assistant tools, and none is available to this batch. Only a literal value or a visible Secret Reference can be set here.", 422);
            if (value.ValueKind != JsonValueKind.Object || value.EnumerateObject().Count() != 1)
                throw Invalid("'value' must be exactly one of {\"literal\": string|number|boolean} or {\"secretReference\": {\"name\": ...}}.");
            if (value.TryGetProperty("literal", out var literal))
                return IsAllowed(literal)
                    ? new(index, activity, property, literal.Clone(), null)
                    : throw Invalid($"'literal' must be a string of at most {MaxLiteralLength} characters, a finite number or a boolean.");
            if (value.TryGetProperty("secretReference", out var secret))
                return new(index, activity, property, null, ReadSecretReference(secret));
            throw Invalid("'value' must be exactly one of {\"literal\": ...} or {\"secretReference\": ...}.");
        }

        public WorkflowBatchUpdate ReadUpdate()
        {
            RequireFields(["kind", "activity", "fields"], ["kind", "activity", "fields"]);
            var activity = ReadReference("activity");
            var fields = item.GetProperty("fields");
            var problem = fields.ValueKind == JsonValueKind.Object ? FindFieldProblem(fields, ["displayName", "description", "canStartWorkflow"], []) : "'fields' must be an object.";
            if (problem is not null)
                throw Invalid(problem + " 'fields' allows only 'displayName', 'description' and 'canStartWorkflow'; " +
                    "an activity's type, version, children and other fields are never rewritten.");
            if (!fields.EnumerateObject().Any())
                throw Invalid("'fields' must set at least one allowed field.");
            string? displayName = null, description = null;
            bool? canStart = null;
            if (fields.TryGetProperty("displayName", out var display))
            {
                if (display.ValueKind != JsonValueKind.String || display.GetString()!.Length > MaxDisplayNameLength)
                    throw Invalid($"'displayName' must be a string of at most {MaxDisplayNameLength} characters; an empty string restores the default.");
                displayName = display.GetString();
            }
            if (fields.TryGetProperty("description", out var text))
            {
                if (text.ValueKind != JsonValueKind.String || text.GetString()!.Length > MaxDescriptionLength)
                    throw Invalid($"'description' must be a string of at most {MaxDescriptionLength} characters; an empty string clears it.");
                description = text.GetString();
            }
            if (fields.TryGetProperty("canStartWorkflow", out var start))
            {
                if (start.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                    throw Invalid("'canStartWorkflow' must be a boolean.");
                canStart = start.GetBoolean();
            }
            return new(index, activity, displayName, description, canStart);
        }

        public WorkflowBatchRemove ReadRemove()
        {
            RequireFields(["kind", "activity"], ["kind", "activity"]);
            return new(index, ReadReference("activity"));
        }

        public WorkflowBatchConnect ReadConnect()
        {
            RequireFields(["kind", "source", "target", "sourcePort", "targetPort"], ["kind", "source", "target"]);
            var source = ReadReference("source");
            var target = ReadReference("target");
            var (sourcePort, targetPort) = ReadPorts();
            return new(index, source, target, sourcePort, targetPort);
        }

        public WorkflowBatchDisconnect ReadDisconnect()
        {
            RequireFields(["kind", "source", "target", "sourcePort"], ["kind", "source", "target"]);
            var source = ReadReference("source");
            var target = ReadReference("target");
            return new(index, source, target, ReadPorts().Source);
        }

        private void RequireFields(IReadOnlyCollection<string> allowed, IReadOnlyCollection<string> required)
        {
            if (FindFieldProblem(item, allowed, required) is { } problem)
                throw Invalid(problem);
        }

        private WorkflowBatchActivityReference ReadReference(string property)
        {
            var value = item.GetProperty(property);
            if (value.ValueKind != JsonValueKind.Object || value.EnumerateObject().Count() != 1 || FindFieldProblem(value, ["id", "ref", "name"], []) is not null)
                throw Invalid($"'{property}' must be exactly one of {{\"id\": existing node id}}, {{\"ref\": an earlier add's ref}} or {{\"name\": display name}}.");
            var single = value.EnumerateObject().Single();
            if (single.Value.ValueKind != JsonValueKind.String || single.Value.GetString() is not { Length: > 0 and <= 256 } text)
                throw Invalid($"'{property}.{single.Name}' must be a non-empty string of at most 256 characters.");
            return single.Name switch
            {
                "id" => new(text, null, null),
                "ref" => new(null, text, null),
                _ => new(null, null, text.Trim())
            };
        }

        private List<string> ReadScopePath()
        {
            var path = item.GetProperty("scopePath");
            if (path.ValueKind != JsonValueKind.Array || path.GetArrayLength() > 32)
                throw Invalid("'scopePath' must be an array of at most 32 node ids or refs, from the root to the container.");
            return path.EnumerateArray().Select(segment => segment.ValueKind == JsonValueKind.String && segment.GetString() is { Length: > 0 and <= 256 } value
                ? value
                : throw Invalid("Each 'scopePath' entry must be a non-empty node id or ref.")).ToList();
        }

        private (double X, double Y)? ReadOptionalPosition()
        {
            if (!item.TryGetProperty("position", out var point))
                return null;
            if (point.ValueKind != JsonValueKind.Object || FindFieldProblem(point, ["x", "y"], ["x", "y"]) is not null
                || !Coordinate(point, "x", out var x) || !Coordinate(point, "y", out var y))
                throw Invalid("'position' must be an object with exactly finite 'x' and 'y' numbers.");
            return (x, y);
        }

        private WorkflowAssistantSecretReference ReadSecretReference(JsonElement secret) =>
            secret.ValueKind != JsonValueKind.Object || FindFieldProblem(secret, ["name", "typeName", "scope"], ["name"]) is not null
                || Bounded(secret, "name") is not { } name || !OptionalBounded(secret, "typeName", out var typeName) || !OptionalBounded(secret, "scope", out var scope)
                ? throw Invalid("'secretReference' must be an object with a 'name' and optional 'typeName' and 'scope' strings.")
                : new(name, typeName, scope);

        private (string? Source, string? Target) ReadPorts() =>
            OptionalBounded(item, "sourcePort", out var source) && OptionalBounded(item, "targetPort", out var target)
                ? (source, target)
                : throw Invalid("'sourcePort' and 'targetPort' must be non-empty strings when present.");

        private static bool IsAllowed(JsonElement literal) => literal.ValueKind switch
        {
            JsonValueKind.String => literal.GetString()!.Length <= MaxLiteralLength,
            JsonValueKind.Number => literal.TryGetDouble(out var number) && double.IsFinite(number),
            JsonValueKind.True or JsonValueKind.False => true,
            _ => false
        };
    }
}
