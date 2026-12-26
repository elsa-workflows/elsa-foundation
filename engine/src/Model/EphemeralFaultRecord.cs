using Contract = Elsa.Workflows.Engine.Contracts;

namespace Elsa.Workflows.Engine.Model;

internal sealed partial class Burst
{
    internal const string WithheldFaultCode = "workflow.fault.withheld";
    private const string WithheldText = "The workflow uses a sensitive value, so an Ephemeral run does not save this message. Run the workflow as a test to see it.";

    // A test run is always saved whole.
    private bool SavesOnlyItsFault => _s.Mode == Modes.Ephemeral && turn.TestScopeId is null;

    /// <summary>
    /// A faulted Ephemeral run is saved so that it can be looked up (ADR 0099). Its author may have chosen the mode to keep data
    /// out of the database, so the record holds which steps ran and why the run faulted, and none of the run's values.
    /// </summary>
    private bool KeepOnlyFault()
    {
        if (_status != Contract.ActorStatus.Faulted || !SavesOnlyItsFault) return false;
        if (_s.CorrelationId is not null) turn.SetLabel(NativeLabels.CorrelationId, null);
        if (_s.InstanceName is not null) turn.SetLabel(NativeLabels.InstanceName, null);
        // A module whose event resumed the run, such as a user task, still asks for the receipt after the run has ended.
        turn.State = new() { Mode = _s.Mode, Started = _s.Started, Next = _s.Next, RegisteredWaitReceipts = _s.RegisteredWaitReceipts };
        return true;
    }

    // The text of a fault, a warning or an outcome can repeat a value, and the step that reports it need not be the one that
    // used the value. So one sensitive value in a workflow withholds the text of all its steps.
    private bool WithholdsText => SavesOnlyItsFault && _wf.Recordable?.Value.HoldsWithheld == true;

    private ActivityFault WithoutSensitiveText(Frame frame, ActivityFault fault)
    {
        if (!WithholdsText) return fault;
        var computesCode = _wf.Recordable!.Value.Steps.TryGetValue(frame.Node, out var step) &&
            step.Inputs.Any(input => input.Withheld && string.Equals(input.Key, nameof(fault.Code), StringComparison.OrdinalIgnoreCase));
        return new(computesCode ? WithheldFaultCode : fault.Code, WithheldText);
    }

    private NativeWarning WithoutSensitiveText(NativeWarning warning) =>
        WithholdsText ? new(warning.Code, WithheldText, warning.Information) : warning;

    private IReadOnlyList<string>? WithoutSensitiveText(IReadOnlyList<string> outcomes) => WithholdsText ? null : outcomes;
}
