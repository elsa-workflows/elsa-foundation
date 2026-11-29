namespace Elsa.Activities.Graph.Runtime;

/// <summary>The ancestor notification a <c>Complete</c> node sends to its nearest graph boundary.</summary>
internal static class GraphCompleteNotification
{
    /// <summary>The notification code the graph boundary handles.</summary>
    public const string Code = "elsa.graph.complete";

    /// <summary>The payload property that carries the boundary outcome reference key.</summary>
    public const string OutcomePayloadKey = "outcome";

    /// <summary>
    /// The payload key of every boundary outcome reference key a <c>Complete</c> node names, in order, when it names
    /// several (spec 1208 FR-032). <see cref="OutcomePayloadKey"/> then holds the first.
    /// </summary>
    public const string OutcomesPayloadKey = "outcomes";

    /// <summary>
    /// Present when the <c>Complete</c> node computed its outcome (spec 1248): the value it computed, as JSON, so the
    /// boundary can name it when it declares no outcome the value names.
    /// </summary>
    public const string ComputedValuePayloadKey = "computedValue";

    /// <summary>The <c>Complete</c> node's display name, else its authored activity id, for the boundary's fault message.</summary>
    public const string CompleteNamePayloadKey = "completeName";
}
