using Elsa.Workflows.Engine.Serving;
using System.Text.Json;
using Elsa.Serialization.Core;
using Elsa.Workflows.Runtime.Core.Models;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static Elsa.Workflows.Engine.Hosting.Testing.Compiled;
using Activities = Elsa.Activities;
using Contract = Elsa.Actors.Core;
using Native = Elsa.Workflows.Engine.Model;

namespace Elsa.Workflows.Engine.Hosting.Tests;

public sealed class RegisteredWaitEffectKeyTests
{
    private const string Parent = "Tests.WaitingIteration";
    private const string Child = "Tests.IterationWait";
    private const string Prefix = "iteration-wait";
    private static readonly Activities.JobType<string, string> Attached = new("attached");
    private static readonly Activities.JobType<string, string> Detached = new("detached");

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task Resumed_callbacks_and_work_keep_the_iteration_that_owned_the_wait(bool unreadableParent, bool missingPath)
    {
        const string consumer = Activities.ActivityRegistry.CatalogConsumer;
        var parent = new Activities.ActivityDescriptor(Parent, "1.0.0", Activities.ActivityKind.Composite,
            [], [], ["Done"], [new("Body", Activities.ActivityChildSlotCardinalities.Single, "body", "Body")],
            new("tests.waiting-iteration", "1.0.0"), false, Activities.SideEffectProfile.ReplaySafe, false, false, null, new("Parent"));
        var child = new Activities.ActivityDescriptor(Child, "1.0.0", Activities.ActivityKind.Waiting, [], [], ["Done"], [],
            null, false, Activities.SideEffectProfile.ReplaySafe, false, false, null, new("Child")) { Result = new("String") };
        var executable = Executable(Node("wrapper", Parent, structure: Structure("tests.waiting-iteration", new { body = "wait" }),
            slots: [Slot("Body", Node("wait", Child, descriptorType: consumer))],
            descriptorType: consumer, descriptor: JsonSerializer.SerializeToElement(parent, JsonBaseline.Options)));

        var entries = new List<Activities.ActivityExecutionContext>();
        var resumes = new List<Activities.ActivityExecutionContext>();
        var invoker = new RegisteredLeafInvocation();
        using var original = Open(reopened: false, "entry");
        var waiting = await NativeTurn.StartAsync(Model(original), Map(original));

        Assert.Equal(Contract.ActorStatus.Running, waiting.Status);
        Assert.Equal(["wrapper=order-16", "wrapper=order-17"], entries.Select(entry => entry.IterationPath));
        Assert.NotEqual(entries[0].EffectKey, entries[1].EffectKey);
        var waitingFrame = Assert.Single(waiting.Native.Frames.Values, frame => frame.Node == "wait");
        Assert.Equal(entries[1].IterationPath, waitingFrame.RegisteredWaitIterationPath);
        if (missingPath) waitingFrame.RegisteredWaitIterationPath = null; // Earlier checkpoints omitted this optional field.

        using var replacement = Open(reopened: true, "replacement");
        var working = await waiting.DeliverAsync(Model(replacement), Event(waiting, "first"));
        var detached = Assert.Single(working.Children);
        Assert.True(detached.Detached);
        var request = JsonSerializer.Deserialize<Native.DetachedRegisteredWorkRequest>(detached.Start.Input!)!.Work;
        var job = Assert.Single(working.Jobs);
        var attached = JsonSerializer.Deserialize<Native.RegisteredWorkRequest>(job.Arguments!)!;
        var savedPath = Assert.Single(working.Native.Frames.Values, frame => frame.Node == "wait").RegisteredWaitIterationPath;

        using var next = Open(reopened: true, "later");
        var waitingAgain = await working.FinishJobsAsync(Model(next));
        Assert.Equal(Contract.ActorStatus.Running, waitingAgain.Status);
        var completed = await waitingAgain.DeliverAsync(Model(next), Event(waitingAgain, "second"));

        Assert.Equal(unreadableParent ? Contract.ActorStatus.Faulted : Contract.ActorStatus.Finished, completed.Status);
        if (unreadableParent) Assert.Equal("activity.state.version.unsupported", completed.SubStatus);
        Assert.Equal(2, entries.Count);
        Assert.Equal(3, resumes.Count);
        var expectedPath = missingPath ? "wrapper=replacement" : entries[1].IterationPath;
        var expectedKey = Elsa.Workflows.Engine.Core.EffectKey.For(entries[1].RunId, entries[1].ActivityId, expectedPath, entries[1].Attempt);
        Assert.All(resumes, resume =>
        {
            Assert.Equal(expectedPath, resume.IterationPath);
            Assert.Equal(entries[1].Attempt, resume.Attempt);
            Assert.Equal(expectedKey, resume.EffectKey);
        });
        Assert.Equal(expectedPath, savedPath);
        Assert.Equal(expectedKey + "/work/" + request.WaitId, request.EffectKey);
        Assert.Equal(expectedKey + "/work/" + attached.WaitId, attached.EffectKey);

        ServiceProvider Open(bool reopened, string replacementAnswer)
        {
            var owner = new Activities.ActivityRegistration(typeof(IterationOwner), parent with { Version = reopened ? "1.1.0" : "1.0.0" },
                _ => new IterationOwner(reopened, unreadableParent, replacementAnswer));
            var leaf = new Activities.ActivityRegistration(child, (_, _) => new WaitingChild(entries, resumes), keyPrefix: Prefix);
            var registry = new EngineActivityRegistry([owner, leaf], []);
            var services = new ServiceCollection().AddSingleton<Activities.IActivityRegistry>(registry);
            Activities.ActivityServiceCollectionExtensions.AddActivityKeys(services, Prefix);
            return services.BuildServiceProvider();
        }

        Native.Workflow Map(IServiceProvider services) => NativeExecutableMapper.Map(executable, EngineHostCapabilities.All,
            definition: null, activityRegistry: services.GetRequiredService<Activities.IActivityRegistry>());

        Native.NativeExecutionModel Model(IServiceProvider services) => new(new Native.WorkflowRegistry().Add(Map(services)), new FixtureNativeOptions
        {
            HostedComposites = new InstalledComposites(services.GetRequiredService<IServiceScopeFactory>()),
            DetachedRegisteredWork = true,
            RunRegisteredLeaf = (call, token) => invoker.RunAsync(services, call, token),
            RunRegisteredWork = (_, _, _) => ValueTask.FromResult<object?>(JsonSerializer.SerializeToElement("worked"))
        });
    }

