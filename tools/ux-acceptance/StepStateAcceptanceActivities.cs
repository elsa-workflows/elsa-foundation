using System.Text.Json;
using CShells.Features;
using Elsa.Activities;

namespace Elsa.Workbench.Acceptance;

// Compiled only by ElsaStepStateAcceptanceProbe=true. These are ordinary native activity bodies, not HTTP fixtures
// or substituted services: authoring, compilation, activation, checkpointing and inspection remain the source host's.
[Activity("Elsa.StepStateAcceptanceWriter", AccessesWorkflowState = true)]
public sealed class StepStateAcceptanceWriter(IActivityWorkflowState state) : Activity<ActivityUnit>
{
    [ActivityInput(DefaultValue = "complete")] public string Mode { get; set; } = "complete";

    protected override ValueTask<ActivityTransition> ExecuteAsync(ActivityExecutionContext context)
    {
        if (Mode == "clear")
        {
            if (state.CorrelationId != "order-42" || state.InstanceName != "Ready for review")
                throw new InvalidOperationException("Clearing requires a previously accepted identity.");
            state.CorrelationId = null;
            state.InstanceName = " ";
            return ValueTask.FromResult(Complete(ActivityUnit.Value));
        }
        state.SetOutput("Count", JsonSerializer.SerializeToElement(42));
        state.CorrelationId = "order-42";
        state.InstanceName = "Ready for review";
        return ValueTask.FromResult(Mode switch
        {
            "cancel" => Cancel("Review cancelled"),
            "fault" => Fault("test", "Review failed"),
            _ => Complete(ActivityUnit.Value)
        });
    }
}

[Activity("Elsa.StepStateAcceptanceProtectedWriter", AccessesWorkflowState = true)]
public sealed class StepStateAcceptanceProtectedWriter(IActivityWorkflowState state) : Activity<ActivityUnit>
{
    [ActivityInput(IsSensitive = true)] public string Secret { get; set; } = string.Empty;

    protected override ValueTask<ActivityTransition> ExecuteAsync(ActivityExecutionContext context)
    {
        state.SetOutput("ProtectedAttempt", JsonSerializer.SerializeToElement(Secret));
        state.CorrelationId = Secret;
        return ValueTask.FromResult(Complete(ActivityUnit.Value));
    }
}

[ShellFeature("StepStateAcceptanceProbe")]
public sealed class StepStateAcceptanceProbeFeature : IShellFeature
{
    public void ConfigureServices(IServiceCollection services) =>
        services.AddActivity<StepStateAcceptanceWriter>()
            .AddActivity<StepStateAcceptanceProtectedWriter>()
            .AddActivity<RegisteredStepStateAcceptanceProbe>();
}

[Activity("Elsa.RegisteredStepStateAcceptance", AccessesWorkflowState = true), ActivityOutcome("Done")]
public sealed class RegisteredStepStateAcceptanceProbe(IActivityWorkflowState state) : Activity<int>
{
    [ActivityInput] public string Mode { get; set; } = "write";

    protected override ValueTask<ActivityTransition> ExecuteAsync(ActivityExecutionContext context)
    {
        if (Mode == "read")
        {
            if (state.InstanceName != "Ready for review" || state.CorrelationId != "order-42" ||
                !state.TryGetOutput("Count", out var count) || count.GetInt32() != 42 ||
                !state.TryGetOutput("Total", out var total) || total.GetInt32() != 90)
                return ValueTask.FromResult(Fault("acceptance.state-mismatch", "Committed workflow state did not match the probe."));
            state.SetOutput("Reopened", JsonSerializer.SerializeToElement(true));
            return ValueTask.FromResult(Complete(count.GetInt32() + total.GetInt32()));
        }

        state.SetOutput("Count", JsonSerializer.SerializeToElement(42));
        state.SetOutput("Total", JsonSerializer.SerializeToElement(90));
        state.CorrelationId = "order-42";
        state.InstanceName = "Ready for review";
        if (Mode == "fault") return ValueTask.FromResult(Fault("acceptance.fault", "The probe deliberately faulted."));
        if (Mode == "refuse")
        {
            try { state.SetOutput(" ", default); }
            catch (InvalidOperationException) { }
        }
        return ValueTask.FromResult(Complete(42));
    }
}
