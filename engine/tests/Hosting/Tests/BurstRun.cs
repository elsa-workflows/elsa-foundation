using Elsa.Workflows.Engine.Serving;
using System.Text.Json;
using System.Text.Json.Nodes;
using Elsa.Activities;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Engine.Hosting;
using Elsa.Workflows.Runtime.Services.Values;
using Elsa.Workflows.Engine.Model;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static Elsa.Workflows.Engine.Hosting.TestSupport.Compiled;
using Contract = Elsa.Workflows.Engine.Contracts;

namespace Elsa.Workflows.Engine.Hosting.Tests;

/// <summary>A run of one compiled workflow, taken from burst to burst with every committed state kept.</summary>
internal sealed class BurstRun(WorkflowExecutable executable, NativeExecutionModel model, StringWriter console, NativeTurn turn)
{
    /// <summary>How a run is started, where a test needs other than the usual.</summary>
    public sealed record Options
    {
        public PersistenceMode? Mode { get; init; }
        public int ActivitiesPerTurn { get; init; } = 1000;
        public JsonObject? Input { get; init; }
        public WorkflowDeclaredInput[] Inputs { get; init; } = [];
        public Dictionary<string, string>? OutputDrivers { get; init; }
        public bool TestsPublishedActivity { get; init; }
        public IRuntimeDurableValueStorageDriver[] Drivers { get; init; } = [];
        public INativeExpressions? Expressions { get; init; }
    }

    public WorkflowExecutable Executable { get; } = executable;

    /// <summary>Each state a checkpoint stored, as JSON.</summary>
    public List<string> Checkpoints { get; } = [JsonSerializer.Serialize(turn.Native)];

    /// <summary>What the run wrote to the console.</summary>
    public string[] Lines => console.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);

    public NativeTurn Turn { get; private set; } = turn;

    public static Task<BurstRun> StartAsync(string mode, ExecutableNode root, params RuntimeVariableDeclaration[] variables) =>
        StartAsync(mode, new Options(), root, variables);

    public static async Task<BurstRun> StartAsync(string mode, Options options, ExecutableNode root, params RuntimeVariableDeclaration[] variables)
    {
        var executable = Compile(options, root, variables);
        var workflow = Map(options, executable);
        var console = new StringWriter();
        var drivers = new RuntimeDurableValueStorageDriverRegistry(options.Drivers);
        var model = new NativeExecutionModel(new WorkflowRegistry().Add(workflow), new FixtureNativeOptions
        {
            ConsoleOutput = console,
            MaxActivitiesPerTurn = options.ActivitiesPerTurn,
            ValueStorage = new HostValueStorage(drivers),
            Expressions = options.Expressions,
            ValidateGraphOutput = MappedRunTests.GraphOutputOptions().ValidateGraphOutput,
            HostedComposites = new InstalledComposites(new ServiceCollection().AddSingleton(Registry).BuildServiceProvider()
                .GetRequiredService<IServiceScopeFactory>())
        });
        var run = new BurstRun(executable, model, console, await NativeTurn.StartAsync(model, workflow, options.Input, mode,
            testScopeId: options.TestsPublishedActivity ? "test-1" : null));
        await run.FinishBurstAsync();
        return run;
    }

    public static WorkflowExecutable Compile(Options options, ExecutableNode root, params RuntimeVariableDeclaration[] variables)
    {
        var plain = Compiled.Executable(root, variables);
        return new WorkflowExecutable(plain.Identity, root, plain.CreatedAt,
            options.TestsPublishedActivity ? new Dictionary<string, string> { ["runtime.scope"] = IPublishedActivityTestRunReader.ExecutableScope } : plain.CompatibilityMetadata,
            new WorkflowExecutableInputContract(WorkflowExecutableInputContract.CurrentVersion, options.Inputs), dependencies: null,
            runtimeRequirements: null, storageDriverRequirements: null, plain.IncidentStrategy, options.Mode, variables, valuePolicies: null,
            options.OutputDrivers);
    }

    public static Workflow Map(Options options, WorkflowExecutable executable) =>
        NativeExecutableMapper.Map(executable,
            EngineHostCapabilities.All with { HasStorageDriver = key => options.Drivers.Any(driver => driver.DriverKey == key) },
            definition: null, activityRegistry: Registry);

    /// <summary>Delivers the event the run waits for, and runs its next burst to its end.</summary>
    public async Task<NativeTurn> ResumeWaitAsync(bool restarts = false, string? payload = null)
    {
        Assert.Single(Turn.Native.Waits);
        if (restarts) Turn.LoseMemory();
        Take(await Turn.DeliverAsync(model, new Contract.Message("event-1", NativeKinds.Resume, JsonSerializer.Serialize(new ResumeStimulus("acme.paid", payload)))));
        await FinishBurstAsync();
        return Turn;
    }

    // The host's own Sequence, which declares variables; the fixtures' stand-in does not.
    private static IActivityRegistry Registry { get; } = new EngineActivityRegistry(
    [
        .. FixtureActivityRegistry(EngineHostCapabilities.All).All.Where(fixture => fixture.Descriptor.Type != Types.Sequence),
        .. new ServiceCollection().AddActivity<Elsa.Activities.Sequence.Activities.Sequence>().BuildServiceProvider().GetRequiredService<IActivityRegistry>().All
    ], []);

    private async Task FinishBurstAsync()
    {
        while (Turn.Status == Contract.ActorStatus.Running && Turn.Sent.Any(sent => sent.Message.Kind == NativeKinds.Continue))
            Take(await Turn.ResumeAsync(model));
    }

    private void Take(NativeTurn next)
    {
        Turn = next;
        Checkpoints.Add(JsonSerializer.Serialize(next.Native));
    }
}
