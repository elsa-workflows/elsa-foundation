using System.Text.Json;
using System.Text.Json.Serialization;

namespace Elsa3.Models;

public sealed class Elsa3WorkflowDefinition : IJsonOnDeserialized
{
    public string Id { get; set; } = null!;
    public string DefinitionId { get; set; } = null!;
    public string Name { get; set; } = null!;

    public string Description { get; set; } = null!;
    public DateTimeOffset CreatedAt { get; set; }
    public int Version { get; set; }
    public string ToolVersion { get; set; } = null!;

    public IList<Elsa3Variable> Variables { get; set; } = [];
    public IList<Elsa3WorkflowArgumentDefinition> Inputs { get; set; } = [];
    public IList<Elsa3WorkflowArgumentDefinition> Outputs { get; set; } = [];
    public IList<string> Outcomes { get; set; } = [];
    public IDictionary<string, JsonElement> CustomProperties { get; set; }
        = new Dictionary<string, JsonElement>();

    public bool IsReadonly { get; set; }
    public bool IsSystem { get; set; }
    public bool IsLatest { get; set; }
    public bool IsPublished { get; set; }

    public Elsa3WorkflowOptions Options { get; set; } = new();
    public Elsa3Activity Root { get; set; } = null!;

    /// <summary>
    /// An older export (toolVersion 3.0) writes no node ids: they are derived as Elsa 3 derived them on load (#6319).
    /// </summary>
    void IJsonOnDeserialized.OnDeserialized() => Elsa3NodeIdentity.DeriveWhenAbsent(Root);
}

public sealed class Elsa3WorkflowArgumentDefinition
{
    public string? UiHint { get; set; }

    public string? StorageDriverType { get; set; }

    [JsonRequired]
    public string Type { get; set; } = string.Empty;

    [JsonRequired]
    public string Name { get; set; } = string.Empty;

    public string? DisplayName { get; set; }

    public string? Description { get; set; }

    public string? Category { get; set; }
}

/// <summary>
/// Every member of Elsa 3.6.3's <c>WorkflowOptions</c>. The converter carries each one over, or reports it (#6068); a
/// reusable workflow imports as an activity, where the calling workflow's incident, activation and commit strategies
/// apply, so its own are not read.
/// </summary>
public sealed class Elsa3WorkflowOptions
{
    public string? ActivationStrategyType { get; set; }
    public bool? UsableAsActivity { get; set; }
    public bool? AutoUpdateConsumingWorkflows { get; set; }
    public string? ActivityCategory { get; set; }
    public string? IncidentStrategyType { get; set; }
    public string? CommitStrategyName { get; set; }
}

public sealed class Elsa3Variable
{
    public string Id { get; set; } = null!;
    public string Name { get; set; } = null!;
    public string TypeName { get; set; } = null!;
    public bool IsArray { get; set; }
    public string? Value { get; set; }
    public string? StorageDriverTypeName { get; set; }
}

/// <summary>
/// Uniform shape for every activity — leaf or container. Type-specific parameters
/// (statusCode, content, path, cases, …) land in <see cref="AdditionalProperties"/>;
/// the mapper resolves them by looking up the activity definition's input/output
/// names and indexing into AdditionalProperties.
///
/// Container kinds (Flowchart, Sequence, …) populate <see cref="Activities"/> and
/// <see cref="Connections"/>; leaf kinds leave them null.
/// </summary>
public sealed class Elsa3Activity
{
    public string Id { get; set; } = null!;
    public string NodeId { get; set; } = null!;
    public string Name { get; set; } = null!;
    public string Type { get; set; } = null!;
    public int? Version { get; set; }

    public Elsa3ActivityCustomProperties? CustomProperties { get; set; }

    public Elsa3ActivityMetadata? Metadata { get; set; }

    /// <summary>Child activities — present on container kinds (Flowchart etc.), null otherwise.</summary>
    public IList<Elsa3Activity>? Activities { get; set; }

    /// <summary>Edges between child activities — present on flowcharts, null otherwise.</summary>
    public IList<Elsa3Connection>? Connections { get; set; }

    /// <summary>
    /// Everything not modelled above (statusCode, content, contentType, path,
    /// supportedMethods, cases, mode, workflowDefinitionId, schema, ...). Each value
    /// is typically an object with a type and an expression; deserialize it on demand.
    /// </summary>
    [JsonExtensionData]
    public IDictionary<string, JsonElement> AdditionalProperties { get; set; }
        = new Dictionary<string, JsonElement>();
}

public sealed class Elsa3ActivityCustomProperties
{
    public bool CanStartWorkflow { get; set; }

    public bool RunAsynchronously { get; set; }

