using System.Text.Json;
using CShells.Features;
using Elsa.Activities.Runtime.Core.Attributes;
using Elsa.Activities.Runtime.Core.Models;
using Registered = Elsa.Activities;

namespace Elsa.Workbench.Acceptance;

// Compiled only by ElsaStepStateAcceptanceProbe=true. These are ordinary native activity bodies, not HTTP fixtures
// or substituted services: authoring, compilation, activation, checkpointing and inspection remain the source host's.
[Activity("Elsa.StepStateAcceptanceWriter"), AccessesWorkflowState]
public sealed class StepStateAcceptanceWriter : Activity<ActivityUnit>
{
    [ActivityInput(DefaultValue = "complete")] public string Mode { get; set; } = "complete";
    protected override ValueTask<ActivityTransition<ActivityUnit>> ExecuteAsync(ActivityExecutionContext context)
    {
        if (Mode == "clear")
        {
            if (context.WorkflowState.CorrelationId != "order-42" || context.WorkflowState.InstanceName != "Ready for review")
                throw new InvalidOperationException("Clearing requires a previously accepted identity.");
            context.WorkflowState.CorrelationId = null;
            context.WorkflowState.InstanceName = " ";
            return ValueTask.FromResult(ActivityTransition.Complete(ActivityUnit.Value));
        }
        context.WorkflowState.SetOutput("Count", JsonSerializer.SerializeToElement(42));
        context.WorkflowState.CorrelationId = "order-42";
        context.WorkflowState.InstanceName = "Ready for review";
        return ValueTask.FromResult(Mode switch
        {
            "cancel" => ActivityTransition.Cancel<ActivityUnit>("Review cancelled"),
            "fault" => ActivityTransition.Fault<ActivityUnit>(new ActivityFault("test", "Review failed")),
            _ => ActivityTransition.Complete(ActivityUnit.Value)
        });
    }
}

[Activity("Elsa.StepStateAcceptanceProtectedWriter"), AccessesWorkflowState]
public sealed class StepStateAcceptanceProtectedWriter : Activity<ActivityUnit>
{
    [ActivityInput(IsSensitive = true)] public string Secret { get; set; } = string.Empty;
    protected override ValueTask<ActivityTransition<ActivityUnit>> ExecuteAsync(ActivityExecutionContext context)
    {
        context.WorkflowState.SetOutput("ProtectedAttempt", JsonSerializer.SerializeToElement(Secret));
        context.WorkflowState.CorrelationId = Secret;
        return ValueTask.FromResult(ActivityTransition.Complete(ActivityUnit.Value));
    }
}

[ShellFeature("StepStateAcceptanceProbe")]
public sealed class StepStateAcceptanceProbeFeature : IShellFeature
{
    public void ConfigureServices(IServiceCollection services)
    {
        services.AddSingleton(new RuntimeActivityRegistration(typeof(StepStateAcceptanceWriter)));
        services.AddSingleton(new RuntimeActivityRegistration(typeof(StepStateAcceptanceProtectedWriter)));
        Registered.ActivityServiceCollectionExtensions.AddActivity<RegisteredStepStateAcceptanceProbe>(services);
    }
}

[Registered.Activity("Elsa.RegisteredStepStateAcceptance", AccessesWorkflowState = true), Registered.ActivityOutcome("Done")]
public sealed class RegisteredStepStateAcceptanceProbe(Registered.IActivityWorkflowState state) : Registered.Activity<int>
{
    [Registered.ActivityInput] public string Mode { get; set; } = "write";

    protected override ValueTask<Registered.ActivityTransition> ExecuteAsync(Registered.ActivityExecutionContext context)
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
