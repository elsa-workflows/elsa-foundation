using System.Text.Json;
using System.Text.Json.Nodes;
using Elsa.Workflows.Runtime.Core.Models;
using Kernel.Native;
using Xunit;
using static Elsa.Workflows.Runtime.KernelHost.Tests.Compiled;
using Contract = Kernel.Foundation.Contracts;

namespace Elsa.Workflows.Runtime.KernelHost.Tests;

/// <summary>
/// A saved instance whose workflow changed so that it can no longer run what it saved ends Faulted once, in the turn that
/// delivers to it, with the changed-material message, rather than throw on every delivery.
/// </summary>
public sealed class SavedStateMismatchKernelTests
{
    [Fact]
    public async Task A_waiting_step_whose_node_became_a_leaf_ends_the_run_faulted_once()
    {
        // acme.import-orders waits for the warehouse; the workflow then replaces that wait with a log line.
        var turn = await DeliverAfterChangeAsync(
            Sequence("root", Warehouse(), WriteLine("after", Literal("text", "Imported."))),
            Sequence("root", WriteLine("warehouse", Literal("text", "No wait any more.")), WriteLine("after", Literal("text", "Imported."))));

        AssertEndedOnce(turn, "warehouse");
    }

    [Fact]
    public async Task A_waiting_step_whose_parent_node_was_removed_ends_the_run_faulted_once()
    {
        // The wait sat in a stage the workflow then removed; the wait itself is still in the workflow.
        var turn = await DeliverAfterChangeAsync(
            Sequence("root", Sequence("stage", Warehouse()), WriteLine("after", Literal("text", "Imported."))),
            Sequence("root", Warehouse(), WriteLine("after", Literal("text", "Imported."))));

        AssertEndedOnce(turn, "stage");
    }

    [Fact]
    public async Task A_retry_in_the_mismatching_turn_is_answered()
    {
        // An operator retries in the same delivery: the run has ended, so the retry is answered as not eligible.
        var retry = new Contract.Message("retry-1", NativeRetry.Kind, JsonSerializer.Serialize(new NativeRetry("operator-1", "f2", "i1", "dependency repaired")));
        var turn = await DeliverAfterChangeAsync(
            Sequence("root", Warehouse(), WriteLine("after", Literal("text", "Imported."))),
            Sequence("root", WriteLine("warehouse", Literal("text", "No wait any more.")), WriteLine("after", Literal("text", "Imported."))), retry);

        AssertEndedOnce(turn, "warehouse");
        Assert.Contains(turn.Recorded, entry => entry.ValueKind == JsonValueKind.String && entry.GetString() == "recovery:operator-1:NotEligible:");
    }

    [Fact]
    public async Task A_waiting_step_moved_out_of_a_stage_that_still_exists_ends_the_run_faulted_once()
    {
        // The stage stays; the wait now sits after it, so the stage would hear of a child it no longer has.
        var turn = await DeliverAfterChangeAsync(
            Sequence("root", Sequence("stage", Warehouse(), WriteLine("noted", Literal("text", "Noted."))), WriteLine("after", Literal("text", "Imported."))),
            Sequence("root", Sequence("stage", WriteLine("noted", Literal("text", "Noted."))), Warehouse(), WriteLine("after", Literal("text", "Imported."))));

        AssertEndedOnce(turn, "warehouse");
    }

    [Fact]
    public async Task A_waiting_step_now_of_another_type_of_the_same_kind_ends_the_run_faulted_once()
    {
        // An event wait replaced by a delay under the same id: both wait and resume, but the saved state is the event's.
        var turn = await DeliverAfterChangeAsync(
            Sequence("root", Warehouse(), WriteLine("after", Literal("text", "Imported."))),
            Sequence("root", Node("warehouse", Types.Delay, [Literal("Duration", "00:00:05", "TimeSpan")]), WriteLine("after", Literal("text", "Imported."))));

        AssertEndedOnce(turn, "warehouse");
    }

