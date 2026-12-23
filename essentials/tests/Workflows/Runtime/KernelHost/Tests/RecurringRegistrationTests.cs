using System.Text.Json;
using Elsa.Activities.Runtime.Core.Models;
using Elsa.Activities.Scheduling;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static Elsa.Workflows.Runtime.KernelHost.Tests.Compiled;
using Activities = Elsa.Activities;
using Contract = Kernel.Foundation.Contracts;
using CronActivity = Elsa.Activities.Scheduling.Activities.Cron;
using Native = Kernel.Native;
using TimerActivity = Elsa.Activities.Scheduling.Activities.Timer;

namespace Elsa.Workflows.Runtime.KernelHost.Tests;

public sealed class RecurringRegistrationTests
{
    [Theory]
    [InlineData(Types.Timer, "Interval", "PT5S", "interval", "Kernel.Native.Timer")]
    [InlineData("Elsa.Cron", "Expression", "*/2 * * * * *", "expression", "Kernel.Native.Cron")]
    public async Task Removing_the_legacy_declaration_without_frame_metadata_refuses_a_saved_incident(
        string type, string input, string literal, string result, string historicalFrameType)
    {
        using var provider = Services(KernelHostCapabilities.All);
        using var scope = provider.CreateScope();
        var registry = scope.ServiceProvider.GetRequiredService<Activities.IActivityRegistry>();
        var installed = Assert.Single(registry.All, item => item.Descriptor.Type == type);
        var executable = Executable(Node("trigger", type, [Literal(input, literal, "String")]));
        var previous = NativeExecutableMapper.Map(executable, KernelHostCapabilities.All, null, activityRegistry: registry);
        previous.InterventionRequested = true;
        var oldHost = new Native.NativeExecutionModel(new Native.WorkflowRegistry().Add(previous), new Native.NativeExecutionOptions
        {
            RunRegisteredLeaf = static (_, _) => ValueTask.FromResult(new Native.Transition(Native.TransitionKind.Fault,
                Fault: new Native.ActivityFault("recurrence.probe", "Hold the existing leaf frame.")))
        });
        var committed = await NativeTurn.StartAsync(oldHost, previous);
        Assert.Equal(Contract.ActorStatus.Running, committed.Status);
        var frame = Assert.Single(committed.Native.Frames.Values);
        Assert.Equal(historicalFrameType, frame.ActivityType);
        Assert.Equal(literal, frame.RecoveryInputs![input]!.GetValue<string>());
        var incident = Assert.IsType<Native.NativeIntervention>(frame.Intervention);
        Assert.Empty(committed.Native.Waits);

        var retry = new Native.NativeRetry("retry-start", frame.Id, incident.Id, "Read the original frame and rerun its pinned input.");
        var message = new Contract.Message("retry-start", Native.NativeRetry.Kind, JsonSerializer.Serialize(retry));
        var calls = new List<Native.NativeHostedCall>();
        var runner = new RegisteredLeafInvocation();
        Native.NativeExecutionModel Reopen(Native.Workflow workflow) =>
            new(new Native.WorkflowRegistry().Add(workflow), new Native.NativeExecutionOptions
            {
                RunRegisteredLeaf = (call, token) =>
                {
                    calls.Add(call);
                    return runner.RunInScopeAsync(provider.CreateAsyncScope(), call, token, appliesConnections: false);
                }
            });

        var oldReopened = Reopen(previous);
        var accepted = await committed.DeliverAsync(oldReopened, message);
        Assert.Equal(Contract.ActorStatus.Running, accepted.Status);
        Assert.Equal(frame.Id, Assert.Single(accepted.Native.Retries!).Value.Source.Id);
        Assert.Empty(calls);
        var ordinary = await accepted.ResumeAsync(oldReopened);
        Assert.Equal(Contract.ActorStatus.Finished, ordinary.Status);
        Assert.Equal(literal, ordinary.Native.Results["trigger"]![result]!.GetValue<string>());
        Assert.Null(Assert.Single(calls).WaitCallback);

        calls.Clear();
        var exactType = type == Types.Timer ? typeof(TimerActivity) : typeof(CronActivity);
        var plain = new Activities.ActivityRegistration(exactType, installed.Descriptor, installed.Create);
        var directRegistry = new Activities.ActivityRegistry([plain]);
        var direct = NativeExecutableMapper.Map(executable, KernelHostCapabilities.All, null, activityRegistry: directRegistry);
        direct.InterventionRequested = true;
        var refused = await committed.DeliverAsync(Reopen(direct), message);
        Assert.Equal(Contract.ActorStatus.Faulted, refused.Status);
        Assert.Equal("native.recovery-material-changed", refused.SubStatus);
        Assert.Empty(calls);
    }

    private static ServiceProvider Services(KernelHostCapabilities capabilities)
    {
        var services = new ServiceCollection();
        services.AddSingleton<IRuntimeActivityCapabilities>(capabilities);
        new WorkflowsRuntimeKernelFeature().ConfigureServices(services);
        new KernelActivitiesSchedulingFeature().ConfigureServices(services);
        return services.BuildServiceProvider();
    }
}
