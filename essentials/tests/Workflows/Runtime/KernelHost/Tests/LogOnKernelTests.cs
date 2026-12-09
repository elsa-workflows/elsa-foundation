using System.Text.Json;
using System.Text.Json.Nodes;
using Elsa.Activities.Primitives.Activities;
using Elsa.Activities.Runtime.Core.Models;
using Elsa.Primitives.Models;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;
using static Elsa.Workflows.Runtime.KernelHost.Tests.Compiled;
using Contract = Kernel.Foundation.Contracts;
using Native = Kernel.Native;

namespace Elsa.Workflows.Runtime.KernelHost.Tests;

/// <summary>
/// Log (spec 1254) on a kernel host. The kernel catalog does not refuse it, and the host runs the one .NET Log activity
/// as an installed activity, which writes to the host's logging.
/// </summary>
public sealed class LogOnKernelTests
{
    private const string LogKey = LogEntries.LogKey;

    [Fact]
    public void The_kernel_catalog_leaves_Log_to_the_host()
    {
        Assert.Equal(LogKey, typeof(Log).FullName);
        Assert.DoesNotContain(LogKey, Native.NativeActivityCatalog.Unsupported);
        Assert.DoesNotContain(LogKey, Native.NativeActivityCatalog.Supported.Keys);
        Assert.False(Native.NativeActivityCatalog.IsBuiltIn(LogKey));
    }

    [Fact]
    public async Task Log_writes_its_entry_to_the_host_s_logging()
    {
        var entries = new LogEntries();
        var call = new Native.NativeHostedCall(LogKey, new JsonObject
        {
            ["message"] = "Acme order {OrderId} failed",
            // Publishing keeps the authored value, so the level arrives as the name Studio offers.
            ["level"] = "Error",
            ["category"] = "Acme.Orders",
            ["arguments"] = new JsonObject { ["OrderId"] = 42 },
            ["attributes"] = new JsonObject { ["AcmeTenant"] = "north" },
        }, "instance-1", "frame-1", "log", 0, "effect-1");

        var transition = await LogEntries.Runner().RunAsync(LogEntries.Services(entries), call, CancellationToken.None);

        Assert.Equal(Native.TransitionKind.Complete, transition.Kind);
        var entry = Assert.Single(entries.All);
        Assert.Equal((LogLevel.Error, "Acme.Orders", "Acme order 42 failed"), (entry.Level, entry.Category, entry.Text));
        Assert.Equal("north", entry.Scope["AcmeTenant"]);
        Assert.Equal("instance-1", entry.Scope[Log.WorkflowInstanceIdAttribute]);
    }

    [Fact]
    public async Task A_mapped_workflow_runs_its_Log_step_and_goes_on()
    {
        var message = new ActivityInputContract("message", "Message", new ValueTypeDescriptor("String"), false, true, false, null, ActivityValuePolicy.Default);
        var root = Sequence("root",
            InstalledActivityTests.Installed("log", Literal("message", "Acme order shipped", "String"), alias: LogKey, outcomes: ["Done"], extraInputs: [message]),
            SetOutput("after", "after", Literal("value", "went on", "String")));
        var workflow = NativeExecutableMapper.Map(Executable(root));
        var entries = new LogEntries();

        var turn = await NativeTurn.StartAsync(workflow, new Native.NativeExecutionOptions { HostedActivities = new Hook(LogEntries.Runner(), LogEntries.Services(entries)) });

        Assert.Equal(Contract.ActorStatus.Finished, turn.Status);
        Assert.Equal("went on", turn.Output!["after"]!.GetValue<string>());
        var entry = Assert.Single(entries.All);
        Assert.Equal((LogLevel.Information, Log.DefaultCategory, "Acme order shipped"), (entry.Level, entry.Category, entry.Text));
    }

    private sealed class Hook(InstalledActivities runner, IServiceProvider services) : Native.INativeHostedActivities
    {
        public ValueTask<Native.Transition> ExecuteAsync(Native.NativeHostedCall call, CancellationToken cancellationToken) =>
            runner.RunAsync(services, call, cancellationToken);
    }
}
