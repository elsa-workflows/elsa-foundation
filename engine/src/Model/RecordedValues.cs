using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Elsa.Workflows.Engine.Core;

namespace Elsa.Workflows.Engine.Model;

/// <summary>What the host lets a run record.</summary>
/// <param name="TurnBytes">The most payload bytes that one turn records. A value that does not fit is recorded without its payload.</param>
/// <param name="RunBytes">The most payload bytes that one run records over all its turns, so that a run that loops cannot fill the store.</param>
/// <param name="RetentionDays">The longest that a published workflow's values are kept, and how long they are kept when the workflow names no period.</param>
internal sealed record ValueRecordingLimits(int TurnBytes, int RunBytes, int RetentionDays);

/// <summary>An input, output or variable that a run can record.</summary>
/// <param name="Key">The key its declaration gives it.</param>
/// <param name="Source">Where the engine finds the value: an input's name on the node, or an output's path in the result.</param>
/// <param name="Withheld">Whether the value is recorded without its payload, because it is a secret, is marked sensitive, was computed from one that is, or is kept outside the database.</param>
internal sealed record RecordableValue(string Key, string Source, bool Withheld);

internal sealed record RecordableStep(IReadOnlyList<RecordableValue> Inputs, IReadOnlyList<RecordableValue> Outputs);

/// <summary>Every value a run of one published workflow can record.</summary>
/// <param name="Steps">The steps by node id.</param>
/// <param name="Variables">The workflow variables by the name the engine keeps them under.</param>
/// <param name="SensitiveVariables">Those of the variables that are marked sensitive or that a protected value flows through.</param>
/// <param name="SensitiveInputs">The same for the run's own inputs, by name.</param>
/// <param name="SensitiveOutputs">The workflow outputs that a step sets to a protected value, by name.</param>
/// <param name="EveryOutputSensitive">Whether a script or an activity that handles a protected value can set outputs. The engine does not look at which ones it sets.</param>
internal sealed record RecordableValues(IReadOnlyDictionary<string, RecordableStep> Steps, IReadOnlyDictionary<string, RecordableValue> Variables,
    IReadOnlySet<string> SensitiveVariables, IReadOnlySet<string> SensitiveInputs,
    IReadOnlySet<string> SensitiveOutputs, bool EveryOutputSensitive)
{
    /// <summary>Whether a protected value flows through the workflow output of this name.</summary>
    internal bool IsOutputSensitive(string name) => EveryOutputSensitive || SensitiveOutputs.Contains(name);

    /// <summary>Whether the workflow has any value that is not recorded.</summary>
    internal bool HoldsWithheld { get; } = SensitiveVariables.Count != 0 || SensitiveInputs.Count != 0 ||
        Variables.Values.Concat(Steps.Values.SelectMany(step => step.Inputs.Concat(step.Outputs))).Any(value => value.Withheld);
}

/// <summary>The choice a published workflow makes to record its values.</summary>
/// <param name="RetentionDays">How long the values are kept, or null for the host's period.</param>
internal sealed record ValueRecording(int? RetentionDays);

internal sealed partial class NativeState
{
    /// <summary>The payload bytes that the run has recorded so far.</summary>
    [JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    internal int RecordedBytes { get; set; }
}

internal sealed partial class Burst
{
    private int _turnRecordedBytes;

    // A test run records without being asked. Its values have no period of their own: they go when the test run is deleted.
    private bool RecordsValues => options.ValueRecording is not null && turn.KeepsRecordedValues && _wf.Recordable is not null &&
        (turn.TestScopeId is not null || _wf.Recording is not null);

    private RecordableStep? StepToRecord(Frame frame) =>
        RecordsValues ? _wf.Recordable!.Value.Steps.GetValueOrDefault(frame.Node) : null;

    private void RecordInputs(Frame frame, JsonObject? inputs)
    {
        foreach (var input in StepToRecord(frame)?.Inputs ?? [])
            if (input.Withheld) RecordValue(ActorRecordedValueKind.Input, input, frame, null);
            else if (inputs is not null && inputs.TryGetPropertyValue(input.Source, out var value))
                RecordValue(ActorRecordedValueKind.Input, input, frame, value);
    }

    private void RecordOutputs(Frame frame, JsonNode? result, Func<string, bool> missing)
    {
        foreach (var output in StepToRecord(frame)?.Outputs ?? [])
        {
            // An output the step did not produce is left out; one it produced as null is recorded as null.
            if (!missing(output.Source) && Values.TryPath(result, output.Source, out var value))
                RecordValue(ActorRecordedValueKind.Output, output, frame, value);
        }
    }

    private void RecordVariable(Frame frame, string name, JsonNode? value)
    {
        if (RecordsValues && _wf.Recordable!.Value.Variables.TryGetValue(name, out var variable))
            RecordValue(ActorRecordedValueKind.Variable, variable, frame, value);
    }

    private void RecordValue(ActorRecordedValueKind kind, RecordableValue recorded, Frame frame, JsonNode? value)
    {
        if (recorded.Withheld)
        {
            turn.RecordValue(new(kind, recorded.Key, frame.Id, ActorRecordedValueStatus.Withheld, 0, null, null));
            return;
        }

        var limits = options.ValueRecording!;
        var payload = JsonSerializer.SerializeToUtf8Bytes(value);
        if (payload.Length > Math.Min(limits.TurnBytes - _turnRecordedBytes, limits.RunBytes - _s.RecordedBytes))
        {
            turn.RecordValue(new(kind, recorded.Key, frame.Id, ActorRecordedValueStatus.TooLarge, payload.Length, null, null));
            return;
        }

        _turnRecordedBytes += payload.Length;
        _s.RecordedBytes += payload.Length;
        long? retention = turn.TestScopeId is not null ? null
            : (long)TimeSpan.FromDays(Math.Min(_wf.Recording!.RetentionDays ?? limits.RetentionDays, limits.RetentionDays)).TotalMilliseconds;
        turn.RecordValue(new(kind, recorded.Key, frame.Id, ActorRecordedValueStatus.Recorded, payload.Length, payload, retention));
    }
}
