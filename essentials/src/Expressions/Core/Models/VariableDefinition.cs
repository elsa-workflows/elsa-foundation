using Elsa.Primitives.Models;

namespace Elsa.Expressions.Core.Models;

public sealed record VariableDefinition(
    string ReferenceKey,
    string Name,
    TypeReference Type,
    string? StorageDriverType,
    ArgumentValue? Default)
{
    /// <summary>Requests history for assignments to this published workflow-root declaration.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool CaptureAssignments { get; init; }
}
