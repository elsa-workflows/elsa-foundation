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

    private static ExecutableNode Warehouse() => Node("warehouse", Types.Event, [Literal("EventName", "acme.warehouse.ready", "String")]);

    private static async Task<NativeTurn> DeliverAfterChangeAsync(ExecutableNode before, ExecutableNode after)
    {
        var saved = NativeExecutableMapper.Map(Executable(before));
        var waiting = await NativeTurn.StartAsync(new NativeExecutionModel(new WorkflowRegistry().Add(saved), new NativeExecutionOptions()), saved);
        Assert.Equal(Contract.ActorStatus.Running, waiting.Status);

        var changed = NativeExecutableMapper.Map(Executable(after));
        Assert.Equal(saved.Id, changed.Id);
        return await waiting.DeliverAsync(new NativeExecutionModel(new WorkflowRegistry().Add(changed), new NativeExecutionOptions()),
            new Contract.Message("resume-warehouse", NativeKinds.Resume, JsonSerializer.Serialize(new ResumeStimulus("acme.warehouse.ready", null))));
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