    [Fact]
    public async Task An_Ephemeral_run_that_faults_after_an_event_keeps_the_receipt_of_that_event()
    {
        var descriptor = new Activities.ActivityDescriptor(Child, "1.0.0", Activities.ActivityKind.Waiting, [], [], ["Done"], [],
            null, false, Activities.SideEffectProfile.ReplaySafe, false, false, null, new("Child"));
        var registry = new EngineActivityRegistry(
            [new Activities.ActivityRegistration(descriptor, (_, _) => new FaultingWait(), keyPrefix: Prefix)], []);
        var collection = new ServiceCollection().AddSingleton<Activities.IActivityRegistry>(registry);
        Activities.ActivityServiceCollectionExtensions.AddActivityKeys(collection, Prefix, tracksResumption: true);
        using var services = collection.BuildServiceProvider();
        var workflow = NativeExecutableMapper.Map(Executable(Node("wait", Child, descriptorType: Activities.ActivityRegistry.CatalogConsumer)),
            EngineHostCapabilities.All, definition: null, activityRegistry: registry);
        var invoker = new RegisteredLeafInvocation();
        var model = new Native.NativeExecutionModel(new Native.WorkflowRegistry().Add(workflow), new FixtureNativeOptions
        {
            RunRegisteredLeaf = (call, token) => invoker.RunAsync(services, call, token)
        });

        var waiting = await NativeTurn.StartAsync(model, workflow, mode: Native.Modes.Ephemeral);
        var faulted = await waiting.DeliverAsync(model, Event(waiting, "answered"));

        Assert.Equal(Contract.ActorStatus.Faulted, faulted.Status);
        Assert.Equal("answered", Assert.Single(faulted.Native.RegisteredWaitReceipts!).Value.EventId);
    }

    private static Contract.Message Event(NativeTurn turn, string id)
    {
        var (key, wait) = Assert.Single(turn.Subscribed);
        return new(id, Contract.Kinds.Event, JsonSerializer.Serialize(id), Event: new(key, id, wait));
    }

    private sealed class FaultingWait : Activities.StatefulActivity<string, int, string>
    {
        protected override ValueTask<Activities.ActivityTransition> ExecuteAsync(Activities.ActivityExecutionContext context, string? start) =>
            new(Suspend(0, Activities.Wait.On(Prefix + ":first")));

        protected override ValueTask<Activities.ActivityTransition> ResumeAsync(Activities.ActivityExecutionContext context, int state, string? payload) =>
            new(Fault("tests.fault", "after the event"));
    }

    private sealed class IterationOwner(bool reopened, bool unreadable, string answer) : Activities.CompositeActivity
    {
        public override int StateVersion => reopened && unreadable ? 2 : 1;

        public override void Execute(Activities.CompositeContext context) => Schedule(context, "order-16");

        public override void OnChildCompleted(Activities.CompositeContext context, Activities.ChildCompleted child)
        {
            if (child.Tag == "order-16") Schedule(context, "order-17");
            else context.Complete();
        }

        public override string? IterationOf(JsonElement? state, Activities.ChildActivation child) =>
            reopened ? answer : state?.GetString();

        private static void Schedule(Activities.CompositeContext context, string order)
        {
            context.SetState(order);
            context.Schedule(context.Children("Body")[0], order);
        }
    }

    private sealed class WaitingChild(List<Activities.ActivityExecutionContext> entries, List<Activities.ActivityExecutionContext> resumes)
        : Activities.StatefulActivity<string, int, string>
    {
        protected override ValueTask<Activities.ActivityTransition> ExecuteAsync(Activities.ActivityExecutionContext context, string? start)
        {
            entries.Add(context);
            return new(entries.Count == 1 ? Complete("first iteration") : Suspend(0, Activities.Wait.On(Prefix + ":first")));
        }

        protected override ValueTask<Activities.ActivityTransition> ResumeAsync(Activities.ActivityExecutionContext context, int state, string? payload)
        {
            resumes.Add(context);
            return new(state switch
            {
                0 => Suspend(1, Activities.Wait.ForJob(Attached, "")).With(Activities.Effect.StartJob(Detached, "")),
                1 => Suspend(2, Activities.Wait.On(Prefix + ":second")),
                _ => Complete(payload!)
            });
        }
    }
}
