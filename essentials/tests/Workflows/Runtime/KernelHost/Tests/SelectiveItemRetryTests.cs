using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static Elsa.Workflows.Runtime.KernelHost.Tests.Compiled;
using Activities = Elsa.Activities;
using Contract = Kernel.Foundation.Contracts;
using Native = Kernel.Native;

namespace Elsa.Workflows.Runtime.KernelHost.Tests;

public sealed class SelectiveItemRetryTests
{
    [Theory]
    [InlineData(false, int.MaxValue)]
    [InlineData(true, int.MaxValue)]
    [InlineData(true, 1)]
    public async Task Rescheduling_one_faulted_item_preserves_siblings_and_the_batches_remaining_obligation(
        bool background, int maxOutstandingJobs)
    {
        using var services = RegisteredParallelTests.Host.BuildServices(
            collection =>
            {
                Activities.ActivityServiceCollectionExtensions.AddActivity<RetryableItems>(collection);
                Activities.ActivityServiceCollectionExtensions.AddActivity<BackgroundItem>(collection);
            });
        var registry = services.GetRequiredService<Activities.IActivityRegistry>();
        var items = Node("items", "Tests.RetryableItems", descriptorType: Activities.ActivityRegistry.CatalogConsumer,
            slots: [Slot("Items", Leaf("a", background), Leaf("b", background),
                Leaf("c", background && maxOutstandingJobs > 1))]);
        var executable = Executable(Sequence("root", items, SetOutput("after", "completed", Literal("value", true, "Boolean"))));
        var workflow = NativeExecutableMapper.Map(executable, KernelHostCapabilities.All, null, activityRegistry: registry);
        var calls = new List<string>();
        var repaired = new HashSet<string>(StringComparer.Ordinal) { "c" };
        Native.NativeExecutionModel Open() => new(new Native.WorkflowRegistry().Add(workflow), new FixtureNativeOptions
        {
            MaxOutstandingJobs = maxOutstandingJobs,
            HostedComposites = new InstalledComposites(services.GetRequiredService<IServiceScopeFactory>()),
            RunRegisteredLeaf = (call, _) =>
            {
                calls.Add(call.Node);
                return ValueTask.FromResult(repaired.Contains(call.Node)
                    ? new Native.Transition(Native.TransitionKind.Complete, Outcome: "Done")
                    : new Native.Transition(Native.TransitionKind.Fault, Fault: new("item.failed", "Repair this item.")));
            }
        });

        var firstTurn = await NativeTurn.StartAsync(Open(), workflow);
        if (maxOutstandingJobs == 1)
        {
            Assert.Single(firstTurn.Jobs);
            Assert.Equal(["c"], calls);
            Assert.Empty((await firstTurn.ResumeAsync(Open())).Jobs);
        }
        else
            Assert.Equal(background ? 3 : 0, firstTurn.Jobs.Count);

        var firstCalls = maxOutstandingJobs == 1 ? new[] { "c", "a", "b" } : ["a", "b", "c"];
        var waiting = await FinishJobs(firstTurn);
        Assert.Equal(Contract.ActorStatus.Running, waiting.Status);
        Assert.Equal(firstCalls, calls);
        var pending = waiting.Native.Frames.Values.Where(frame => frame.Intervention is not null).ToDictionary(frame => frame.Node);
        Assert.Equal(["a", "b"], pending.Keys.Order(StringComparer.Ordinal));

        repaired.Add("a");
        var first = await waiting.DeliverAsync(Open(), Retry(pending["a"], "repair-a"));
        var afterFirst = await FinishJobs(await first.ResumeAsync(Open()));
        Assert.Equal(Contract.ActorStatus.Running, afterFirst.Status);
        Assert.Equal("b", Assert.Single(afterFirst.Native.Frames.Values, frame => frame.Intervention is not null).Node);
        Assert.Equal([.. firstCalls, "a"], calls);

        repaired.Add("b");
        var last = await afterFirst.DeliverAsync(Open(), Retry(pending["a"], "already-repaired"), Retry(pending["b"], "repair-b"));
        var completed = await FinishJobs(await last.ResumeAsync(Open()));
        Assert.Equal(Contract.ActorStatus.Finished, completed.Status);
        Assert.True(completed.Output?["completed"]?.GetValue<bool>());
        Assert.Equal([.. firstCalls, "a", "b"], calls);
        Assert.Equal(2, completed.Native.Retries?.Count);

        async Task<NativeTurn> FinishJobs(NativeTurn scheduled)
        {
            for (var remaining = 3; scheduled.Jobs.Count > 0; remaining--)
            {
                Assert.True(remaining > 0);
                if (maxOutstandingJobs == 1) Assert.Single(scheduled.Jobs);
                scheduled = await scheduled.FinishJobsAsync(Open());
            }
            return scheduled;
        }
    }

