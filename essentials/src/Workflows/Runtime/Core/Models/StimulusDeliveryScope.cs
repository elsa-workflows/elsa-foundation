using System.Text.Json;
using System.Text.Json.Serialization;
using Elsa.Persistence.Core.Models;

namespace Elsa.Workflows.Runtime.Core.Models;

/// <summary>Trusted publisher scope captured with a recipient set; it grants no independent authority.</summary>
[JsonConverter(typeof(StimulusDeliveryScopeJsonConverter))]
public sealed class StimulusDeliveryScope
{
    public StimulusDeliveryScope(PersistenceScope persistenceScope, string? tenantId, WorkflowExecutionPartition? partition,
        WorkflowRunKind runKind, WorkflowTestScope? testScope)
    {
        ArgumentNullException.ThrowIfNull(persistenceScope);
        if (tenantId is not null) ArgumentException.ThrowIfNullOrWhiteSpace(tenantId);
        if (!Enum.IsDefined(runKind)) throw new ArgumentOutOfRangeException(nameof(runKind));
        if (testScope is not null && (tenantId is not null && !StringComparer.Ordinal.Equals(testScope.TenantId, tenantId) ||
                                     partition is not null && testScope.Partition != partition))
            throw new ArgumentException("The saved test scope differs from its publisher scope.", nameof(testScope));
        PersistenceScope = persistenceScope;
        TenantId = tenantId;
        Partition = partition;
        RunKind = runKind;
        TestScope = testScope;
    }

    public PersistenceScope PersistenceScope { get; }
    public string? TenantId { get; }
    /// <summary>Null preserves the explicit legacy partition state; it never grants global access.</summary>
    public WorkflowExecutionPartition? Partition { get; }
    public WorkflowRunKind RunKind { get; }
    public WorkflowTestScope? TestScope { get; }

    public static StimulusDeliveryScope From(WorkflowExecutionState source, PersistenceScope persistenceScope)
    {
        ArgumentNullException.ThrowIfNull(source);
        return new(persistenceScope, source.TenantId, source.Partition, source.RunKind, source.TestScope);
    }

    /// <summary>Compare the saved facts to the provider's authoritative publisher; do not infer legacy defaults.</summary>
    public bool Matches(WorkflowExecutionState source, PersistenceScope persistenceScope)
    {
        ArgumentNullException.ThrowIfNull(source);
        return PersistenceScope == persistenceScope && TenantId == source.TenantId && Partition == source.Partition &&
               RunKind == source.RunKind && TestScope == source.TestScope;
    }
}

internal sealed class StimulusDeliveryScopeJsonConverter : JsonConverter<StimulusDeliveryScope>
{
    public StimulusDeliveryScopeJsonConverter() { }

    public override StimulusDeliveryScope Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        var wire = JsonSerializer.Deserialize<Wire>(ref reader, options) ?? throw new JsonException("A delivery scope must be an object.");
        try { return new(wire.PersistenceScope, wire.TenantId, wire.Partition, wire.RunKind, wire.TestScope); }
        catch (ArgumentException exception) { throw new JsonException("The saved delivery scope is invalid.", exception); }
    }

    public override void Write(Utf8JsonWriter writer, StimulusDeliveryScope value, JsonSerializerOptions options) =>
        JsonSerializer.Serialize(writer, HashProjection(value), options);

    internal static Wire HashProjection(StimulusDeliveryScope value) =>
        new Wire(value.PersistenceScope, value.TenantId, value.Partition, value.RunKind, value.TestScope);

    internal sealed record Wire([property: JsonRequired] PersistenceScope PersistenceScope,
        [property: JsonRequired] string? TenantId, [property: JsonRequired] WorkflowExecutionPartition? Partition,
        [property: JsonRequired] WorkflowRunKind RunKind, [property: JsonRequired] WorkflowTestScope? TestScope);
}