    [Fact]
    public async Task A_job_wait_whose_node_no_longer_runs_as_a_job_ends_the_run_faulted_once()
    {
        // Saved before frames recorded their type, so only the wait's kind tells: a job wait on what is now an event.
        var turn = await DeliverAfterChangeAsync(
            Sequence("root", SendHttp("call", [Literal("Url", "https://partner.example", "Uri")]), WriteLine("after", Literal("text", "Sent."))),
            Sequence("root", Node("call", Types.Event, [Literal("EventName", "acme.partner.ready", "String")]), WriteLine("after", Literal("text", "Sent."))),
            SavedWithoutTypes);

        AssertEndedOnce(turn, "call");
    }

    [Fact]
    public async Task A_frame_with_children_whose_node_is_no_longer_a_composite_ends_the_run_faulted_once()
    {
        // The stage became a wait of its own; the step that waited in it now sits at the top. The stage comes first.
        var turn = await DeliverAfterChangeAsync(
            Sequence("root", Sequence("stage", Warehouse())),
            Sequence("root", Node("stage", Types.Event, [Literal("EventName", "acme.stage.ready", "String")]), Warehouse()),
            SavedWithoutTypes);

        AssertEndedOnce(turn, "stage");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Scheduled_work_whose_node_is_gone_or_moved_ends_the_run_faulted_once(bool moved)
    {
        // Durable: the first turn starts the root and leaves its first step scheduled; the workflow then renames that step,
        // or moves it into a stage, so the root would hear of a child it no longer has.
        var saved = NativeExecutableMapper.Map(Executable(Sequence("root", WriteLine("first", Literal("text", "One.")), WriteLine("second", Literal("text", "Two.")))));
        var started = await NativeTurn.StartAsync(new NativeExecutionModel(new WorkflowRegistry().Add(saved), new NativeExecutionOptions()), saved, mode: Modes.Durable);
        Assert.Contains(started.Native.Agenda, work => work.Node == "first");

        var changed = NativeExecutableMapper.Map(Executable(moved
            ? Sequence("root", Sequence("stage", WriteLine("first", Literal("text", "One."))), WriteLine("second", Literal("text", "Two.")))
            : Sequence("root", WriteLine("renamed", Literal("text", "One.")), WriteLine("second", Literal("text", "Two.")))));
        var turn = await started.DeliverAsync(new NativeExecutionModel(new WorkflowRegistry().Add(changed), new NativeExecutionOptions()),
            new Contract.Message("continue-1", NativeKinds.Continue, null));

        AssertEndedOnce(turn, "first");
    }

    [Fact]
    public async Task Of_two_mismatched_frames_the_first_created_is_the_one_journaled()
    {
        // Ten waits in parallel: frames f2 to f11. The ninth and tenth become log lines; f9 sorts after f10 as text.
        var branches = Enumerable.Range(1, 10).Select(i => $"wait-{i}").ToArray();
        ExecutableNode Fan(Func<string, ExecutableNode> branch) => Node("fan", Types.Parallel,
            structure: Structure("elsa.parallel.structure", new { branches = branches.Select(b => new { name = b, activity = b }).ToArray() }),
            slots: [.. branches.Select(b => Slot($"Parallel.Branch[{b}]", branch(b)))]);
        ExecutableNode Wait(string id) => Node(id, Types.Event, [Literal("EventName", "acme." + id, "String")]);
        ExecutableNode Changed(string id) => id is "wait-8" or "wait-9" ? WriteLine(id, Literal("text", "No wait.")) : Wait(id);
        string? eighth = null, ninth = null;

        var turn = await DeliverAfterChangeAsync(Fan(Wait), Fan(Changed), state =>
        {
            eighth = state.Frames.Values.Single(f => f.Node == "wait-8").Id;
            ninth = state.Frames.Values.Single(f => f.Node == "wait-9").Id;
        });

        Assert.Equal(("f9", "f10"), (eighth, ninth));
        AssertEndedOnce(turn, "wait-8");
    }

    [Fact]
    public async Task An_unchanged_nested_instance_passes_the_check_and_resumes()
    {
        // The same workflow on the next delivery: the stage's parent and the wait's parent and type all match, so the wait
        // resumes and the run finishes.
        var workflow = NativeExecutableMapper.Map(Executable(
            Sequence("root", Sequence("stage", Warehouse(), WriteLine("noted", Literal("text", "Noted."))), WriteLine("after", Literal("text", "Imported.")))));
        var model = new NativeExecutionModel(new WorkflowRegistry().Add(workflow), new NativeExecutionOptions());
        var waiting = await NativeTurn.StartAsync(model, workflow);
        Assert.Equal(Contract.ActorStatus.Running, waiting.Status);
        Assert.All(waiting.Native.Frames.Values, frame => Assert.NotNull(frame.ActivityType));

        var turn = await waiting.DeliverAsync(model,
            new Contract.Message("resume-warehouse", NativeKinds.Resume, JsonSerializer.Serialize(new ResumeStimulus("acme.warehouse.ready", null))));

        Assert.True(turn.Status == Contract.ActorStatus.Finished, turn.Output?.ToJsonString());
        Assert.DoesNotContain(turn.Recorded, entry => entry.ValueKind == JsonValueKind.String && entry.GetString()!.StartsWith("f:", StringComparison.Ordinal));
    }

    [Fact]
    public void A_frame_saved_without_an_activity_type_omits_it()
    {
        var typed = JsonSerializer.Serialize(new Frame { Id = "f2", Node = "warehouse", ActivityType = "Kernel.Native.Event" });
        var untyped = JsonSerializer.Serialize(new Frame { Id = "f2", Node = "warehouse" });

        Assert.Contains("\"ActivityType\":\"Kernel.Native.Event\"", typed, StringComparison.Ordinal);
        Assert.DoesNotContain("ActivityType", untyped, StringComparison.Ordinal);
    }

    private static void SavedWithoutTypes(NativeState state)
    {
        foreach (var frame in state.Frames.Values) frame.ActivityType = null;
    }

    private static ExecutableNode Warehouse() => Node("warehouse", Types.Event, [Literal("EventName", "acme.warehouse.ready", "String")]);

    private static Task<NativeTurn> DeliverAfterChangeAsync(ExecutableNode before, ExecutableNode after, params Contract.Message[] also) =>
        DeliverAfterChangeAsync(before, after, null, also);

    private static async Task<NativeTurn> DeliverAfterChangeAsync(ExecutableNode before, ExecutableNode after, Action<NativeState>? saved, params Contract.Message[] also)
    {
        var executable = Executable(before);
        var original = executable.Nodes.Any(node => node.ActivityType == Types.SendHttpRequest)
            ? MapRegisteredHttp(executable)
            : NativeExecutableMapper.Map(executable);
        var waiting = await NativeTurn.StartAsync(new NativeExecutionModel(new WorkflowRegistry().Add(original), new NativeExecutionOptions()), original);
        Assert.Equal(Contract.ActorStatus.Running, waiting.Status);
        saved?.Invoke(waiting.Native);

        var changed = NativeExecutableMapper.Map(Executable(after));
        Assert.Equal(original.Id, changed.Id);
        return await waiting.DeliverAsync(new NativeExecutionModel(new WorkflowRegistry().Add(changed), new NativeExecutionOptions()),
            [new Contract.Message("resume-warehouse", NativeKinds.Resume, JsonSerializer.Serialize(new ResumeStimulus("acme.warehouse.ready", null))), .. also]);
    }

    private static void AssertEndedOnce(NativeTurn turn, string node)
    {
        Assert.Equal(Contract.ActorStatus.Faulted, turn.Status);
        Assert.Equal("native.recovery-material-changed", turn.SubStatus);
        var message = (string?)(turn.Output as JsonObject)?["Message"] ?? "";
        Assert.StartsWith("Saved workflow material is unavailable.", message, StringComparison.Ordinal);
        Assert.Contains("Start a new instance.", message, StringComparison.Ordinal);
        var entries = turn.Recorded.Where(entry => entry.ValueKind == JsonValueKind.String).Select(entry => entry.GetString()!).ToList();
        Assert.Single(entries, entry => entry.StartsWith("f:", StringComparison.Ordinal));
        Assert.Contains(entries, entry => entry.StartsWith("f:", StringComparison.Ordinal) && entry.EndsWith(":" + node, StringComparison.Ordinal));
        Assert.Empty(turn.Native.Frames);
        Assert.Empty(turn.Native.Waits);
        Assert.Empty(turn.Native.Agenda);
    }
}
