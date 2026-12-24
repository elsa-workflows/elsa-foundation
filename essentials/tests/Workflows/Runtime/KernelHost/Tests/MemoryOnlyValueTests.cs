using System.Text.Json;
using Elsa.Workflows.Runtime.Core.Constants;
using Elsa.Workflows.Runtime.Core.Models;
using Kernel.Native;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static Elsa.Workflows.Runtime.KernelHost.Tests.Compiled;
using Contract = Kernel.Foundation.Contracts;

namespace Elsa.Workflows.Runtime.KernelHost.Tests;

/// <summary>
/// #7141: a memory-only variable holds its value for one burst. A checkpoint inside the burst keeps it; once the workflow
/// waits, or the process loses it, the next burst starts from the declared default. No checkpoint holds the value.
/// </summary>
public sealed class MemoryOnlyValueTests
{
    private const string Memory = WellKnownRuntimeDurableValueStorageDrivers.Memory;

    [Theory]
    [InlineData(Modes.Balanced, false)]
    [InlineData(Modes.Balanced, true)]
    [InlineData(Modes.Durable, false)]
    [InlineData(Modes.Durable, true)]
    public async Task A_value_lasts_through_its_burst_and_the_next_burst_starts_from_the_default(string mode, bool restarts)
    {
        var run = await Run.StartAsync(mode, Sequence("root",
                Set("assign", "total", Literal("value", 15, "Int32")),
                SetOutput("before", "before", VariableRead("value", "total")),
                Wait(),
                SetOutput("after", "after", VariableRead("value", "total"))),
            StoredVariable(Memory, "total", "Total", 0, "Int32"));

        var finished = await run.ResumeWaitAsync(restarts);

        Assert.Equal(15, finished.Output!["before"]!.GetValue<int>());
        Assert.Equal(0, finished.Output["after"]!.GetValue<int>());
    }

    [Fact]
    public async Task A_burst_that_takes_more_than_one_turn_keeps_the_value()
    {
        var run = await Run.StartAsync(Modes.Balanced, 1, Sequence("root",
                Set("assign", "total", Literal("value", 15, "Int32")),
                WriteLine("between", Literal("text", "between")),
                SetOutput("after", "after", VariableRead("value", "total"))),
            StoredVariable(Memory, "total", "Total", 0, "Int32"));

        Assert.True(run.Checkpoints.Count > 1);
        Assert.Equal(15, run.Turn.Output!["after"]!.GetValue<int>());
    }

