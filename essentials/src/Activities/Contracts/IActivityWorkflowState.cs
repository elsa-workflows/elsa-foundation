using System.Text.Json;

namespace Elsa.Activities;

/// <summary>Running-workflow state exposed to a declared inline leaf for the duration of its invocation.</summary>
public interface IActivityWorkflowState
{
    /// <summary>Reads a copy of the pending or committed output. An explicit JSON null is a present value.</summary>
    bool TryGetOutput(string name, out JsonElement value);

    /// <summary>Stages an output for commit with the successful activity completion.</summary>
    void SetOutput(string name, JsonElement value);

    /// <summary>The pending or committed correlation ID. A blank assignment clears it.</summary>
    string? CorrelationId { get; set; }

    /// <summary>The pending or committed instance name. A blank assignment clears it.</summary>
    string? InstanceName { get; set; }
}
