using System.Text.Json;

namespace Elsa.Workflows.Engine.Model;

[Flags]
internal enum NativeWorkflowStateChanges
{
    None = 0,
    Outputs = 1,
    CorrelationId = 2,
    InstanceName = 4,
}

/// <summary>Only the accepted write kinds and the frame's evaluation attempt, stored with its completion.</summary>
internal readonly record struct NativeWorkflowStateReceipt(int Attempt, NativeWorkflowStateChanges Kinds)
{
    internal static NativeWorkflowStateReceipt? Read(JsonElement? value)
    {
        if (value is not { ValueKind: JsonValueKind.Object } receipt ||
            !receipt.TryGetProperty(nameof(Attempt), out var attempt) || attempt.ValueKind != JsonValueKind.Number ||
            !attempt.TryGetInt32(out var number) || number < 0 ||
            !receipt.TryGetProperty(nameof(Kinds), out var kinds) || kinds.ValueKind != JsonValueKind.Number ||
            !kinds.TryGetInt32(out var flags))
            return null;

        const NativeWorkflowStateChanges known = NativeWorkflowStateChanges.Outputs |
            NativeWorkflowStateChanges.CorrelationId | NativeWorkflowStateChanges.InstanceName;
        var changes = (NativeWorkflowStateChanges)flags;
        return changes != NativeWorkflowStateChanges.None && (changes & ~known) == 0 ? new(number, changes) : null;
    }
}
