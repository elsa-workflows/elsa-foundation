using Elsa.Workflows.Engine.Serving;
using System.Text.Json;
using System.Text.Json.Nodes;
using Elsa.Activities.Primitives.Activities;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Primitives.Models;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;
using static Elsa.Workflows.Engine.Hosting.Testing.Compiled;
using Contract = Elsa.Actors.Core;
using Native = Elsa.Workflows.Engine.Model;

namespace Elsa.Workflows.Engine.Hosting.Tests;

/// <summary>
/// Log (spec 1254) on an engine host. The installed .NET Log activity writes to the host's logging.
/// </summary>
public sealed class LogOnEngineTests
{
    private const string LogKey = LogEntries.LogKey;

    [Fact]
    public void Log_requires_its_installed_registration()
    {
        var refused = Assert.Throws<NativeMappingRefusedException>(() =>
            NativeExecutableMapper.Map(Executable(Node("log", LogKey)), EngineHostCapabilities.All, null));
        Assert.Equal("log", refused.Node);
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

        using var services = LogEntries.Services(entries);
        var declarations = new ServiceCollection();
        new Elsa.Activities.Primitives.ActivitiesPrimitivesFeature().ConfigureServices(declarations);
        using var module = declarations.BuildServiceProvider();
        var log = Assert.Single(module.GetServices<Elsa.Activities.ActivityRegistration>(), registration => registration.Descriptor.Type == LogKey);
        Assert.IsType<Log>(log.Create(services));
        var transition = await new RegisteredLeafInvocation().RunAsync(services, call with { ActivationRegistration = log },
            CancellationToken.None);

        Assert.Equal((Native.TransitionKind.Complete, "Done"), (transition.Kind, transition.Outcome));
        Assert.Empty(Assert.IsType<JsonObject>(transition.Result));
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
            InstalledActivityTests.Installed("log", Literal("message", "Acme order shipped", "String"), alias: LogKey, outcomes: ["Done"], extraInputs: [message], version: VersionOf(LogKey)),
            SetOutput("after", "after", Literal("value", "went on", "String")));
        var workflow = MapShipped(Executable(root));
        var entries = new LogEntries();

        var turn = await NativeTurn.StartAsync(workflow, new FixtureNativeOptions { RunRegisteredLeaf = new Hook(LogEntries.Runner(), LogEntries.Services(entries)).ExecuteAsync });

        Assert.Equal(Contract.ActorStatus.Finished, turn.Status);
        Assert.Equal("went on", turn.Output!["after"]!.GetValue<string>());
        var entry = Assert.Single(entries.All);
        Assert.Equal((LogLevel.Information, Log.DefaultCategory, "Acme order shipped"), (entry.Level, entry.Category, entry.Text));
    }

    private sealed class Hook(FixtureLeafInvocation runner, IServiceProvider services)
    {
        public ValueTask<Native.Transition> ExecuteAsync(Native.NativeHostedCall call, CancellationToken cancellationToken) =>
            runner.RunAsync(services, call, cancellationToken);
    }
}
