using System.Globalization;
using System.Text.Json;
using Elsa.Primitives.Models;
using Elsa.Workflows.Runtime.Api.Contracts;
using Elsa.Workflows.Runtime.Api.ValueAccess;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Inspection.Core;
using Elsa.Workflows.Engine.Serving;
using Elsa.Actors.Core;
using Elsa.Workflows.Engine.Core;

namespace Elsa.Workflows.Runtime.Api;

/// <summary>Shows the values that the steps of a run recorded, and reads one of them for a caller who may see it.</summary>
internal sealed class EngineRecordedValues(EngineRunReader reader, EngineRuns runs, IActivityInspectionContextAsync authorization,
    WorkflowValueAccessAudit audit)
    : IActivityExecutionValuePayloadReader
{
    /// <summary>What an activity execution recorded, without the values themselves.</summary>
    internal async ValueTask<IReadOnlyCollection<ActivityExecutionInspectionValueSnapshot>> ListAsync(EngineRunReader.Run run,
        ActivityExecutionInspectionProjection activity, CancellationToken cancellationToken)
    {
        var recorded = await (run.IsolatedReads ?? runs).ListRecordedValuesAsync(new ActorRef(run.State.WorkflowExecutionId),
            activity.ActivityExecutionId, cancellationToken);
        var node = run.Executable?.NodesById.GetValueOrDefault(activity.ExecutableNodeId);
        return [.. recorded.Select(value => Snapshot(value, node, run.Executable))];
    }

    public async ValueTask<ActivityExecutionValuePayloadReadResult> ReadAsync(string workflowExecutionId, string activityExecutionId,
        string evidenceId, CancellationToken cancellationToken = default)
    {
        if (!TryParse(evidenceId, out var revision, out var ordinal) ||
            await reader.GetAsync(workflowExecutionId, cancellationToken) is not { } run ||
            !await authorization.CanInspectStructureAsync(run.State, cancellationToken))
            return ActivityExecutionValuePayloadReadResult.NotFound();
        if (string.IsNullOrWhiteSpace(authorization.AuditSubject) || string.IsNullOrWhiteSpace(authorization.RequestCorrelationId) ||
            !await authorization.CanResolveSensitiveValuePayloadsAsync(run.State, cancellationToken))
        {
            await audit.RecordedValueReadAsync(run.State, activityExecutionId, evidenceId, allowed: false, cancellationToken);
            return ActivityExecutionValuePayloadReadResult.Denied();
        }

        var read = await (run.IsolatedReads ?? runs).ReadRecordedValueAsync(new ActorRef(workflowExecutionId), activityExecutionId,
            revision, ordinal, authorization.AuditSubject, authorization.RequestCorrelationId, cancellationToken);
        if (read is { Payload: not null })
            await audit.RecordedValueReadAsync(run.State, activityExecutionId, evidenceId, allowed: true, cancellationToken);
        return read switch
        {
            null => ActivityExecutionValuePayloadReadResult.NotFound(),
            { Payload: { } payload } => ActivityExecutionValuePayloadReadResult.Resolved(
                new(evidenceId, JsonSerializer.Deserialize<JsonElement>(payload))),
            _ => ActivityExecutionValuePayloadReadResult.Unavailable()
        };
    }

    /// <summary>Removes one recorded value and keeps the record that it existed. The caller has authorized the erasure.</summary>
    internal ValueTask<bool> EraseAsync(EngineRunReader.Run run, string activityExecutionId, string evidenceId, CancellationToken cancellationToken) =>
        TryParse(evidenceId, out var revision, out var ordinal)
            ? (run.IsolatedReads ?? runs).EraseRecordedValueAsync(new ActorRef(run.State.WorkflowExecutionId), activityExecutionId, revision, ordinal, cancellationToken)
            : ValueTask.FromResult(false);

    private static ActivityExecutionInspectionValueSnapshot Snapshot(ActorRecordedValue value, ExecutableNode? node, WorkflowExecutable? executable)
    {
        var (name, type) = Declaration(value, node, executable);
        var withheld = value.Status == ActorRecordedValueStatus.Withheld;
        return new(
            string.Create(CultureInfo.InvariantCulture, $"{value.Revision}-{value.Ordinal}"),
            name,
            value.Kind switch
            {
                ActorRecordedValueKind.Input => ActivityExecutionInspectionValueSubject.ActivityInput,
                ActorRecordedValueKind.Output => ActivityExecutionInspectionValueSubject.ActivityOutput,
                _ => ActivityExecutionInspectionValueSubject.VariableWrite
            },
            value.Status == ActorRecordedValueStatus.Recorded ? RuntimePayloadCaptureMode.Payload : RuntimePayloadCaptureMode.MetadataOnly,
            type is null ? null : new RuntimeValueTypeDescriptor(type.CollectionKind.ToString(), type.Alias, null),
            DateTimeOffset.FromUnixTimeMilliseconds(value.RecordedAt),
            CaptureReason: Reason(value),
            IsSensitive: withheld,
            Metadata: withheld ? Withheld(value, node) : new Dictionary<string, string>(),
            InputKey: value.Kind == ActorRecordedValueKind.Input ? value.Key : null);
    }

    private static (string Name, ValueTypeDescriptor? Type) Declaration(ActorRecordedValue value, ExecutableNode? node, WorkflowExecutable? executable)
    {
        switch (value.Kind)
        {
            case ActorRecordedValueKind.Input when node?.ActivityContract?.Inputs.GetValueOrDefault(value.Key) is { } input:
                return (input.Name, input.Type);
            case ActorRecordedValueKind.Input:
                return (value.Key, node?.InputBindings.GetValueOrDefault(value.Key)?.TargetType);
            case ActorRecordedValueKind.Output:
                return (value.Key, node?.ActivityContract?.Result.Projections.GetValueOrDefault(value.Key)?.Type);
            default:
                var variable = executable?.WorkflowVariables.FirstOrDefault(variable => variable.VariableKey == value.Key);
                return (variable?.Name ?? value.Key, variable?.Type);
        }
    }

    private static IReadOnlyDictionary<string, string> Withheld(ActorRecordedValue value, ExecutableNode? node) =>
        ActivityExecutionInspectionValueSnapshot.MarkWithheld(new Dictionary<string, string>(),
            value.Kind == ActorRecordedValueKind.Input && node?.InputBindings.GetValueOrDefault(value.Key)?.Secret is { } secret
                ? WithheldValue.SecretReference(secret, conversionPlan: null)
                : WithheldValue.Sensitive());

    private static string Reason(ActorRecordedValue value) => value.Status switch
    {
        ActorRecordedValueStatus.Recorded => "The run recorded this value.",
        ActorRecordedValueStatus.TooLarge => string.Create(CultureInfo.InvariantCulture, $"This value was too large to record ({value.Size:N0} bytes)."),
        ActorRecordedValueStatus.Withheld => "The run did not record this value: it is a secret or sensitive, was made from one that is, or is kept outside the database.",
        ActorRecordedValueStatus.Expired => "This value was recorded, and its retention period has passed.",
        ActorRecordedValueStatus.Erased => "This value was recorded and then erased.",
        _ => throw new ArgumentOutOfRangeException(nameof(value), value.Status, null)
    };

    private static bool TryParse(string evidenceId, out long revision, out int ordinal)
    {
        ordinal = 0;
        revision = 0;
        return evidenceId.Split('-') is [var first, var second] &&
            long.TryParse(first, NumberStyles.None, CultureInfo.InvariantCulture, out revision) &&
            int.TryParse(second, NumberStyles.None, CultureInfo.InvariantCulture, out ordinal);
    }
}