    [Fact]
    public async Task Rehydrated_intervention_refuses_a_retry_before_copying_its_original_inputs()
    {
        using var services = RegisteredParallelTests.Host.BuildServices(
            collection => Activities.ActivityServiceCollectionExtensions.AddActivity<RetryableItems>(collection));
        var registry = services.GetRequiredService<Activities.IActivityRegistry>();
        var executable = Executable(Node("items", "Tests.RetryableItems", descriptorType: Activities.ActivityRegistry.CatalogConsumer,
            slots: [Slot("Items", Leaf("denied", background: false))]));
        var workflow = NativeExecutableMapper.Map(executable, KernelHostCapabilities.All, null, activityRegistry: registry);
        var calls = 0;
        var options = new FixtureNativeOptions
        {
            HostedComposites = new InstalledComposites(services.GetRequiredService<IServiceScopeFactory>()),
            RunRegisteredLeaf = (_, _) =>
            {
                calls++;
                return ValueTask.FromResult(new Native.Transition(Native.TransitionKind.Fault,
                    Fault: new("item.failed", "Repair this item.")));
            }
        };
        Native.NativeExecutionModel Open(Native.Workflow candidate) => new(new Native.WorkflowRegistry().Add(candidate), options);
        var waiting = await NativeTurn.StartAsync(Open(workflow), workflow);
        var source = Assert.Single(waiting.Native.Frames.Values, frame => frame.Intervention is not null);
        Assert.NotNull(source.RecoveryInputs);

        var registrations = registry.All.Select(registration => registration.Descriptor.Type == "Tests.Leaf"
            ? new Activities.ActivityRegistration(registration.Descriptor, registration.Create, registration.Unavailable, registration.KeyPrefix)
            {
                BeforeExecution = new(_ => new("item.refused", "The installed input policy refuses this item."))
            }
            : registration);
        var reopened = NativeExecutableMapper.Map(executable, KernelHostCapabilities.All, null,
            activityRegistry: new Activities.ActivityRegistry(registrations));
        var retry = await waiting.DeliverAsync(Open(reopened), Retry(source, "reopen"));
        Assert.Equal(Contract.ActorStatus.Running, retry.Status);
        Assert.Equal(1, calls);
        Assert.True(retry.Native.Retries is null or { Count: 0 });
        Assert.Empty(retry.Native.Agenda);
        Assert.Contains(retry.Recorded, record => record.ValueKind == JsonValueKind.String &&
            record.GetString()!.Contains("NotEligible", StringComparison.Ordinal));
        var unchanged = Assert.Single(retry.Native.Frames.Values, frame => frame.Intervention is not null);
        Assert.Equal(source.Id, unchanged.Id);
        Assert.Equal(source.RecoveryInputs.ToJsonString(), unchanged.RecoveryInputs?.ToJsonString());
    }

    private static Elsa.Workflows.Runtime.Core.Models.ExecutableNode Leaf(string node, bool background) =>
        Node(node, background ? "Tests.BackgroundItem" : "Tests.Leaf", descriptorType: Activities.ActivityRegistry.CatalogConsumer);

    private static Contract.Message Retry(Native.Frame source, string operation) =>
        new(operation, Native.NativeRetry.Kind, JsonSerializer.Serialize(
            new Native.NativeRetry(operation, source.Id, source.Intervention!.Id, "operator repaired the item") { RequireSelective = true }));

    [Activities.Activity("Tests.RetryableItems"), Activities.Version("1.0.0"), Activities.ActivityOutcome("Done")]
    [Activities.ActivityChildSlot("Items", "items", "Items", Activities.ActivityChildSlotCardinalities.Many)]
    public sealed class RetryableItems : Activities.CompositeActivity
    {
        public override void Execute(Activities.CompositeContext context)
        {
            var children = context.Children("Items");
            context.SetState(children.Count);
            foreach (var child in children) context.ScheduleForRetry(child);
        }

        public override void OnChildCompleted(Activities.CompositeContext context, Activities.ChildCompleted child)
        {
            var remaining = context.GetState<int>() - 1;
            if (remaining == 0) context.Complete();
            else context.SetState(remaining);
        }

        public override JsonElement? PrepareRetry(JsonElement? state, Activities.ChildActivation child) => state;
    }

    [Activities.Activity("Tests.BackgroundItem"), Activities.Version("1.0.0"), Activities.ActivityOutcome("Done")]
    [Activities.Background]
    public sealed class BackgroundItem : Activities.IActivity
    {
        public ValueTask<Activities.ActivityTransition> ExecuteAsync(Activities.ActivityExecutionContext context) =>
            throw new InvalidOperationException("The fixture invoker supplies this background step's result.");
    }
}