    [Theory]
    [InlineData(Modes.Balanced)]
    [InlineData(Modes.Durable)]
    public async Task No_checkpoint_holds_a_value_that_an_activity_produced_and_a_later_step_read(string mode)
    {
        const string canary = "canary-7141";
        var run = await Run.StartAsync(mode, Sequence("root",
                Node("wait", Types.Event, [Literal("EventName", "acme.paid", "String")], captures: [Capture("Payload", "Card")],
                    metadata: Strict),
                WriteLine("read", VariableRead("text", "card")),
                WriteLine("read-result", Result("text", "wait", "Payload")),
                Node("wait-again", Types.Event, [VariableRead("EventName", "next")])),
            StoredVariable(Memory, "card", "Card", "none", "String"), Variable("next", "Next", "acme.paid", "String"));

        await run.ResumeWaitAsync(payload: canary);

        Assert.Equal([canary, canary], run.Lines);
        Assert.All(run.Checkpoints, checkpoint => Assert.DoesNotContain(canary, checkpoint, StringComparison.Ordinal));
        Assert.All(run.Checkpoints, checkpoint => Assert.DoesNotContain("\"Card\"", checkpoint, StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_strict_step_that_waits_leaves_no_copy_of_the_value_it_read()
    {
        // A strict step keeps what it read, to tell later whether another step replaced it (spec 1221 FR-012).
        const string canary = "canary-7141";
        var run = await Run.StartAsync(Modes.Balanced, Sequence("root",
                Set("assign", "card", Literal("value", new { listensTo = "acme.paid", number = canary })),
                Node("wait", Types.Event, [VariableMember("EventName", "card", "listensTo")], captures: [Capture("Payload", "Card")], metadata: Strict)),
            StoredVariable(Memory, "card", "Card", new { listensTo = "acme.paid" }));

        Assert.All(run.Checkpoints, checkpoint => Assert.DoesNotContain(canary, checkpoint, StringComparison.Ordinal));
        Assert.Equal(Contract.ActorStatus.Finished, (await run.ResumeWaitAsync(payload: "paid")).Status);
    }

    [Theory]
    [InlineData(Modes.Balanced)]
    [InlineData(Modes.Durable)]
    public async Task A_container_variable_follows_the_same_rule(string mode)
    {
        var structure = Structure("elsa.sequence.structure", new { activities = new[] { "assign", "before", "wait", "after" } }) with
        {
            ScopeDeclarations = [StoredVariable(Memory, "local", "Local", 0, "Int32")]
        };
        var run = await Run.StartAsync(mode, Node("scope", Types.Sequence, structure: structure, slots: [Slot("Sequence.Activities",
            Intrinsic("assign", WorkflowIntrinsicKind.Set, new RuntimeVariableReference("local", "scope"), Literal(WorkflowIntrinsicInputKeys.Value, 15, "Int32")),
            SetOutput("before", "before", VariableRead("value", "local", "scope")),
            Wait(),
            SetOutput("after", "after", VariableRead("value", "local", "scope")))]));

        var finished = await run.ResumeWaitAsync();

        Assert.Equal(15, finished.Output!["before"]!.GetValue<int>());
        Assert.Equal(0, finished.Output["after"]!.GetValue<int>());
    }

    [Theory]
    [InlineData(Modes.Balanced)]
    [InlineData(Modes.Durable)]
    public async Task A_reusable_activitys_input_and_variable_start_the_next_burst_from_their_own_defaults(string mode)
    {
        // The input is bound to 715 and its default is 5. The variable's initial value is the input, and the body assigns
        // the variable to the output after the wait.
        var run = await Run.StartAsync(mode, Sequence("root",
                MappingStructureTests.Graph("approve", out _, inner: Wait(), inputDriver: Memory, variableDriver: Memory, amount: Literal("amount", 715, "Int32")),
                SetOutput("after", "after", VariableRead("value", "v-out"))),
            Variable("v-out", "out"));

        Assert.DoesNotContain("715", run.Checkpoints[^1], StringComparison.Ordinal);
        Assert.Equal(5, (await run.ResumeWaitAsync()).Output!["after"]!.GetValue<int>());
    }

    [Fact]
    public async Task A_reusable_activitys_output_lasts_for_its_burst_only()
    {
        var run = await Run.StartAsync(Modes.Durable, Sequence("root",
                MappingStructureTests.Graph("approve", out _, outputDriver: Memory, amount: Literal("amount", 715, "Int32")),
                SetOutput("before", "before", Result("value", "approve", "result")),
                Wait(),
                SetOutput("after", "after", Result("value", "approve", "result"))),
            StoredVariable(Memory, "v-out", "out"));

        var finished = await run.ResumeWaitAsync();

        Assert.Equal(715, finished.Output!["before"]!.GetValue<int>());
        Assert.Null(finished.Output["after"]);
    }

    private static readonly IReadOnlyDictionary<string, string> Strict =
        new Dictionary<string, string> { [RuntimeMetadataKeys.LostUpdateMode] = RuntimeMetadataKeys.LostUpdateModeFault };

    private static ExecutableNode Wait() => Node("wait", Types.Event, [Literal("EventName", "acme.paid", "String")]);

    /// <summary>A run of one compiled workflow, taken from burst to burst with every committed state kept.</summary>
    private sealed class Run(NativeExecutionModel model, StringWriter console, NativeTurn turn)
    {
        /// <summary>Each state a checkpoint stored, as JSON.</summary>
        public List<string> Checkpoints { get; } = [JsonSerializer.Serialize(turn.Native)];

        /// <summary>What the run wrote to the console.</summary>
        public string[] Lines => console.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);

        public NativeTurn Turn { get; private set; } = turn;

        public static async Task<Run> StartAsync(string mode, ExecutableNode root, params RuntimeVariableDeclaration[] variables) =>
            await StartAsync(mode, 1000, root, variables);

        public static async Task<Run> StartAsync(string mode, int activitiesPerTurn, ExecutableNode root, params RuntimeVariableDeclaration[] variables)
        {
            var executable = Executable(root, variables);
            // The host's own Sequence, which declares variables; the fixtures' stand-in does not.
            var fixtures = FixtureActivityRegistry(KernelHostCapabilities.All).All.Where(fixture => fixture.Descriptor.Type != Types.Sequence);
            var sequence = new LegacyActivitySource([new(typeof(Elsa.Activities.Sequence.Activities.Sequence))], PrimitiveServices).Activities();
            Elsa.Activities.IActivityRegistry registry = new KernelActivityRegistry([.. fixtures, .. sequence], []);
            var workflow = NativeExecutableMapper.Map(executable, KernelHostCapabilities.All, definition: null, activityRegistry: registry);
            var console = new StringWriter();
            var model = new NativeExecutionModel(new WorkflowRegistry().Add(workflow), new FixtureNativeOptions
            {
                ConsoleOutput = console,
                MaxActivitiesPerTurn = activitiesPerTurn,
                ValidateGraphOutput = MappedRunTests.GraphOutputOptions().ValidateGraphOutput,
                HostedComposites = new InstalledComposites(new ServiceCollection().AddSingleton(registry).BuildServiceProvider()
                    .GetRequiredService<IServiceScopeFactory>())
            });
            var run = new Run(model, console, await NativeTurn.StartAsync(model, workflow, mode: mode));
            await run.FinishBurstAsync();
            return run;
        }

        /// <summary>Delivers the event the run waits for, and runs its next burst to its end.</summary>
        public async Task<NativeTurn> ResumeWaitAsync(bool restarts = false, string? payload = null)
        {
            Assert.Single(Turn.Native.Waits);
            if (restarts) Turn.LoseMemory();
            Take(await Turn.DeliverAsync(model, new Contract.Message("event-1", NativeKinds.Resume, JsonSerializer.Serialize(new ResumeStimulus("acme.paid", payload)))));
            await FinishBurstAsync();
            return Turn;
        }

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
}
