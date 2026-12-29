using System.Text.Json;
using System.Text.Json.Serialization;

namespace Elsa.Activities.DispatchWorkflow.Runtime.Models;

/// <summary>What a <c>DispatchWorkflow</c> step produces.</summary>
public sealed record DispatchWorkflowActivityResult(
    [property: Output(Key = "ChildWorkflowExecutionId")] string ChildWorkflowExecutionId,
    [property: Output(Key = "Status",
        Description = "The outcome the dispatch selected: Dispatched, Completed, Faulted, Cancelled or DispatchFailed.")]
    string Status,
    [property: Output(Key = "Output", IsRequired = false, Description = DispatchWorkflowActivityResult.OutputDescription)]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    JsonElement? Output = null,
    // The incidents of a faulted child. Not an output (spec 1245 FR-004); the whole-result read still reaches it.
    [property: ActivityIgnore, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    RunTerminalReceipt? Terminal = null)
{
    /// <summary>The <c>Output</c> contract description.</summary>
    public const string OutputDescription =
        "The completed child's named outputs, output name to value, unchanged. Absent when the dispatch does not wait, " +
        "and {} when the child faulted, was cancelled or failed to start.";
}
