using System.Text.Json.Serialization;

namespace Elsa.Activities.Bpmn.Models;

/// <summary>
/// The compiled executable <c>elsa.bpmn.structure</c> payload: the semantic process graph only. Pools,
/// lanes and the opaque diagram document are authored-side concerns and are stripped at compile time.
/// </summary>
public sealed class BpmnStructure
{
    [JsonConstructor]
    public BpmnStructure(
        IReadOnlyCollection<BpmnElement>? elements = null,
        IReadOnlyCollection<BpmnSequenceFlow>? sequenceFlows = null,
        bool isTransaction = false)
    {
        Elements = elements ?? [];
        SequenceFlows = sequenceFlows ?? [];
        IsTransaction = isTransaction;
    }

    [JsonPropertyName("elements")]
    public IReadOnlyCollection<BpmnElement> Elements { get; }

    [JsonPropertyName("sequenceFlows")]
    public IReadOnlyCollection<BpmnSequenceFlow> SequenceFlows { get; }

    /// <summary>
    /// Whether this nested process is a <b>transaction</b>: its scope may be cancelled from within by a
    /// cancel end event, and its published contract declares the additional <c>Cancelled</c> outcome. Independent
    /// of the parent element's transaction flag (isolation); drives cancel-end validation and the
    /// structure-dependent outcome declaration.
    /// </summary>
    [JsonPropertyName("isTransaction")]
    public bool IsTransaction { get; }
}
