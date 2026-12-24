using System.Text.Json;
using System.Text.Json.Nodes;
using Elsa.Workflows.Runtime.Core.Models;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static Elsa.Workflows.Runtime.KernelHost.Tests.Compiled;
using Activities = Elsa.Activities;
using Contract = Kernel.Foundation.Contracts;
using Native = Kernel.Native;
using Parallel = Elsa.Activities.Parallel.Activities.Parallel;

namespace Elsa.Workflows.Runtime.KernelHost.Tests;

public sealed class RegisteredWorkSlotTests
{
    [Theory]
    [InlineData("release", false)]
    [InlineData("default-timeout", false)]
    [InlineData("expire", false)]
    [InlineData("cancel-pending", false)]
    [InlineData("cancel-issued", false)]
    [InlineData("release", true)]
    public async Task Registered_work_admission_preserves_waits_across_checkpoints(string scenario, bool assignmentBacked)
    {
        using var services = RegisteredParallelTests.Host.BuildServices(
            collection => Activities.ActivityServiceCollectionExtensions.AddActivity<InstalledActivityTests.WorkWait>(collection));
        var registry = services.GetRequiredService<Activities.IActivityRegistry>();
        var children = new[] { Leaf("a"), Leaf("b") };
        var root = Node("parallel", "Elsa.Parallel",
            structure: Structure(Parallel.StructureKind, new
            {
                branches = children.Select(child => new { name = child.ExecutableNodeId, activity = child.ExecutableNodeId }),
                threshold = (int?)null
            }),
            slots: children.Select(child => Slot(Parallel.BranchSlotName(child.ExecutableNodeId), child)).ToArray());
        var workflow = NativeExecutableMapper.Map(Executable(root), KernelHostCapabilities.All, null, activityRegistry: registry);
        var callbacks = new List<string>();
        var workInvocations = new List<string>();
        Native.NativeExecutionModel Open() => new(new Native.WorkflowRegistry().Add(workflow), new FixtureNativeOptions
        {
            MaxOutstandingJobs = 1,
            AssignmentBackedJobAdmission = assignmentBacked,
            HostedComposites = new InstalledComposites(services.GetRequiredService<IServiceScopeFactory>()),
            RunRegisteredLeaf = (call, _) =>
            {
                if (call.WaitCallback?.State is not null)
                    return ValueTask.FromResult(new Native.Transition(Native.TransitionKind.Complete));
                callbacks.Add(call.Node);
                var work = new Native.RegisteredWorkTrigger("tests.work", JsonValue.Create(call.Node),
                    call.Node == "a" || scenario == "default-timeout" ? null : TimeSpan.FromMilliseconds(50));
                Native.Trigger[] triggers = ((scenario == "cancel-issued" && call.Node == "a") ||
                    (scenario == "cancel-pending" && call.Node == "b")) ? [work, new Native.TimerTrigger(10)] : [work];
                return ValueTask.FromResult(new Native.Transition(Native.TransitionKind.Suspend, State: JsonValue.Create(0), Triggers: triggers));
            },
            RunRegisteredWork = (_, request, _) =>
            {
                workInvocations.Add(request.Node);
                return ValueTask.FromResult<JsonElement?>(null);
            }
        });

        var started = await NativeTurn.StartAsync(Open(), workflow);

        if (assignmentBacked)
        {
            Assert.Equal(2, started.Jobs.Count);
            Assert.Equal(["a", "b"], callbacks);
            Assert.DoesNotContain(started.Native.Waits.Values, wait => wait.PendingRegisteredWork is not null);
            var waits = started.Native.Waits.Values.ToDictionary(wait => started.Native.Frames[wait.Frame].Node);
            var a = Assert.IsType<Contract.JobSpec>(waits["a"].Job);
            var b = Assert.IsType<Contract.JobSpec>(waits["b"].Job);
            Assert.Equal(started.Now + 300_000, a.Deadline);
            Assert.Equal(started.Now + 50, b.Deadline);

            var first = await started.DeliverAtAsync(Open(), started.Now + 25, Result(b.Key));
            Assert.Equal(Contract.ActorStatus.Running, first.Status);
            Assert.Equal(a, Assert.Single(first.Native.Waits.Values).Job);
            Assert.Empty(first.Jobs);
            var replay = await first.DeliverAtAsync(Open(), started.Now + 26, Result(b.Key));
            Assert.Equal(a, Assert.Single(replay.Native.Waits.Values).Job);
            Assert.Empty(replay.Jobs);
            var completed = await replay.DeliverAtAsync(Open(), started.Now + 27, Result(a.Key));
            Assert.Equal(Contract.ActorStatus.Finished, completed.Status);
            Assert.Empty(completed.Native.Waits);
            Assert.Empty(completed.Jobs);
            Assert.Empty(workInvocations);
            return;
        }

        var issued = Assert.Single(started.Jobs);
        var staged = Assert.Single(started.Native.Waits.Values, wait => wait.PendingRegisteredWork is not null);
        var stagedArgs = staged.PendingRegisteredWork!;
        Assert.Equal("b", stagedArgs.Node);
        var due = started.Now + (scenario == "default-timeout" ? 300_000 : 50);
        Assert.Equal(started.Now + 300_000, started.Native.Waits.Values.Single(wait => wait.Job is not null).Job!.Deadline);
        Assert.Equal(due, staged.Due);
        Assert.Equal(["a", "b"], callbacks);

        var turn = started;
        if (scenario is "expire" or "cancel-pending" or "cancel-issued")
        {
            var owner = scenario == "cancel-issued" ? "a" : "b";
            var target = Assert.Single(started.Native.Waits, entry => entry.Value.Kind == "timer" &&
                started.Native.Frames[entry.Value.Frame].Node == owner &&
                (entry.Value.PendingRegisteredWork is not null) == (scenario == "expire"));
            var timer = Assert.Single(started.Sent, message => message.Message.Id == target.Value.Key).Message;
            turn = await started.DeliverAtAsync(Open(), started.Now + (scenario == "expire" ? 50 : 10), timer);
            Assert.Empty(turn.Jobs);
            if (scenario == "expire")
            {
                Assert.Equal(Contract.ActorStatus.Faulted, turn.Status);
                Assert.Equal("hosted.work-timeout", turn.SubStatus);
                Assert.Empty(workInvocations);
                Assert.Equal(["a", "b"], callbacks);
                return;
            }
        }

        if (scenario == "cancel-issued")
        {
            Assert.Equal(issued.Key, Assert.Single(turn.Native.RetiredJobSlots!));
            var untouched = await turn.DeliverAtAsync(Open(), started.Now + 20);
            Assert.Empty(untouched.Jobs);
            Assert.Equal(issued.Key, Assert.Single(untouched.Native.RetiredJobSlots!));
            turn = untouched;
        }

        var settlement = Result(issued.Key);
        var settled = await turn.DeliverAtAsync(Open(), started.Now + 25, settlement);
        Assert.Null(settled.Native.RetiredJobSlots);
        if (scenario == "cancel-pending")
        {
            Assert.Empty(settled.Jobs);
            Assert.Equal(Contract.ActorStatus.Finished, settled.Status);
        }
        else
        {
            var next = Assert.Single(settled.Jobs);
            Assert.Equal(Native.RegisteredWork.Key(stagedArgs.WaitId), next.Key);
            Assert.Equal(JsonSerializer.Serialize(stagedArgs), next.Arguments);
            var wait = Assert.Single(settled.Native.Waits.Values);
            Assert.Equal(due, wait.Job!.Deadline);
            var duplicate = await settled.DeliverAtAsync(Open(), started.Now + 26, settlement);
            Assert.Empty(duplicate.Jobs);
            var completed = await settled.FinishJobsAsync(Open());
            Assert.Equal(Contract.ActorStatus.Finished, completed.Status);
            Assert.Equal(["b"], workInvocations);
        }
        Assert.Equal(["a", "b"], callbacks);

        static Contract.Message Result(string key) => new($"job-result/{key}", Contract.Kinds.JobFinished,
            JsonSerializer.Serialize(new Contract.JobFinished(key, null, null)));
    }

    private static ExecutableNode Leaf(string node) =>
        Node(node, "Tests.WorkWait", descriptorType: Activities.ActivityRegistry.CatalogConsumer);
}
