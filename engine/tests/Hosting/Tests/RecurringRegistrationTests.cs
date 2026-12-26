using Elsa.Workflows.Engine.Serving;
using System.Text.Json;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Activities.Scheduling;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static Elsa.Workflows.Engine.Hosting.TestSupport.Compiled;
using Activities = Elsa.Activities;
using Contract = Elsa.Workflows.Engine.Contracts;
using CronActivity = Elsa.Activities.Scheduling.Activities.Cron;
using Native = Elsa.Workflows.Engine.Model;
using TimerActivity = Elsa.Activities.Scheduling.Activities.Timer;

namespace Elsa.Workflows.Engine.Hosting.Tests;

public sealed class RecurringRegistrationTests
{
    [Theory]
    [InlineData(Types.Timer, "Interval", "PT5S", "interval")]
    [InlineData("Elsa.Cron", "Expression", "*/2 * * * * *", "expression")]
    public async Task The_registration_runs_as_a_leaf(
        string type, string input, string literal, string result)
    {
        using var provider = Services(KernelHostCapabilities.All);
        using var scope = provider.CreateScope();
        var registry = scope.ServiceProvider.GetRequiredService<Activities.IActivityRegistry>();
        var installed = Assert.Single(registry.All, item => item.Descriptor.Type == type);
        var exactType = type == Types.Timer ? typeof(TimerActivity) : typeof(CronActivity);
        Assert.Null(installed.KeyPrefix);
        Assert.Equal(exactType, installed.ImplementationType);
        var executable = Executable(Node("trigger", type, [Literal(input, literal, "String")]));
        var workflow = NativeExecutableMapper.Map(executable, KernelHostCapabilities.All, null, activityRegistry: registry);
        Assert.False(workflow.Root.Hosted!.Waiting);
        var calls = new List<Native.NativeHostedCall>();
        var runner = new RegisteredLeafInvocation();

        var finished = await NativeTurn.StartAsync(workflow, new Native.NativeExecutionOptions
        {
            RunRegisteredLeaf = (call, token) =>
            {
                calls.Add(call);
                return runner.RunInScopeAsync(provider.CreateAsyncScope(), call, token, appliesConnections: false);
            }
        });
        Assert.Equal(Contract.ActorStatus.Finished, finished.Status);
        Assert.Equal(literal, finished.Native.Results["trigger"]![result]!.GetValue<string>());
        Assert.Empty(finished.Native.Waits);
        Assert.Empty(finished.Sent);
        Assert.Null(Assert.Single(calls).WaitCallback);
    }

    private static ServiceProvider Services(KernelHostCapabilities capabilities)
    {
        var services = new ServiceCollection();
        services.AddSingleton(capabilities.ForActivities);
        new WorkflowsRuntimeKernelFeature().ConfigureServices(services);
        new KernelActivitiesSchedulingFeature().ConfigureServices(services);
        return services.BuildServiceProvider();
    }
}