    /// <summary>The activity's own commit strategy; Elsa 4 has none (#6690).</summary>
    public string? CommitStrategyName { get; set; }

    /// <summary>Which of the activity's values the log keeps, reported when it chooses any (#6793).</summary>
    public JsonElement? LogPersistenceConfig { get; set; }

    /// <summary>The earlier form of <see cref="LogPersistenceConfig"/>.</summary>
    public JsonElement? LogPersistenceMode { get; set; }
}

public sealed class Elsa3ActivityMetadata
{
    public Elsa3DesignerMetadata Designer { get; set; } = new();
    public string? DisplayText { get; set; }

    [JsonExtensionData]
    public IDictionary<string, JsonElement>? AdditionalProperties { get; set; }
}

public sealed class Elsa3DesignerMetadata
{
    public Elsa3Position? Position { get; set; }
    public Elsa3Size Size { get; set; } = new();
}

public sealed class Elsa3Position { public double X { get; set; } public double Y { get; set; } }
public sealed class Elsa3Size { public double Width { get; set; } public double Height { get; set; } }

/// <summary>
/// A flowchart connection. Elsa 3 wrote two forms and still reads both (its <c>FlowchartJsonConverter</c>): the current
/// one, <c>{ "source": { "activity", "port" }, "target": { "activity", "port" } }</c>, and the older flat one of a
/// 3.0 export, <c>{ "source": "id", "target": "id", "sourcePort": "Done", "targetPort": "In" }</c>. Both are read here;
/// the current form is written.
/// </summary>
[JsonConverter(typeof(Elsa3ConnectionJsonConverter))]
public sealed class Elsa3Connection
{
    public Elsa3Endpoint Source { get; set; } = null!;
    public Elsa3Endpoint Target { get; set; } = null!;
}

internal sealed class Elsa3ConnectionJsonConverter : JsonConverter<Elsa3Connection>
{
    public override Elsa3Connection Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        using var document = JsonDocument.ParseValue(ref reader);
        var element = document.RootElement;
        if (element.ValueKind != JsonValueKind.Object)
            throw new JsonException("A connection must be an object.");

        var source = Member(element, "source");
        var target = Member(element, "target");
        return new()
        {
            Source = Endpoint(source, Member(element, "sourcePort")),
            Target = Endpoint(target, Member(element, "targetPort")),
        };
    }

    public override void Write(Utf8JsonWriter writer, Elsa3Connection value, JsonSerializerOptions options)
    {
        writer.WriteStartObject();
        writer.WritePropertyName("source");
        JsonSerializer.Serialize(writer, value.Source, options);
        writer.WritePropertyName("target");
        JsonSerializer.Serialize(writer, value.Target, options);
        writer.WriteEndObject();
    }

    // The flat form names the activity by a string and carries the port beside it; the current form nests both.
    private static Elsa3Endpoint Endpoint(JsonElement endpoint, JsonElement flatPort) => endpoint.ValueKind switch
    {
        JsonValueKind.String => new() { Activity = endpoint.GetString()!, Port = Text(flatPort)! },
        JsonValueKind.Object => new() { Activity = Text(Member(endpoint, "activity"))!, Port = Text(Member(endpoint, "port"))! },
        JsonValueKind.Undefined or JsonValueKind.Null => null!,
        _ => throw new JsonException("A connection's source and target must each be an activity id or an object with 'activity' and 'port'.")
    };

    private static string? Text(JsonElement element) => element.ValueKind == JsonValueKind.String ? element.GetString() : null;

    // Elsa 3 reads the member names in camel case and in Pascal case.
    private static JsonElement Member(JsonElement container, string name) =>
        container.TryGetProperty(name, out var member) || container.TryGetProperty(char.ToUpperInvariant(name[0]) + name[1..], out member) ? member : default;
}

public sealed class Elsa3Endpoint
{
    public string Activity { get; set; } = null!;
    public string Port { get; set; } = null!;
}

/// <summary>
/// Shape used by every typed parameter on an activity:
///   { "typeName": "...", "expression": { ... }, "memoryReference"?: { "id": "..." } }
/// Input parameters carry an expression; output parameters carry only a memoryReference;
/// input+output bindings carry both.
/// </summary>
public sealed class Elsa3TypedValue
{
    public string TypeName { get; set; } = null!;
    public Elsa3Expression? Expression { get; set; }
    public Elsa3MemoryReference? MemoryReference { get; set; }
}

public sealed class Elsa3Expression
{
    public string Type { get; set; } = null!;   // "JavaScript", "Literal", "Object"
    public string Value { get; set; } = null!;
}

public sealed class Elsa3MemoryReference
{
    public string Id { get; set; } = null!;
}
