using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Elsa.Activities.Primitives;
using Elsa.Activities.Runtime.Core.Attributes;
using Elsa.Activities.Runtime.Core.Contracts;
using Elsa.Activities.Runtime.Core.Models;
using Elsa.Primitives.Models;
using Elsa.Serialization.Core;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Services.Values;
using Elsa.Workflows.Runtime.KernelHost.TestSupport;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static Elsa.Workflows.Runtime.KernelHost.Tests.Compiled;
using Contract = Kernel.Foundation.Contracts;
using Declared = Elsa.Activities;
using Native = Kernel.Native;

namespace Elsa.Workflows.Runtime.KernelHost.Tests;

/// <summary>
/// A .NET activity a host or module installs publishes and runs on the kernel: the mapper makes it a hosted node, and the
/// host creates it from its services, sets its inputs by key and answers with its result as its contract reads it.
/// </summary>
public sealed class InstalledActivityTests
{
    internal const string Alias = "Tests.GetCustomer";
    private const string RequiredProjectionAlias = "Tests.RequiredProjection";
    private const string JsonInputAlias = "Tests.JsonInput";
    private const string OwnedWaitAlias = "Tests.OwnedWait";

    [Theory]
    [InlineData("orders:42", true, true)]
    [InlineData("orders:42", true, false)]
    [InlineData("partners:42", false, false)]
    public async Task Registered_wait_uses_only_its_own_keys_and_resumes_from_serialized_state(string key, bool owned, bool testDelivery)
    {
        var services = new ServiceCollection();
        Declared.ActivityServiceCollectionExtensions.AddActivityKeys(services, "orders", allowsTestDelivery: testDelivery);
        Declared.ActivityServiceCollectionExtensions.AddActivityKeys(services, "partners");
        Declared.ActivityServiceCollectionExtensions.AddActivity<OwnedWait>(services, options => options.UsesKeys("orders"));
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var registry = new KernelActivityRegistry(FixtureActivityRegistry(KernelHostCapabilities.All).All
            .Concat(scope.ServiceProvider.GetServices<Declared.ActivityRegistration>()), []);
        var wait = Node("wait", OwnedWaitAlias, [Literal("Key", key, "String")],
            descriptorType: Declared.ActivityRegistry.CatalogConsumer);
        var root = Sequence("root", wait, SetOutput("store", "observed", Result("Value", "wait", "$result")));
        var workflow = NativeExecutableMapper.Map(Executable(root), KernelHostCapabilities.All, definition: null, activityRegistry: registry);
        var invoker = new RegisteredLeafInvocation();
        var options = new FixtureNativeOptions
        {
            RunRegisteredLeaf = (call, token) => invoker.RunAsync(scope.ServiceProvider, call, token)
        };
        var turn = await NativeTurn.StartAsync(workflow, options);

        if (!owned)
        {
            Assert.Equal(Contract.ActorStatus.Faulted, turn.Status);
            Assert.Equal("hosted.key-prefix-refused", turn.SubStatus);
            Assert.Empty(turn.Subscribed);
            return;
        }

        Assert.Equal(Contract.ActorStatus.Running, turn.Status);
        var subscription = Assert.Single(turn.Subscribed);
        Assert.Equal(key, subscription.Key);
        var saved = JsonSerializer.Deserialize<Native.NativeState>(JsonSerializer.Serialize(turn.Native))!;
        var listed = Native.NativeTestRunWaitControl.ReadActive(saved, turn.Now);
        if (testDelivery)
            Assert.Equal(key, Assert.Single(listed).Event);
        else
            Assert.Empty(listed);
        var reopened = new Native.NativeExecutionModel(new Native.WorkflowRegistry().Add(workflow), options);
        var delivered = new Contract.Message("delivery", Contract.Kinds.Event, "\"delivered\"", null,
            new Contract.EventDelivered(key, "event-1", subscription.Wait));
        var completed = await turn.DeliverAsync(reopened, delivered);
        Assert.Equal(Contract.ActorStatus.Finished, completed.Status);
        Assert.Equal("sealed:delivered", completed.Output?["observed"]?.GetValue<string>());
        Assert.Equal(subscription, Assert.Single(completed.Unsubscribed));
    }

    [Declared.Activity(OwnedWaitAlias), Declared.Version("1.0.0"), Declared.ActivityOutcome("Done")]
    public sealed class OwnedWait : Declared.StatefulActivity<string, string, string>
    {
        [Declared.ActivityInput]
        public string Key { get; set; } = "";

        protected override ValueTask<Declared.ActivityTransition> ExecuteAsync(Declared.ActivityExecutionContext context, string? start) =>
            ValueTask.FromResult(Suspend("sealed", Declared.Wait.On(Key)));

        protected override ValueTask<Declared.ActivityTransition> ResumeAsync(Declared.ActivityExecutionContext context,
            string state, string? payload) => ValueTask.FromResult(Complete($"{state}:{payload}"));
    }

    [Fact]
    public async Task A_registered_wait_receives_its_committed_state_and_releases_it_on_cancellation()
    {
        var services = new ServiceCollection();
        Declared.ActivityServiceCollectionExtensions.AddActivityKeys(services, "orders");
        Declared.ActivityServiceCollectionExtensions.AddActivity<CancellationWait>(services, options => options.UsesKeys("orders"));
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var registry = new KernelActivityRegistry(FixtureActivityRegistry(KernelHostCapabilities.All).All
            .Concat(scope.ServiceProvider.GetServices<Declared.ActivityRegistration>()), []);
        var wait = Node("wait", "Tests.CancellationWait", [],
            descriptorType: Declared.ActivityRegistry.CatalogConsumer);
        var workflow = NativeExecutableMapper.Map(Executable(Sequence("root", wait)), KernelHostCapabilities.All,
            definition: null, activityRegistry: registry);
        var invoker = new RegisteredLeafInvocation();
        var options = new FixtureNativeOptions
        {
            RunRegisteredLeaf = (call, token) => invoker.RunAsync(scope.ServiceProvider, call, token)
        };
        Native.NativeExecutionModel Open() => new(new Native.WorkflowRegistry().Add(workflow), options);
        var waiting = await NativeTurn.StartAsync(Open(), workflow);

        Assert.Equal(Contract.ActorStatus.Running, waiting.Status);
        Assert.Empty(waiting.Published);
        var cancelled = await waiting.DeliverAsync(Open(), new Contract.Message("cancel", Native.NativeKinds.Cancel));

        Assert.Equal(Contract.ActorStatus.Cancelled, cancelled.Status);
        Assert.Equal(Assert.Single(waiting.Subscribed), Assert.Single(cancelled.Unsubscribed));
        Assert.Empty(cancelled.Native.Waits);
        Assert.Equal(("orders:release", "\"reservation-1\""), Assert.Single(cancelled.Published));
    }

    [Declared.Activity("Tests.CancellationWait"), Declared.Version("1.0.0"), Declared.ActivityOutcome("Done")]
    public sealed class CancellationWait : Declared.StatefulActivity<string, string, string>
    {
        protected override ValueTask<Declared.ActivityTransition> ExecuteAsync(Declared.ActivityExecutionContext context, string? start) =>
            ValueTask.FromResult(Suspend("reservation-1", Declared.Wait.On("orders:completion")));

        protected override ValueTask<Declared.ActivityTransition> ResumeAsync(Declared.ActivityExecutionContext context,
            string state, string? payload) => throw new InvalidOperationException("The cancelled wait must not resume.");

        protected override ValueTask<Declared.ActivityTransition?> OnCancelled(Declared.ActivityExecutionContext context, string state) =>
            ValueTask.FromResult<Declared.ActivityTransition?>(Complete(state)
                .With(Declared.Effect.Publish("orders:release", JsonSerializer.SerializeToElement(state))));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(800)]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task Registered_work_validates_its_budget_and_resumes_with_the_job_result(int? timeoutMilliseconds)
    {
        var services = new ServiceCollection();
        Declared.ActivityServiceCollectionExtensions.AddActivity<WorkWait>(services);
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var registry = new KernelActivityRegistry(FixtureActivityRegistry(KernelHostCapabilities.All).All
            .Concat(scope.ServiceProvider.GetServices<Declared.ActivityRegistration>()), []);
        var input = timeoutMilliseconds is { } timeout ? new[] { Literal("TimeoutMilliseconds", timeout, "Int32") } : [];
        var wait = Node("wait", "Tests.WorkWait", input, descriptorType: Declared.ActivityRegistry.CatalogConsumer);
        var root = Sequence("root", wait, SetOutput("store", "observed", Result("Value", "wait", "$result")));
        var workflow = NativeExecutableMapper.Map(Executable(root), KernelHostCapabilities.All, definition: null, activityRegistry: registry);
        var invoker = new RegisteredLeafInvocation();
        var executed = 0;
        var model = new Native.NativeExecutionModel(new Native.WorkflowRegistry().Add(workflow), new FixtureNativeOptions
        {
            RunRegisteredLeaf = (call, token) => invoker.RunAsync(scope.ServiceProvider, call, token),
            RunRegisteredWork = (job, request, _) =>
            {
                executed++;
                Assert.Equal("instance-1", job.Actor.Id);
                Assert.Equal("wait", request.Node);
                Assert.Equal("tests.work", request.Name);
                Assert.EndsWith("/work/" + request.WaitId, request.EffectKey, StringComparison.Ordinal);
                return ValueTask.FromResult<JsonElement?>(JsonSerializer.SerializeToElement(request.Arguments!.GetValue<int>() * 2));
            }
        });

        var waiting = await NativeTurn.StartAsync(model, workflow);
        Assert.Equal(0, executed);
        if (timeoutMilliseconds is <= 0)
        {
            Assert.Equal(Contract.ActorStatus.Faulted, waiting.Status);
            Assert.Equal("hosted.transition-invalid", waiting.SubStatus);
            Assert.Empty(waiting.Jobs);
            return;
        }
        Assert.Single(waiting.Jobs);
        var recipe = Assert.Single(waiting.Native.Waits.Values).Job;
        Assert.NotNull(recipe);
        Assert.Equal(waiting.Now + (timeoutMilliseconds ?? 300_000), recipe.Deadline);
        Assert.Equal(Contract.ActorStatus.Running, waiting.Status);

        var completed = await waiting.FinishJobsAsync(model);
        Assert.Equal(1, executed);
        Assert.Equal(Contract.ActorStatus.Finished, completed.Status);
        Assert.Equal(19, completed.Output?["observed"]?.GetValue<int>());
    }

    [Declared.Activity("Tests.WorkWait"), Declared.Version("1.0.0"), Declared.ActivityOutcome("Done")]
    public sealed class WorkWait : Declared.StatefulActivity<int, int, int>
    {
        [Declared.ActivityInput]
        public int? TimeoutMilliseconds { get; set; }

        protected override ValueTask<Declared.ActivityTransition> ExecuteAsync(Declared.ActivityExecutionContext context, int start) =>
            ValueTask.FromResult(Suspend(5, Declared.Wait.ForWork("tests.work", JsonSerializer.SerializeToElement(7),
                TimeoutMilliseconds is { } timeout ? TimeSpan.FromMilliseconds(timeout) : null)));

        protected override ValueTask<Declared.ActivityTransition> ResumeAsync(Declared.ActivityExecutionContext context,
            int state, int payload) => ValueTask.FromResult(Complete(state + payload));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Opted_in_opening_work_passes_its_public_handle_to_the_next_tracked_wait(bool trackOpening)
    {
        var services = new ServiceCollection();
        Declared.ActivityServiceCollectionExtensions.AddActivityKeys(services, "orders", tracksResumption: true);
        Declared.ActivityServiceCollectionExtensions.AddActivity<OpeningWait>(services, options => options.UsesKeys("orders"));
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var registry = new KernelActivityRegistry(FixtureActivityRegistry(KernelHostCapabilities.All).All
            .Concat(scope.ServiceProvider.GetServices<Declared.ActivityRegistration>()), []);
        var node = Node("wait", "Tests.OpeningWait", [Literal("TrackOpening", trackOpening, "Boolean")],
            descriptorType: Declared.ActivityRegistry.CatalogConsumer);
        var workflow = NativeExecutableMapper.Map(Executable(Sequence("root", node)), KernelHostCapabilities.All,
            definition: null, activityRegistry: registry);
        var invoker = new RegisteredLeafInvocation();
        var physicalWorkId = "";
        var options = new FixtureNativeOptions
        {
            RunRegisteredLeaf = (call, token) => invoker.RunAsync(scope.ServiceProvider, call, token),
            RunRegisteredWork = (_, request, _) =>
            {
                physicalWorkId = request.WaitId;
                return ValueTask.FromResult<JsonElement?>(JsonSerializer.SerializeToElement("opened"));
            }
        };
        Native.NativeExecutionModel Open() => new(new Native.WorkflowRegistry().Add(workflow), options);
        var opening = await NativeTurn.StartAsync(Open(), workflow);
        var (openingId, openingWait) = Assert.Single(opening.Native.Waits);
        Assert.Equal(trackOpening ? "orders:" : null, openingWait.OpeningWaitPrefix);
        Assert.Empty(opening.Subscribed);

        var ready = await opening.FinishJobsAsync(Open());
        var eventWait = Assert.Single(ready.Native.Waits);
        var subscription = Assert.Single(ready.Subscribed);
        Assert.Equal(openingId, physicalWorkId);
        Assert.NotEqual(openingId, subscription.Wait);
        Assert.Equal(subscription.Wait, eventWait.Key);
        Assert.Equal(trackOpening ? openingId : null, eventWait.Value.PublicWaitId);

        var completed = await ready.DeliverAsync(Open(), new Contract.Message("delivery", Contract.Kinds.Event, "\"accepted\"", null,
            new Contract.EventDelivered("orders:complete", "completion-1", subscription.Wait)));
        Assert.Equal(Contract.ActorStatus.Finished, completed.Status);
        var receipt = Assert.Single(completed.Native.RegisteredWaitReceipts!);
        Assert.Equal(trackOpening ? openingId : subscription.Wait, receipt.Key);
        Assert.Equal("completion-1", receipt.Value.EventId);
    }

    [Declared.Activity("Tests.OpeningWait"), Declared.Version("1.0.0"), Declared.ActivityOutcome("Done")]
    public sealed class OpeningWait : Declared.StatefulActivity<string, string, string>
    {
        [Declared.ActivityInput]
        public bool TrackOpening { get; set; }

        protected override ValueTask<Declared.ActivityTransition> ExecuteAsync(Declared.ActivityExecutionContext context, string? start) =>
            ValueTask.FromResult(Suspend("opening", Declared.Wait.ForWork("orders.open", null, TimeSpan.FromSeconds(10), TrackOpening)));

        protected override ValueTask<Declared.ActivityTransition> ResumeAsync(Declared.ActivityExecutionContext context, string state, string? payload) =>
            ValueTask.FromResult(state == "opening" ? Suspend("ready", Declared.Wait.On("orders:complete")) : Complete(payload!));
    }

    [Theory]
    [InlineData(true, false, false)]
    [InlineData(false, false, false)]
    [InlineData(true, true, true)]
    [InlineData(true, true, false)]
    public async Task Registered_run_wait_starts_only_through_a_declared_workflow_reference(bool declared, bool faulted, bool hasReceipt)
    {
        var services = new ServiceCollection();
        Declared.ActivityServiceCollectionExtensions.AddActivity<RunWait>(services);
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var registry = new KernelActivityRegistry(FixtureActivityRegistry(KernelHostCapabilities.All).All
            .Concat(scope.ServiceProvider.GetServices<Declared.ActivityRegistration>()), []);
        var wait = Node("wait", "Tests.RunWait",
            [Literal("Target", "child", "String"), Literal("Reference", declared ? "child" : "unowned-child", "String")],
            descriptorType: Declared.ActivityRegistry.CatalogConsumer);
        var root = Sequence("root", wait, SetOutput("store", "observed", Result("Value", "wait", "$result")));
        var workflow = NativeExecutableMapper.Map(Executable(root), KernelHostCapabilities.All, definition: null, activityRegistry: registry);
        var child = new Native.Workflow("child", new Native.Node("child-root", typeof(Native.WriteLine)));
        var invoker = new RegisteredLeafInvocation();
        var options = new FixtureNativeOptions
        {
            RunRegisteredLeaf = (call, token) => invoker.RunAsync(scope.ServiceProvider, call, token)
        };
        Native.NativeExecutionModel Open() => new(new Native.WorkflowRegistry().Add(workflow).Add(child), options);

        var waiting = await NativeTurn.StartAsync(Open(), workflow);
        if (!declared)
        {
            Assert.Empty(waiting.Children);
            Assert.Equal(Contract.ActorStatus.Faulted, waiting.Status);
            Assert.Equal("hosted.workflow-reference-refused", waiting.SubStatus);
            return;
        }

        Assert.Equal(Contract.ActorStatus.Running, waiting.Status);
        var started = Assert.Single(waiting.Children);
        Assert.Equal("child", started.Start.Workflow);
        Assert.False(started.Detached);
        Assert.Equal("child-correlation", JsonSerializer.Deserialize<Native.NativeStart>(started.Start.Input!)!.CorrelationId);

        var notice = new Contract.ChildFinished(new("child-1"), faulted ? Contract.ActorStatus.Faulted : Contract.ActorStatus.Finished,
            faulted ? "{\"message\":\"private child failure\"}" : "{\"value\":42}", Final: true)
        {
            NoticeMetadata = hasReceipt ? "{\"IncidentCount\":1,\"IncidentIds\":[\"f3:incident:1\"]}" : null
        };
        var completed = await waiting.DeliverAsync(Open(), new Contract.Message("child-finished", Contract.Kinds.ChildFinished,
            JsonSerializer.Serialize(notice)));
        Assert.Equal(Contract.ActorStatus.Finished, completed.Status);
        Assert.Equal("child-1", completed.Output?["observed"]?["runId"]?.GetValue<string>());
        Assert.Equal(faulted ? "Faulted" : "Finished", completed.Output?["observed"]?["status"]?.GetValue<string>());
        Assert.Equal(faulted ? null : (int?)42, completed.Output?["observed"]?["output"]?["value"]?.GetValue<int>());
        Assert.Equal(hasReceipt ? 1 : (int?)null, completed.Output?["observed"]?["terminal"]?["incidentCount"]?.GetValue<int>());
        Assert.Equal(hasReceipt ? "f3:incident:1" : null, completed.Output?["observed"]?["terminal"]?["incidentIds"]?[0]?.GetValue<string>());
        Assert.DoesNotContain("private child failure", completed.Output!.ToJsonString());
    }

    [Fact]
    public void Child_terminal_receipt_preserves_total_and_bounds_identities_after_checkpoint_round_trip()
    {
        var state = new Native.NativeState { ChildIncidents = new Native.ChildTerminalReceipt() };
        var expected = Enumerable.Range(1, 45).Select(i => $"f{i}:incident:1").Order(StringComparer.Ordinal).ToArray();
        for (var index = 45; index > 20; index--)
            state.ChildIncidents.Record($"f{index}");

        var restored = JsonSerializer.Deserialize<Native.NativeState>(JsonSerializer.Serialize(state))!;
        Assert.NotNull(restored.ChildIncidents);
        for (var index = 20; index > 0; index--)
            restored.ChildIncidents.Record($"f{index}");

        var notice = Native.ChildTerminalReceipt.Read(JsonSerializer.Serialize(restored.ChildIncidents));
        Assert.NotNull(notice);
        Assert.Equal(45, notice.IncidentCount);
        Assert.Equal(expected[..32], notice.IncidentIds);
        Assert.True(notice.IncidentsTruncated);
        Assert.Null(JsonSerializer.Deserialize<Native.NativeState>("{}")!.ChildIncidents);
        Assert.Null(Native.ChildTerminalReceipt.Read("{}"));
    }

    [Declared.Activity("Tests.RunWait"), Declared.Version("1.0.0"), Declared.ActivityOutcome("Done")]
    public sealed class RunWait : Declared.StatefulActivity<Declared.RunEnded, string, Declared.RunEnded>
    {
        [Declared.ActivityInput(WorkflowReference = true)]
        public string Target { get; set; } = "";

        [Declared.ActivityInput]
        public string Reference { get; set; } = "";

        protected override ValueTask<Declared.ActivityTransition> ExecuteAsync(Declared.ActivityExecutionContext context, Declared.RunEnded? start) =>
            ValueTask.FromResult(Suspend("waiting", Declared.Wait.ForRun(new(Reference, CorrelationId: "child-correlation"))));

        protected override ValueTask<Declared.ActivityTransition> ResumeAsync(Declared.ActivityExecutionContext context,
            string state, Declared.RunEnded? payload) => ValueTask.FromResult(Complete(payload!));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Registered_detached_start_commits_the_allocated_id_or_refuses_the_whole_effect(bool validResult)
    {
        var services = new ServiceCollection();
        Declared.ActivityServiceCollectionExtensions.AddActivity<DetachedLeaf>(services);
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var registry = new KernelActivityRegistry(FixtureActivityRegistry(KernelHostCapabilities.All).All
            .Concat(scope.ServiceProvider.GetServices<Declared.ActivityRegistration>()), []);
        var dispatch = Node("dispatch", "Tests.DetachedLeaf",
            [Literal("Target", "child", "String"), Literal("ValidResult", validResult, "Boolean")],
            descriptorType: Declared.ActivityRegistry.CatalogConsumer);
        var root = Sequence("root", dispatch, SetOutput("store", "result", Result("Value", "dispatch", "$result")));
        var workflow = NativeExecutableMapper.Map(Executable(root), KernelHostCapabilities.All, definition: null, activityRegistry: registry);
        var child = new Native.Workflow("child", new Native.Node("child-root", typeof(Native.WriteLine)));
        var invoker = new RegisteredLeafInvocation();
        var model = new Native.NativeExecutionModel(new Native.WorkflowRegistry().Add(workflow).Add(child), new FixtureNativeOptions
        {
            RunRegisteredLeaf = (call, token) => invoker.RunAsync(scope.ServiceProvider, call, token)
        });

        var result = await NativeTurn.StartAsync(model, workflow);
        if (!validResult)
        {
            Assert.Equal(Contract.ActorStatus.Faulted, result.Status);
            Assert.Equal("hosted.transition-invalid", result.SubStatus);
            Assert.Empty(result.Children);
            return;
        }

        Assert.Equal(Contract.ActorStatus.Finished, result.Status);
        Assert.True(Assert.Single(result.Children).Detached);
        Assert.Equal("child-1", result.Output?["result"]?["runId"]?.GetValue<string>());
        Assert.Equal(42, result.Output?["result"]?["marker"]?.GetValue<int>());
    }

    [Declared.Activity("Tests.DetachedLeaf"), Declared.Version("1.0.0"), Declared.ActivityOutcome("Done")]
    public sealed class DetachedLeaf : Declared.IActivity
    {
        [Declared.ActivityInput(WorkflowReference = true)]
        public string Target { get; set; } = "";

        [Declared.ActivityInput]
        public bool ValidResult { get; set; }

        public ValueTask<Declared.ActivityTransition> ExecuteAsync(Declared.ActivityExecutionContext context) => ValueTask.FromResult(
            new Declared.ActivityTransition(Declared.ActivityTransitionKind.Complete,
                ValidResult ? JsonSerializer.SerializeToElement(new { runId = "placeholder", marker = 42 }) : JsonSerializer.SerializeToElement(0))
                .With(Declared.Effect.StartRun(new(Target), "runId")));
    }

    [Theory]
    [InlineData(null, null, null, null, "workflow.fault", "The workflow faulted.", null, null)]
    [InlineData(" order.failed ", " Order failed. ", " Order ", " Invalid ", "order.failed", "Order failed.", "Order", "Invalid")]
    public async Task Installed_Fault_preserves_defaults_and_classification(string? code, string? message, string? category, string? faultType,
        string expectedCode, string expectedMessage, string? expectedCategory, string? expectedFaultType)
    {
        var services = new ServiceCollection();
        new ActivitiesPrimitivesFeature().ConfigureServices(services);
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var installed = new LegacyActivitySource(scope.ServiceProvider.GetServices<RuntimeActivityRegistration>(), scope.ServiceProvider).Activities();
        var fault = Assert.Single(installed, registration => registration.Descriptor.Type == Types.Fault);
        Assert.IsType<Elsa.Activities.Primitives.Activities.Fault>(fault.Create(scope.ServiceProvider));
        var call = Call(new JsonObject { ["code"] = code, ["message"] = message, ["category"] = category, ["faultType"] = faultType })
            with { Activity = Types.Fault, CreateActivity = fault.Create };
        var transition = await new RegisteredLeafInvocation().RunAsync(scope.ServiceProvider, call, CancellationToken.None);

        Assert.Equal(Native.TransitionKind.Fault, transition.Kind);
        Assert.Equal((expectedCode, expectedMessage, expectedCategory, expectedFaultType),
            (transition.Fault!.Code, transition.Fault.Message, transition.Fault.Category, transition.Fault.FaultType));
    }

    [Fact]
    public async Task Installed_Delay_uses_the_registered_wait_and_resumes_its_saved_timer()
    {
        var services = new ServiceCollection();
        new Elsa.Activities.Scheduling.KernelActivitiesSchedulingFeature().ConfigureServices(services);
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var installed = scope.ServiceProvider.GetServices<Declared.ActivityRegistration>();
        var registry = new KernelActivityRegistry(installed, []);
        var registration = Assert.Single(registry.All, candidate => candidate.Descriptor.Type == Types.Delay);
        Assert.IsType<Elsa.Activities.Scheduling.Activities.Delay>(registration.Create(scope.ServiceProvider));
        var delay = Node("delay", Types.Delay, [Literal("Duration", "00:00:02", "TimeSpan")]);
        var workflow = NativeExecutableMapper.Map(Executable(delay), KernelHostCapabilities.All, definition: null, activityRegistry: registry);
        var invoker = new RegisteredLeafInvocation();
        var model = new Native.NativeExecutionModel(new Native.WorkflowRegistry().Add(workflow), new FixtureNativeOptions
        {
            RunRegisteredLeaf = (call, token) => invoker.RunAsync(scope.ServiceProvider, call, token)
        });

        var waiting = await NativeTurn.StartAsync(model, workflow);
        Assert.Equal(Contract.ActorStatus.Running, waiting.Status);
        Assert.Equal("timer", Assert.Single(waiting.Native.Waits).Value.Kind);
        Assert.Equal(Contract.ActorStatus.Finished, (await waiting.ResumeAsync(model)).Status);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_registered_completion_translates_only_boundary_exit_effects(bool includePublication)
    {
        using var services = new ServiceCollection().BuildServiceProvider();
        var call = Call(new JsonObject()) with { CreateActivity = _ => new ExitLeaf(includePublication) };

        var transition = await new RegisteredLeafInvocation().RunAsync(services, call, CancellationToken.None);

        if (includePublication)
        {
            Assert.Equal(Native.TransitionKind.Fault, transition.Kind);
            Assert.Equal("hosted.transition-invalid", transition.Fault?.Code);
            return;
        }

        Assert.Equal(Native.TransitionKind.Complete, transition.Kind);
        var exit = Assert.IsType<Native.ExitEffect>(Assert.Single(transition.Effects!));
        Assert.Equal(["approved", "notify"], exit.Outcomes);
    }

    private sealed class ExitLeaf(bool includePublication) : Declared.IActivity
    {
        public ValueTask<Declared.ActivityTransition> ExecuteAsync(Declared.ActivityExecutionContext context)
        {
            var transition = new Declared.ActivityTransition(Declared.ActivityTransitionKind.Complete)
                .With(Declared.Effect.Exit("approved"), Declared.Effect.Exit("notify"));
            if (includePublication)
                transition = transition.With(Declared.Effect.Publish("example", null));
            return ValueTask.FromResult(transition);
        }
    }

    [Theory]
    [InlineData("Optional", null, false, "Omitted")]
    [InlineData("Optional", "null", false, "Null")]
    [InlineData("Optional", "null", true, "Null")]
    [InlineData("Optional", "false", false, "False")]
    [InlineData("Strict", null, false, "Undefined")]
    [InlineData("Strict", "false", false, "False")]
    [InlineData("Strict", "null", false, null)]
    [InlineData("Strict", "null", true, null)]
    public async Task Registered_typed_json_inputs_preserve_presence_under_the_declared_null_policy(
        string key, string? json, bool defaultOnNull, string? expectedKind)
    {
        var services = new ServiceCollection();
        Declared.ActivityServiceCollectionExtensions.AddActivity<JsonInputLeaf>(services);
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var registrations = scope.ServiceProvider.GetServices<Declared.ActivityRegistration>();
        var registry = new KernelActivityRegistry(FixtureActivityRegistry(KernelHostCapabilities.All).All.Concat(registrations), []);
        var leaf = Node("leaf", JsonInputAlias, json is null ? [] : [Literal(key, JsonNode.Parse(json), "JsonElement")],
            descriptorType: Declared.ActivityRegistry.CatalogConsumer);
        var root = Sequence("root", leaf, SetOutput("store", "observed", Result("Value", "leaf", "$result")));
        var executable = WithValuePolicies(Executable(root), new WorkflowValuePolicies(DefaultOnNull: defaultOnNull));
        var workflow = NativeExecutableMapper.Map(executable, KernelHostCapabilities.All, definition: null, activityRegistry: registry);
        var invoker = new RegisteredLeafInvocation();

        var turn = await NativeTurn.StartAsync(workflow, new FixtureNativeOptions
        {
            RunRegisteredLeaf = (call, token) => invoker.RunAsync(scope.ServiceProvider, call, token)
        });

        if (expectedKind is null)
        {
            Assert.Equal(Contract.ActorStatus.Faulted, turn.Status);
            Assert.Equal("VF-ACT-004", turn.SubStatus);
            Assert.Equal("VF-ACT-004: JsonInputLeaf's input 'Strict' does not accept null.", turn.Output?["Message"]?.GetValue<string>());
        }
        else
        {
            Assert.Equal(Contract.ActorStatus.Finished, turn.Status);
            var member = JsonNamingPolicy.CamelCase.ConvertName(key);
            Assert.Equal(expectedKind, turn.Output?["observed"]?[member]?.GetValue<string>());
        }
    }

    [Declared.Activity(JsonInputAlias), Declared.Version("1.0.0"), Declared.ActivityOutcome("Done")]
    public sealed class JsonInputLeaf : Declared.Activity<JsonInputKinds>
    {
        [Declared.ActivityInput]
        public JsonElement? Optional { get; set; }

        [Declared.ActivityInput]
        public JsonElement Strict { get; set; }

        protected override ValueTask<Declared.ActivityTransition> ExecuteAsync(Declared.ActivityExecutionContext context) =>
            ValueTask.FromResult(Complete(new JsonInputKinds(Optional?.ValueKind.ToString() ?? "Omitted", Strict.ValueKind.ToString())));
    }

    public sealed record JsonInputKinds(string Optional, string Strict);

    [Theory]
    [InlineData("{\"contact\":{\"name\":null},\"kind\":\"partner\"}", null)]
    [InlineData("{\"contact\":{\"name\":\"Pat\"},\"kind\":\"partner\"}", null)]
    [InlineData("{\"contact\":{},\"kind\":\"partner\"}", "contact.name")]
    [InlineData("{\"contact\":null,\"kind\":\"partner\"}", "contact.name")]
    [InlineData("{\"contact\":{\"name\":null},\"kind\":null}", "kind")]
    [InlineData("{\"contact\":{\"name\":null}}", "kind")]
    public async Task Required_registered_projections_distinguish_null_from_an_absent_path(string result, string? missing)
    {
        var services = new ServiceCollection();
        Declared.ActivityServiceCollectionExtensions.AddActivity<ProjectedLeaf>(services);
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var registry = new KernelActivityRegistry(scope.ServiceProvider.GetServices<Declared.ActivityRegistration>(), []);
        var leaf = Node("leaf", RequiredProjectionAlias, [Literal("Json", result, "String")],
            descriptorType: Declared.ActivityRegistry.CatalogConsumer);
        var workflow = NativeExecutableMapper.Map(Executable(leaf), KernelHostCapabilities.All, definition: null, activityRegistry: registry);
        var recoveryNode = Assert.Single(Native.NativeRecoveryMaterial.Describe(workflow)["nodes"]!.AsArray());
        Assert.Equal(new[] { "kind", "contact.name" }, recoveryNode!["Hosted"]!["RequiredPaths"]!.Deserialize<string[]>());
        var invoker = new RegisteredLeafInvocation();

        var turn = await NativeTurn.StartAsync(workflow, new FixtureNativeOptions
        {
            RunRegisteredLeaf = (call, token) => invoker.RunAsync(scope.ServiceProvider, call, token)
        });

        Assert.Equal(missing is null ? Contract.ActorStatus.Finished : Contract.ActorStatus.Faulted, turn.Status);
        if (missing is not null)
        {
            Assert.Equal("hosted.result-missing", turn.SubStatus);
            Assert.Contains($"'{missing}'", turn.Output?["Message"]?.GetValue<string>(), StringComparison.Ordinal);
        }
    }

    [Fact]
    public void A_newer_clr_registration_preserves_implicit_and_explicit_output_paths()
    {
        const string pin = "1.0.0-rc.1";
        var services = new ServiceCollection();
        Declared.ActivityServiceCollectionExtensions.AddActivity<ProjectedLeaf>(services);
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var registration = Assert.Single(scope.ServiceProvider.GetServices<Declared.ActivityRegistration>());
        var registry = new KernelActivityRegistry([registration], []);
        var payload = JsonSerializer.SerializeToElement(new { typeAlias = RequiredProjectionAlias });
        var activation = new ActivityActivationRequirement(typeof(ClrActivityDescriptor).FullName!, RequiredProjectionAlias);
        var text = new ValueTypeDescriptor("String");
        var result = new ActivityResultContract(new ValueTypeDescriptor(registration.Descriptor.Result!.Type), true, ActivityValuePolicy.Default,
            [new("Kind", "kind", text, true, ActivityValuePolicy.Default), new("Name", "contact.name", text, true, ActivityValuePolicy.Default)]);
        var contract = new ActivityContract(RequiredProjectionAlias, pin, activation.DescriptorKind, payload, [], result, ["Done"], activation);
        var leaf = new ExecutableNode("leaf", "leaf", RequiredProjectionAlias, pin,
            new RuntimeActivityDescriptor(WellKnownRuntimeActivityConsumers.ClrActivity, "1", payload),
            new Dictionary<string, RuntimeInputBinding>(), new Dictionary<string, RuntimeOutputCapture>(),
            new Dictionary<string, string>(), activityContract: contract);

        var workflow = NativeExecutableMapper.Map(Executable(leaf), KernelHostCapabilities.All, definition: null, activityRegistry: registry);

        Assert.Equal(pin, workflow.Root.Hosted!.PinnedVersion);
        Assert.Equal(["kind", "contact.name"], workflow.Root.Hosted.RequiredResultPaths.Select(path => path.Path));
    }

    [Declared.Activity(RequiredProjectionAlias), Declared.Version("1.0.0"), Declared.ActivityOutcome("Done")]
    public sealed class ProjectedLeaf : Declared.Activity<ProjectedResult>
    {
        [Declared.ActivityInput]
        public string Json { get; set; } = "";

        protected override ValueTask<Declared.ActivityTransition> ExecuteAsync(Declared.ActivityExecutionContext context) =>
            ValueTask.FromResult(new Declared.ActivityTransition(Declared.ActivityTransitionKind.Complete,
                JsonSerializer.Deserialize<JsonElement>(Json)));
    }

    public sealed record ProjectedResult(
        [property: Declared.Output(Path = "contact.name")] string? Name,
        [property: Declared.Output] string Kind);

    [Theory]
    [InlineData("null")]
    [InlineData("2.25")]
    [InlineData("{\"MixedCase\":[false,7]}")]
    public async Task Registered_Inline_commits_its_required_result_including_explicit_null(string json)
    {
        var services = new ServiceCollection();
        new ActivitiesPrimitivesFeature().ConfigureServices(services);
        new WorkflowsRuntimeKernelFeature().ConfigureServices(services);
        using var provider = services.BuildServiceProvider();
        var value = JsonNode.Parse(json);
        var workflow = MapRegisteredPrimitive<Elsa.Activities.Primitives.Activities.Inline>(provider,
            Literal("Expression", value, "Any"),
            node => Sequence("root", node, SetOutput("store", "observed", Result("Value", node.ExecutableNodeId, "$result"))));
        using var scope = provider.CreateScope();
        var invoker = new RegisteredLeafInvocation();

        var turn = await NativeTurn.StartAsync(workflow, new FixtureNativeOptions
        {
            RunRegisteredLeaf = (call, token) => invoker.RunAsync(scope.ServiceProvider, call, token)
        });

        Assert.Equal(Contract.ActorStatus.Finished, turn.Status);
        Assert.True(Assert.IsType<JsonObject>(turn.Output).TryGetPropertyValue("observed", out var observed));
        Assert.True(JsonNode.DeepEquals(value, observed));
    }

    [Theory]
    [InlineData("[\"first\",2,true,null,\"last\"]", true)]
    [InlineData("{\"not\":\"a list\"}", false)]
    [InlineData("[\"first\",{\"not\":\"a line\"}]", false)]
    public async Task Registered_WriteLines_preserves_scalar_coercion_and_invalid_list_faults(string json, bool valid)
    {
        var services = new ServiceCollection();
        new ActivitiesPrimitivesFeature().ConfigureServices(services);
        new WorkflowsRuntimeKernelFeature().ConfigureServices(services);
        using var provider = services.BuildServiceProvider();
        var input = Literal("Lines", JsonNode.Parse(json));
        if (valid)
        {
            var property = typeof(Elsa.Activities.Primitives.Activities.WriteLines).GetProperty("Lines")!;
            var conversion = JsonConversionContract.For(property.PropertyType, property);
            Assert.Equal(["first", "2", "true", "", "last"],
                Assert.IsType<List<string>>(conversion.Read(input.LiteralValue!.Value, property.PropertyType)));
        }

        var workflow = MapRegisteredPrimitive<Elsa.Activities.Primitives.Activities.WriteLines>(provider, input, leaf => leaf);
        using var scope = provider.CreateScope();
        var invoker = new RegisteredLeafInvocation();

        var turn = await NativeTurn.StartAsync(workflow, new FixtureNativeOptions
        {
            RunRegisteredLeaf = (call, token) => invoker.RunAsync(scope.ServiceProvider, call, token)
        });

        Assert.Equal(valid ? Contract.ActorStatus.Finished : Contract.ActorStatus.Faulted, turn.Status);
        if (!valid)
            Assert.Equal("writelines.lines.invalid", turn.SubStatus);
    }

    private static Native.Workflow MapRegisteredPrimitive<TActivity>(IServiceProvider services, RuntimeInputBinding input,
        Func<ExecutableNode, ExecutableNode> arrange)
    {
        using var scope = services.CreateScope();
        var installed = scope.ServiceProvider.GetRequiredService<Declared.IActivityRegistry>();
        var activity = Assert.Single(installed.All, candidate => candidate.ImplementationType == typeof(TActivity));
        var registration = activity.Descriptor;
        var registry = new KernelActivityRegistry(
            FixtureActivityRegistry(KernelHostCapabilities.All).All.Where(item => item.Descriptor.Type != registration.Type).Append(activity), []);
        var clrKind = typeof(ClrActivityDescriptor).FullName!;
        var descriptor = JsonSerializer.SerializeToElement(new { typeAlias = registration.Type });
        var contract = new ActivityContract(registration.Type, registration.Version, clrKind, descriptor,
            [new(input.InputKey, input.InputKey, input.TargetType, isRequired: false, isNullable: true, hasDefault: false, null, ActivityValuePolicy.Default)],
            new ActivityResultContract(new ValueTypeDescriptor(registration.Result!.Type), isRequired: true, ActivityValuePolicy.Default, []), ["Done"],
            new ActivityActivationRequirement(clrKind, registration.Type), SideEffectProfile.ReplaySafe);
        var leaf = new ExecutableNode("leaf", "leaf", registration.Type, registration.Version,
            new RuntimeActivityDescriptor(WellKnownRuntimeActivityConsumers.ClrActivity, "1", descriptor),
            new Dictionary<string, RuntimeInputBinding> { [input.InputKey] = input }, new Dictionary<string, string>(), activityContract: contract);
        var workflow = NativeExecutableMapper.Map(Executable(arrange(leaf)), KernelHostCapabilities.All, definition: null, activityRegistry: registry);
        Assert.Equal(typeof(Native.RegisteredLeaf), workflow.Nodes["leaf"].Type);
        return workflow;
    }

    [Fact]
    public void An_installed_activity_maps_to_a_hosted_node_with_its_inputs_by_key()
    {
        var workflow = MapPrototype(Executable(Installed("producer", Literal("customerId", "cust-7", "String"))));

        var node = workflow.Nodes["producer"];
        Assert.Equal(typeof(Native.RegisteredLeaf), node.Type);
        Assert.Equal(new Native.HostedActivityRef(Alias, External: true) { Outcomes = ["Done", "Found"] }, node.Hosted);
        Assert.Equal("cust-7", Assert.IsType<Native.LiteralBinding>(node.Inputs["customerId"]).Value!.GetValue<string>());
    }

    [Fact]
    public void A_replay_safe_installed_activity_is_not_external()
    {
        var workflow = MapPrototype(Executable(Installed("producer", sideEffects: SideEffectProfile.ReplaySafe)));

        Assert.False(workflow.Nodes["producer"].Hosted!.External);
    }

    [Fact]
    public void A_result_read_uses_the_installed_contract_paths()
    {
        var root = Sequence("root", Installed("producer"),
            WriteLine("whole", Result("text", "producer", "$result")),
            WriteLine("projection", Result("text", "producer", "Customer")),
            WriteLine("member", ResultMember("text", "producer", "Customer", "display_name")));

        var workflow = MapPrototype(Executable(root));

        Assert.Equal(new Native.ResultBinding("producer", ""), Read(workflow, "whole"));
        Assert.Equal(new Native.ResultBinding("producer", "customer"), Read(workflow, "projection"));
        Assert.Equal(new Native.ResultBinding("producer", "customer") { Member = new("display_name") }, Read(workflow, "member"));
    }

    [Fact]
    public void A_read_of_a_result_the_installed_contract_does_not_declare_is_refused()
    {
        var root = Sequence("root", Installed("producer"), WriteLine("consumer", Result("text", "producer", "Missing")));

        var refused = Assert.Throws<NativeMappingRefusedException>(() => MapPrototype(Executable(root)));

        Assert.Contains("has no result 'Missing'", refused.Message, StringComparison.Ordinal);
        Assert.Contains("Customer", refused.Message, StringComparison.Ordinal);
    }

    // A credential input and background placement run (spec 1263); child activities are still refused.
    [Fact]
    public void What_an_installed_activity_cannot_do_on_this_host_yet_is_refused()
    {
        var input = new ActivityInputContract("body", "Body", new ValueTypeDescriptor("String"), false, true, false, null, ActivityValuePolicy.Default)
        {
            IsStructureInput = true
        };
        var node = Installed("producer", extraInputs: [input]);

        var refused = Assert.Throws<NativeMappingRefusedException>(() => MapPrototype(Executable(node)));

        Assert.Equal("producer", refused.Node);
        Assert.Equal(NativeMappingRefusedException.BindingUnsupported, refused.Code);
        Assert.Equal("body", refused.Input);
        Assert.Contains("takes child activities", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void An_installed_activity_with_a_connection_input_maps_to_a_hosted_node()
    {
        var connection = new ActivityInputContract("connection", "Connection", new ValueTypeDescriptor("Object"), false, true, false, null,
            ActivityValuePolicy.Default, connectionType: "http");

        var workflow = MapPrototype(Executable(Installed("caller", extraInputs: [connection])));

        Assert.Equal(typeof(Native.RegisteredLeaf), workflow.Nodes["caller"].Type);
    }

    [Fact]
    public async Task An_installed_activity_reads_its_connection_reference_and_resolves_it_itself()
    {
        var runner = new FixtureClrLeafInvocation(new Registry((Alias, typeof(ConnectionInput))));
        var services = new ServiceCollection().AddSingleton<ConnectionLog>().BuildServiceProvider();

        var transition = await runner.RunAsync(services, Call(new JsonObject { ["connection"] = new JsonObject { ["connection"] = "crm", ["type"] = "http" } }),
            CancellationToken.None);

        Assert.Equal(Native.TransitionKind.Complete, transition.Kind);
        Assert.Equal(new ConnectionReference("crm", "http"), services.GetRequiredService<ConnectionLog>().Seen);
    }

    [Fact]
    public async Task A_run_the_host_applies_no_connections_to_refuses_a_bound_connection_before_the_activity_runs()
    {
        var runner = new FixtureClrLeafInvocation(new Registry((Alias, typeof(ConnectionInput))));
        var services = new ServiceCollection().AddSingleton<ConnectionLog>().BuildServiceProvider();

        var transition = await runner.RunAsync(services, Call(new JsonObject { ["connection"] = new JsonObject { ["connection"] = "crm", ["type"] = "http" } }),
            CancellationToken.None, appliesConnections: false);

        Assert.Equal(Native.TransitionKind.Fault, transition.Kind);
        Assert.Equal(WorkflowConnectionAdmission.NotAdmittedCode, transition.Fault!.Code);
        Assert.Null(services.GetRequiredService<ConnectionLog>().Seen);
    }

    // Spec 1260: the refusal says it is about the run and not the connection, that the host applies its connections only to
    // runs of its own tenant, and what the author can do, naming the activity and its input.
    [Fact]
    public async Task A_refused_bound_connection_says_the_run_is_not_admitted_and_what_the_author_can_do()
    {
        var runner = new FixtureClrLeafInvocation(new Registry((Alias, typeof(ConnectionInput))));
        var services = new ServiceCollection().AddSingleton<ConnectionLog>().BuildServiceProvider();

        var transition = await runner.RunAsync(services, Call(new JsonObject { ["connection"] = new JsonObject { ["connection"] = "crm", ["type"] = "http" } }),
            CancellationToken.None, appliesConnections: false);

        var message = transition.Fault!.Message;
        Assert.Equal(WorkflowConnectionAdmission.NotAdmittedMessage("ConnectionInput's connection input 'connection'"), message);
        Assert.StartsWith("ConnectionInput's connection input 'connection' is not applied to this run.", message, StringComparison.Ordinal);
        Assert.Contains("The refusal is about the run, not the connection", message, StringComparison.Ordinal);
        Assert.Contains("only to runs of its own tenant", message, StringComparison.Ordinal);
        Assert.Contains("Run the workflow in the host's tenant", message, StringComparison.Ordinal);
        Assert.Contains("run the step without it", message, StringComparison.Ordinal);
        Assert.DoesNotContain("unavailable", message, StringComparison.OrdinalIgnoreCase);
    }

    // Spec 1260: a connector throws its applicator's refusal (a ConnectionUnavailableException with the not-admitted code). The
    // step records that code and the refusal's own message, not "exception" and the exception's type name.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_thrown_not_admitted_refusal_faults_the_step_with_its_code_and_message(bool revealed)
    {
        var runner = new FixtureClrLeafInvocation(new Registry((Alias, typeof(ThrowsClassified))));
        await using var services = new ServiceCollection().AddScoped<IRuntimeSecretMask, DefaultRuntimeSecretMask>().BuildServiceProvider();
        await using var scope = services.CreateAsyncScope();
        var refusal = WorkflowConnectionAdmission.NotAdmittedMessage("The connection 'crm'");

        var transition = await runner.RunAsync(scope.ServiceProvider, Call(new JsonObject
        {
            ["code"] = WorkflowConnectionAdmission.NotAdmittedCode, ["message"] = refusal, ["reveal"] = revealed
        }), CancellationToken.None, appliesConnections: false);

        Assert.Equal(Native.TransitionKind.Fault, transition.Kind);
        Assert.Equal(WorkflowConnectionAdmission.NotAdmittedCode, transition.Fault!.Code);
        Assert.Equal(revealed ? refusal + " [secret:crm]" : refusal, transition.Fault.Message);
        Assert.False(scope.ServiceProvider.GetRequiredService<IRuntimeSecretMask>().HasRegistrations("producer"));
    }

    // A long refusal is masked before it is cut, so a secret across the cut does not leak in part.
    [Fact]
    public async Task A_long_thrown_refusal_is_masked_before_it_is_cut()
    {
        var runner = new FixtureClrLeafInvocation(new Registry((Alias, typeof(ThrowsClassified))));
        await using var services = new ServiceCollection().AddScoped<IRuntimeSecretMask, DefaultRuntimeSecretMask>().BuildServiceProvider();
        await using var scope = services.CreateAsyncScope();
        // The fixture appends " " and the secret, so the secret starts four characters before the cut.
        var padding = new string('x', 2048 - 5);

        var transition = await runner.RunAsync(scope.ServiceProvider, Call(new JsonObject
        {
            ["code"] = WorkflowConnectionAdmission.NotAdmittedCode, ["message"] = padding, ["reveal"] = true
        }), CancellationToken.None, appliesConnections: false);

        var message = transition.Fault!.Message;
        Assert.Equal(2048, message.Length);
        Assert.Equal(padding + " [sec", message);
        Assert.DoesNotContain(RevealsSecret.Token[..4], message, StringComparison.Ordinal);
    }

    // Only the not-admitted code, and only in a run the host applies no connections to: any other classified exception goes on
    // to the hosted activity's boundary as before.
    [Theory]
    [InlineData("ConnectionUnavailable", false)]
    [InlineData(WorkflowConnectionAdmission.NotAdmittedCode, true)]
    public async Task Any_other_thrown_exception_is_left_to_the_hosted_boundary(string code, bool appliesConnections)
    {
        var runner = new FixtureClrLeafInvocation(new Registry((Alias, typeof(ThrowsClassified))));
        var services = new ServiceCollection().BuildServiceProvider();

        var thrown = await Assert.ThrowsAsync<ClassifiedException>(() => runner.RunAsync(services,
            Call(new JsonObject { ["code"] = code, ["message"] = "Refused." }), CancellationToken.None, appliesConnections).AsTask());

        Assert.Equal(code, ((IRuntimeFaultClassification)thrown).FailureCode);
    }

    [Fact]
    public async Task A_run_the_host_applies_no_connections_to_closes_its_scopes_admission_before_the_activity_runs()
    {
        var runner = new FixtureClrLeafInvocation(new Registry((Alias, typeof(BuildsItsOwnReference))));
        var services = new ServiceCollection().AddScoped<WorkflowConnectionAdmission>().AddSingleton<ConnectionLog>().BuildServiceProvider();
        await using var scope = services.CreateAsyncScope();

        var transition = await runner.RunAsync(scope.ServiceProvider, Call([]), CancellationToken.None, appliesConnections: false);

        // The activity built its reference without a connection input; the closed admission is what an applicator refuses on,
        // and it was already closed when the activity ran.
        Assert.Equal(Native.TransitionKind.Complete, transition.Kind);
        Assert.Null(scope.ServiceProvider.GetRequiredService<ConnectionLog>().Seen);
        Assert.False(scope.ServiceProvider.GetRequiredService<WorkflowConnectionAdmission>().Applies);
    }

    // Spec 1261: the shell's own Test Run namespace, as the hosting feature derives it, gets the shell tenant's connections
    // through the one method both connection paths ask; a shell that takes no Test Runs gives that namespace none.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_shell_gives_its_own_Test_Runs_its_tenants_connections(bool takesTestRuns)
    {
        var tenant = Elsa.ActorFoundation.Hosting.EmbeddedTenant.Bind(Elsa.Persistence.Core.Models.PersistenceScope.DefaultValue);
        var testTenant = Elsa.ActorFoundation.Hosting.EmbeddedTenant.Isolate(tenant, "workflow-test-run");
        var shell = new Elsa.Workflows.Runtime.KernelHosting.KernelShellRuntime(null!, null!, null!, null!,
            new(tenant.Tenant), tenant, null!, TimeProvider.System, testTenant: takesTestRuns ? testTenant : null);

        Assert.Equal(tenant.Tenant, shell.ConnectionTenantFor(tenant.Tenant));
        Assert.Equal(takesTestRuns ? tenant.Tenant : null, shell.ConnectionTenantFor(testTenant.Tenant));
        Assert.Null(shell.ConnectionTenantFor(Elsa.ActorFoundation.Hosting.EmbeddedTenant.Isolate(tenant, "another-purpose").Tenant));
    }

    // Spec 1261: a direct Test Run's actors live in the shell's private Test Run namespace, which belongs to the shell's
    // tenant, so it gets the shell tenant's connections; any other scope gets none.
    [Theory]
    [InlineData("default", "elsa-private-test", "default")]
    [InlineData("elsa-private-test", "elsa-private-test", "default")]
    [InlineData("default", null, "default")]
    [InlineData("elsa-private-other-shell", "elsa-private-test", null)]
    [InlineData("ELSA-PRIVATE-TEST", "elsa-private-test", null)]
    [InlineData("Default", "elsa-private-test", null)]
    [InlineData("other", "elsa-private-test", null)]
    [InlineData("elsa-private-test", null, null)]
    [InlineData(null, "elsa-private-test", null)]
    [InlineData(null, null, null)]
    public void A_shell_applies_its_tenants_connections_only_to_its_own_runs_and_its_own_Test_Runs(string? admitted, string? testTenant,
        string? applied) =>
        Assert.Equal(applied, Elsa.Workflows.Runtime.KernelHosting.KernelShellRuntime.ConnectionTenant(admitted, "default", testTenant));

    [Fact]
    public async Task A_run_of_the_hosts_tenant_leaves_its_scopes_admission_open()
    {
        var runner = new FixtureClrLeafInvocation(new Registry((Alias, typeof(BuildsItsOwnReference))));
        var services = new ServiceCollection().AddScoped<WorkflowConnectionAdmission>().AddSingleton<ConnectionLog>().BuildServiceProvider();
        await using var scope = services.CreateAsyncScope();

        await runner.RunAsync(scope.ServiceProvider, Call([]), CancellationToken.None);

        Assert.True(scope.ServiceProvider.GetRequiredService<WorkflowConnectionAdmission>().Applies);
    }

    [Fact]
    public async Task A_connection_input_declared_on_a_base_property_is_refused_in_a_run_the_host_applies_no_connections_to()
    {
        var runner = new FixtureClrLeafInvocation(new Registry((Alias, typeof(InheritsConnectionInput))));
        var services = new ServiceCollection().AddSingleton<ConnectionLog>().BuildServiceProvider();

        var transition = await runner.RunAsync(services, Call(new JsonObject { ["connection"] = new JsonObject { ["connection"] = "crm", ["type"] = "http" } }),
            CancellationToken.None, appliesConnections: false);

        Assert.Equal(WorkflowConnectionAdmission.NotAdmittedCode, transition.Fault?.Code);
        Assert.Null(services.GetRequiredService<ConnectionLog>().Seen);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_run_the_host_applies_no_connections_to_runs_an_activity_whose_connection_is_not_bound(bool explicitNull)
    {
        var runner = new FixtureClrLeafInvocation(new Registry((Alias, typeof(ConnectionInput))));
        var services = new ServiceCollection().AddSingleton<ConnectionLog>().BuildServiceProvider();
        var inputs = explicitNull ? new JsonObject { ["connection"] = null } : [];

        var transition = await runner.RunAsync(services, Call(inputs), CancellationToken.None, appliesConnections: false);

        Assert.Equal(Native.TransitionKind.Complete, transition.Kind);
    }

    [Theory]
    [InlineData("throw", "exception")]
    [InlineData("fault", "connection.refused")]
    public async Task What_an_installed_activity_revealed_from_a_secret_is_masked_in_its_fault_and_then_released(string mode, string code)
    {
        var runner = new FixtureClrLeafInvocation(new Registry((Alias, typeof(RevealsSecret))));
        await using var services = new ServiceCollection().AddScoped<IRuntimeSecretMask, DefaultRuntimeSecretMask>().BuildServiceProvider();
        await using var scope = services.CreateAsyncScope();

        var transition = await runner.RunAsync(scope.ServiceProvider, Call(new JsonObject { ["mode"] = mode }), CancellationToken.None);

        Assert.Equal(Native.TransitionKind.Fault, transition.Kind);
        Assert.Equal(code, transition.Fault!.Code);
        Assert.DoesNotContain(RevealsSecret.Token, transition.Fault.Message, StringComparison.Ordinal);
        Assert.Contains("[secret:crm]", transition.Fault.Message, StringComparison.Ordinal);
        Assert.False(scope.ServiceProvider.GetRequiredService<IRuntimeSecretMask>().HasRegistrations("producer"));
    }

    [Fact]
    public async Task What_an_installed_activity_revealed_is_masked_when_its_disposal_throws()
    {
        var runner = new FixtureClrLeafInvocation(new Registry((Alias, typeof(LeaksOnDispose))));
        await using var services = new ServiceCollection().AddScoped<IRuntimeSecretMask, DefaultRuntimeSecretMask>().BuildServiceProvider();
        await using var scope = services.CreateAsyncScope();

        var transition = await runner.RunAsync(scope.ServiceProvider, Call([]), CancellationToken.None);

        Assert.Equal(Native.TransitionKind.Fault, transition.Kind);
        Assert.Equal("exception", transition.Fault!.Code);
        Assert.DoesNotContain(RevealsSecret.Token, transition.Fault.Message, StringComparison.Ordinal);
        Assert.Contains("[secret:crm]", transition.Fault.Message, StringComparison.Ordinal);
        Assert.False(scope.ServiceProvider.GetRequiredService<IRuntimeSecretMask>().HasRegistrations("producer"));
    }

    // The kernel shell runs each activation in its own scope; a scoped service that throws while that scope is disposed is
    // masked too, because the runner disposes the scope before it releases what the activity revealed.
    [Fact]
    public async Task What_an_installed_activity_revealed_is_masked_when_its_run_scope_fails_to_dispose()
    {
        var runner = new FixtureClrLeafInvocation(new Registry((Alias, typeof(UsesLeakyClient))));
        await using var services = new ServiceCollection()
            .AddScoped<IRuntimeSecretMask, DefaultRuntimeSecretMask>()
            .AddScoped<LeakyClient>()
            .BuildServiceProvider();
        var scope = services.CreateAsyncScope();
        var mask = scope.ServiceProvider.GetRequiredService<IRuntimeSecretMask>();

        var transition = await runner.RunInScopeAsync(scope, Call([]), CancellationToken.None, appliesConnections: true);

        Assert.Equal(Native.TransitionKind.Fault, transition.Kind);
        Assert.Equal("exception", transition.Fault!.Code);
        Assert.DoesNotContain(RevealsSecret.Token, transition.Fault.Message, StringComparison.Ordinal);
        Assert.Contains("[secret:crm]", transition.Fault.Message, StringComparison.Ordinal);
        Assert.False(mask.HasRegistrations("producer"));
    }

    // A replacement mask may forget its values when its scope disposes it; the runner masks the outcome before then.
    [Theory]
    [InlineData("fault")]
    [InlineData("throw")]
    public async Task A_replacement_mask_that_forgets_on_disposal_still_masks_the_outcome(string mode)
    {
        var runner = new FixtureClrLeafInvocation(new Registry((Alias, typeof(RevealsSecret))));
        await using var services = new ServiceCollection().AddScoped<IRuntimeSecretMask, ForgetsOnDisposalMask>().BuildServiceProvider();
        var scope = services.CreateAsyncScope();

        var transition = await runner.RunInScopeAsync(scope, Call(new JsonObject { ["mode"] = mode }), CancellationToken.None,
            appliesConnections: true);

        Assert.Equal(Native.TransitionKind.Fault, transition.Kind);
        Assert.DoesNotContain(RevealsSecret.Token, transition.Fault!.Message, StringComparison.Ordinal);
        Assert.Contains("[secret:crm]", transition.Fault.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_completed_installed_activity_releases_what_it_revealed()
    {
        var runner = new FixtureClrLeafInvocation(new Registry((Alias, typeof(RevealsSecret))));
        await using var services = new ServiceCollection().AddScoped<IRuntimeSecretMask, DefaultRuntimeSecretMask>().BuildServiceProvider();
        await using var scope = services.CreateAsyncScope();

        var transition = await runner.RunAsync(scope.ServiceProvider, Call(new JsonObject { ["mode"] = "complete" }), CancellationToken.None);

        Assert.Equal(Native.TransitionKind.Complete, transition.Kind);
        Assert.False(scope.ServiceProvider.GetRequiredService<IRuntimeSecretMask>().HasRegistrations("producer"));
    }

    [Fact]
    public void A_host_refuses_an_installed_activity_it_does_not_know()
    {
        var installed = new FixtureClrLeafInvocation(new Registry());

        var refused = Assert.Throws<NativeMappingRefusedException>(() =>
            PrototypeExecutableMapper.Map(Executable(Installed("producer")), KernelHostCapabilities.All, installed.Refusal));

        Assert.Equal((NativeMappingRefusedException.ActivityUnsupported, "producer"), (refused.Code, refused.Node));
        Assert.Equal($"{Alias} is an activity this host does not know. Remove the node, or replace it with an activity this host runs.", refused.Reason);
    }

    [Fact]
    public void A_host_refuses_an_installed_activity_that_waits()
    {
        var installed = new FixtureClrLeafInvocation(new Registry((Alias, typeof(WaitingActivity))));

        var refused = Assert.Throws<NativeMappingRefusedException>(() =>
            PrototypeExecutableMapper.Map(Executable(Installed("producer")), KernelHostCapabilities.All, installed.Refusal));

        Assert.Contains("WaitingActivity waits before it finishes", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_installed_activity_runs_with_its_services_and_inputs_and_answers_its_result()
    {
        var (runner, services) = Runner();

        var transition = await runner.RunAsync(services, Call(new JsonObject { ["customerId"] = "cust-9" }), CancellationToken.None);

        Assert.Equal(Native.TransitionKind.Complete, transition.Kind);
        Assert.Equal("Found", transition.Outcome);
        Assert.Equal("""{"customer":{"customerId":"cust-9","display_name":"Customer from directory","nickname":null},"attempt":"producer:attempt:0","operationKey":"effect-1"}""",
            transition.Result!.ToJsonString());
    }

    [Fact]
    public async Task An_unbound_input_keeps_the_activity_default()
    {
        var (runner, services) = Runner();

        var transition = await runner.RunAsync(services, Call([]), CancellationToken.None);

        Assert.Equal("cust-1042", transition.Result!["customer"]!["customerId"]!.GetValue<string>());
    }

    [Fact]
    public async Task An_installed_fault_becomes_the_activity_fault()
    {
        var (runner, services) = Runner();

        var transition = await runner.RunAsync(services, Call(new JsonObject { ["customerId"] = "missing" }), CancellationToken.None);

        Assert.Equal(Native.TransitionKind.Fault, transition.Kind);
        Assert.Equal(new Native.ActivityFault("customer.missing", "No customer 'missing'."), transition.Fault);
    }

    [Fact]
    public async Task An_input_that_does_not_fit_its_property_faults_the_activity()
    {
        var (runner, services) = Runner();

        var transition = await runner.RunAsync(services, Call(new JsonObject { ["customerId"] = new JsonObject() }), CancellationToken.None);

        Assert.Equal(Native.TransitionKind.Fault, transition.Kind);
        Assert.Equal("hosted.input-invalid", transition.Fault!.Code);
    }

    /// <summary>
    /// Publishing keeps the value as it was authored, and the catalog and Studio write an enum by its member's name. The
    /// number is the form the conversion contract writes.
    /// </summary>
    [Theory]
    [InlineData("\"Express\"")]
    [InlineData("1")]
    public async Task An_enum_input_is_read_by_its_member_name_and_by_its_number(string authored)
    {
        var transition = await ShipRunner().RunAsync(NoServices, ShipCall(new JsonObject { ["delivery"] = JsonNode.Parse(authored) }), CancellationToken.None);

        Assert.Equal(Native.TransitionKind.Complete, transition.Kind);
        Assert.Equal("""{"delivery":1,"postalCode":null}""", transition.Result!.ToJsonString());
    }

    [Fact]
    public async Task An_enum_input_that_names_no_member_faults_the_activity()
    {
        var transition = await ShipRunner().RunAsync(NoServices, ShipCall(new JsonObject { ["delivery"] = "express" }), CancellationToken.None);

        Assert.Equal(Native.TransitionKind.Fault, transition.Kind);
        Assert.Equal("hosted.input-invalid", transition.Fault!.Code);
        Assert.Contains("Expected one of: Standard, Express", transition.Fault.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_input_is_read_with_the_conversion_its_property_declares()
    {
        var address = new JsonObject { ["street"] = "Dam 1", ["postal_code"] = "1012" };

        var transition = await ShipRunner().RunAsync(NoServices, ShipCall(new JsonObject { ["address"] = address }), CancellationToken.None);

        Assert.Equal(Native.TransitionKind.Complete, transition.Kind);
        Assert.Equal("""{"delivery":0,"postalCode":"1012"}""", transition.Result!.ToJsonString());
    }

    [Fact]
    public async Task A_mapped_workflow_runs_its_installed_activity_and_reads_its_result()
    {
        var root = Sequence("root", Installed("producer", Literal("customerId", "cust-5", "String")),
            SetOutput("name", "name", ResultMember("value", "producer", "Customer", "display_name")),
            SetOutput("id", "id", ResultMember("value", "producer", "Customer", "customerId")));
        var workflow = MapPrototype(Executable(root));
        var (runner, services) = Runner();

        var turn = await NativeTurn.StartAsync(workflow, new FixtureNativeOptions { RunRegisteredLeaf = new Hook(runner, services).ExecuteAsync });

        Assert.Equal(Contract.ActorStatus.Finished, turn.Status);
        Assert.Equal("Customer from directory", turn.Output!["name"]!.GetValue<string>());
        Assert.Equal("cust-5", turn.Output["id"]!.GetValue<string>());
    }

    [Fact]
    public async Task A_hosted_node_faults_on_a_host_that_runs_no_installed_activities()
    {
        var workflow = MapPrototype(Executable(Installed("producer")));

        var turn = await NativeTurn.StartAsync(workflow);

        Assert.Equal(Contract.ActorStatus.Faulted, turn.Status);
        Assert.Equal("hosted.unavailable", turn.Output?["Code"]?.GetValue<string>());
    }

    [Fact]
    public async Task A_throwing_installed_activity_faults_the_activity_and_the_workflow_handles_it()
    {
        var workflow = MapPrototype(Executable(Installed("producer", Literal("customerId", "throw", "String"))));
        var (runner, services) = Runner();

        var turn = await NativeTurn.StartAsync(workflow, new FixtureNativeOptions { RunRegisteredLeaf = new Hook(runner, services).ExecuteAsync });

        Assert.Equal(Contract.ActorStatus.Faulted, turn.Status);
        Assert.Equal("exception", turn.Output?["Code"]?.GetValue<string>());
        Assert.Contains("System.InvalidOperationException: The directory is down.", turn.Output?["Message"]?.GetValue<string>(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Found", false, null)]
    [InlineData("Found", true, null)]
    [InlineData("Done", false, "hosted.outcome-undeclared")]
    [InlineData("empty", true, "hosted.result-missing")]
    public async Task A_completion_must_fit_the_pinned_contract(string customerId, bool resultRequired, string? faultCode)
    {
        var outcomes = customerId == "Done" ? new[] { "Done" } : null;
        var workflow = MapPrototype(Executable(Installed("producer", Literal("customerId", customerId == "Done" ? "cust-1" : customerId, "String"),
            outcomes: outcomes, resultRequired: resultRequired)));
        var (runner, services) = Runner();

        var turn = await NativeTurn.StartAsync(workflow, new FixtureNativeOptions { RunRegisteredLeaf = new Hook(runner, services).ExecuteAsync });

        Assert.Equal(faultCode is null ? Contract.ActorStatus.Finished : Contract.ActorStatus.Faulted, turn.Status);
        if (faultCode is not null) Assert.Equal(faultCode, turn.Output?["Code"]?.GetValue<string>());
    }

    [Fact]
    public async Task A_unit_activity_finishes_where_its_contract_requires_a_result()
    {
        var workflow = MapPrototype(Executable(Installed("notify", alias: "Tests.Installed.Notify", outcomes: ["Done"], resultRequired: true)));
        var runner = new FixtureClrLeafInvocation(new Registry(("Tests.Installed.Notify", typeof(Notify))));
        var services = new ServiceCollection().BuildServiceProvider();

        var turn = await NativeTurn.StartAsync(workflow, new FixtureNativeOptions { RunRegisteredLeaf = new Hook(runner, services).ExecuteAsync });

        Assert.Equal(Contract.ActorStatus.Finished, turn.Status);
    }

    [Fact]
    public async Task A_completion_without_a_required_projection_faults()
    {
        var workflow = MapPrototype(Executable(Installed("producer", Literal("customerId", "no-customer", "String"), projectionRequired: true)));
        var (runner, services) = Runner();

        var turn = await NativeTurn.StartAsync(workflow, new FixtureNativeOptions { RunRegisteredLeaf = new Hook(runner, services).ExecuteAsync });

        Assert.Equal(Contract.ActorStatus.Faulted, turn.Status);
        Assert.Equal("hosted.result-missing", turn.Output?["Code"]?.GetValue<string>());
    }

    [Fact]
    public void The_legacy_host_reports_why_it_cannot_run_an_installed_activity()
    {
        var installed = new FixtureClrLeafInvocation(new Registry((Alias, typeof(GetCustomer)),
            ("Tests.Waiting", typeof(WaitingActivity)), ("Tests.Credential", typeof(CredentialInput))));

        Assert.Contains("waits before it finishes", installed.Refusal("Tests.Waiting"), StringComparison.Ordinal);
        Assert.Null(installed.Refusal("Tests.Credential"));
        Assert.Null(installed.Refusal(Alias));
    }

    [Fact]
    public async Task An_installed_activity_cancels_and_is_disposed_after_its_run()
    {
        var runner = new FixtureClrLeafInvocation(new Registry(("Tests.Installed.Cancelling", typeof(Cancelling))));
        Cancelling.Disposed = 0;

        var transition = await runner.RunAsync(new ServiceCollection().BuildServiceProvider(), Call([]) with { Activity = "Tests.Installed.Cancelling" },
            CancellationToken.None);

        Assert.Equal((Native.TransitionKind.Cancel, "Cancelled"), (transition.Kind, transition.Outcome));
        Assert.Equal(new Native.ActivityFault("cancelled", "Nothing to do."), transition.Fault);
        Assert.Equal(1, Cancelling.Disposed);
    }

    [Fact]
    public async Task The_occurrence_ids_an_installed_activity_sees_survive_a_replay()
    {
        var runner = new FixtureClrLeafInvocation(new Registry((Alias, typeof(GetCustomer))));
        var services = new ServiceCollection().AddSingleton<CustomerDirectory>().BuildServiceProvider();

        var first = await runner.RunAsync(services, Call([]) with { Frame = "f-1", IterationPath = "loop=2", Attempt = 1 }, CancellationToken.None);
        var replay = await runner.RunAsync(services, Call([]) with { Frame = "f-9", IterationPath = "loop=2", Attempt = 1 }, CancellationToken.None);

        Assert.Equal("producer@loop=2:attempt:1", first.Result!["attempt"]!.GetValue<string>());
        Assert.True(JsonNode.DeepEquals(first.Result, replay.Result));
    }

    private sealed record UnregisteredEffect : Native.Effect;

    public static TheoryData<string, Native.Transition> InvalidHostAnswers => new()
    {
        { "hosted.suspend-unsupported", new Native.Transition(Native.TransitionKind.Suspend) },
        { "hosted.transition-invalid", new Native.Transition(Native.TransitionKind.Complete, Outcome: "Found", Effects: [new UnregisteredEffect()]) },
        { "hosted.transition-invalid", new Native.Transition(Native.TransitionKind.Fault) },
        { "hosted.transition-invalid", new Native.Transition(Native.TransitionKind.Cancel) },
    };

    [Theory]
    [MemberData(nameof(InvalidHostAnswers))]
    public async Task A_host_answer_a_hosted_activity_cannot_give_faults_it(string code, Native.Transition answer)
    {
        var transition = await Execute(new Answer(answer).ExecuteAsync, CancellationToken.None);

        Assert.Equal((Native.TransitionKind.Fault, code), (transition.Kind, transition.Fault!.Code));
    }

    [Fact]
    public async Task A_cancelled_turn_abandons_a_hosted_activity_whatever_its_host_throws()
    {
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        await Assert.ThrowsAsync<InvalidOperationException>(() => Execute(new Throws().ExecuteAsync, cancelled.Token).AsTask());
        Assert.Equal("exception", (await Execute(new Throws().ExecuteAsync, CancellationToken.None)).Fault!.Code);
    }

    private static ValueTask<Native.Transition> Execute(Func<Native.NativeHostedCall, CancellationToken, ValueTask<Native.Transition>> host,
        CancellationToken token) => Native.RegisteredLeaf.ExecuteAsync(new(Alias) { Outcomes = ["Found"] }, [],
        new Native.ActivityContext(new Kernel.Foundation.Contracts.ActorRef("instance-1"), "frame-1", "producer", 0, token, "", "effect-1")
        {
            RunRegisteredLeaf = host
        });

    private sealed class Answer(Native.Transition transition)
    {
        public ValueTask<Native.Transition> ExecuteAsync(Native.NativeHostedCall call, CancellationToken cancellationToken) => new(transition);
    }

    private sealed class Throws
    {
        public ValueTask<Native.Transition> ExecuteAsync(Native.NativeHostedCall call, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("The host is down.");
    }

    [Fact]
    public async Task A_null_input_faults_a_property_that_does_not_accept_null()
    {
        var (runner, services) = Runner();

        var transition = await runner.RunAsync(services, Call(new JsonObject { ["customerId"] = null }), CancellationToken.None);

        // Spec 1232 FR-003 (#6794): the activity faults before it runs, naming the input.
        Assert.Equal("VF-ACT-004", transition.Fault!.Code);
        Assert.Equal("VF-ACT-004: GetCustomer's input 'customerId' does not accept null.", transition.Fault.Message);
    }

    [Theory]
    [InlineData(false, "args.address[\"extra\"]")]
    [InlineData(true, "args.address")]
    public async Task A_member_the_input_type_does_not_match_is_a_warning_on_the_step(bool isProtected, string path)
    {
        // Spec 1207 FR-012 (#6795): the conversion goes on and the step records json-unmatched-member, naming the member's
        // path and the type; with a protected value it names the input only.
        var warnings = new List<Native.NativeWarning>();
        var call = ShipCall(new JsonObject { ["delivery"] = "Standard", ["address"] = new JsonObject { ["street"] = "Main 1", ["postal_code"] = "1012", ["extra"] = 1 } })
            with { Warn = warnings.Add, ProtectedInputs = isProtected ? ["address"] : [] };

        var transition = await ShipRunner().RunAsync(NoServices, call, CancellationToken.None);

        Assert.Equal(Native.TransitionKind.Complete, transition.Kind);
        var warning = Assert.Single(warnings);
        Assert.Equal("json-unmatched-member", warning.Code);
        Assert.Equal(path, warning.Details!["path"]);
        Assert.Equal("address", warning.Details["input"]);
        Assert.Equal(isProtected, !warning.Message.Contains("extra", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Under_DefaultOnNull_an_installed_activitys_substitution_is_recorded()
    {
        var warnings = new List<Native.NativeWarning>();

        await ShipRunner().RunAsync(NoServices, ShipCall(new JsonObject { ["delivery"] = null }) with { DefaultOnNull = true, Warn = warnings.Add },
            CancellationToken.None);

        Assert.Equal(("VF-NULL-001", true), (Assert.Single(warnings).Code, warnings[0].Information));
    }

    [Fact]
    public async Task A_null_for_a_type_with_no_default_faults_under_DefaultOnNull_too()
    {
        var (runner, services) = Runner();

        var transition = await runner.RunAsync(services, Call(new JsonObject { ["customerId"] = null }) with { DefaultOnNull = true }, CancellationToken.None);

        Assert.Equal("VF-ACT-004", transition.Fault!.Code);
    }

    [Theory]
    [InlineData(false, "VF-ACT-004", null)]
    [InlineData(true, null, "0")]
    public async Task A_null_enum_input_takes_its_zero_value_only_under_DefaultOnNull(bool defaultOnNull, string? faultCode, string? delivery)
    {
        // Spec 1232 FR-013: under DefaultOnNull an enum input reads its zero value, which the result carries as its number.
        var transition = await ShipRunner().RunAsync(NoServices, ShipCall(new JsonObject { ["delivery"] = null }) with { DefaultOnNull = defaultOnNull },
            CancellationToken.None);

        Assert.Equal(faultCode, transition.Fault?.Code);
        Assert.Equal(delivery, transition.Result?["delivery"]?.ToString());
    }

    [Fact]
    public void A_projection_at_the_result_root_reads_the_whole_result()
    {
        var root = Sequence("root", Installed("producer", projectionPath: "$"),
            WriteLine("projection", Result("text", "producer", "Customer")), WriteLine("member", ResultMember("text", "producer", "Customer", "customer")));

        var workflow = MapPrototype(Executable(root));

        Assert.Equal(new Native.ResultBinding("producer", ""), Read(workflow, "projection"));
        Assert.Equal(new Native.ResultBinding("producer", "") { Member = new("customer") }, Read(workflow, "member"));
    }

    [Fact]
    public void A_hosted_node_must_name_its_installed_activity()
    {
        Assert.Throws<Native.NativeDefinitionException>(() => new Native.Workflow("w", new Native.Node("n", typeof(Native.RegisteredLeaf))));
        Assert.Throws<Native.NativeDefinitionException>(() =>
            new Native.Workflow("w", new Native.Node("n", typeof(Native.RegisteredLeaf)) { Hosted = new(" ") }));
        Assert.Throws<Native.NativeDefinitionException>(() =>
            new Native.Workflow("w", new Native.Node("n", typeof(Native.WriteLine)) { Hosted = new(Alias) }));
    }

    [Fact]
    public void Recovery_material_names_the_installed_activity_of_a_hosted_node()
    {
        Native.Workflow Of(string activity) => new("w", new Native.Node("n", typeof(Native.RegisteredLeaf)) { Hosted = new(activity) });

        var material = Native.NativeRecoveryMaterial.Describe(Of(Alias));

        Assert.Equal(Alias, material["nodes"]![0]!["Hosted"]!["Activity"]!.GetValue<string>());
        Assert.False(JsonNode.DeepEquals(material, Native.NativeRecoveryMaterial.Describe(Of("Tests.Installed.Other"))));
    }

    [Theory]
    [InlineData("Elsa.WriteLine")]
    [InlineData("Elsa.Activities.Primitives.Activities.WriteLine")]
    [InlineData("Elsa.HttpEndpoint")]
    [InlineData("Elsa.WriteHttpResponse")]
    [InlineData("Elsa.SendHttpRequest")]
    [InlineData("Elsa.SetVariable")]
    [InlineData("Elsa.CompensationScope")]
    [InlineData(Alias)]
    public void A_declared_activity_key_by_itself_does_not_select_an_implementation(string key)
    {
        var refused = Assert.Throws<NativeMappingRefusedException>(() =>
            NativeExecutableMapper.Map(Executable(Node("activity", key, descriptor: new { }))));
        Assert.Equal("activity", refused.Node);
    }

    [Fact]
    public void ReadLine_is_class_registered_and_always_refused_by_the_kernel()
    {
        const string activityKey = "Elsa.ReadLine";
        const string reason = "This host has no interactive console for Read Line. Choose an input or a form instead.";
        var type = typeof(Elsa.Activities.Primitives.Activities.ReadLine);
        var services = new ServiceCollection();
        new ActivitiesPrimitivesFeature().ConfigureServices(services);
        new WorkflowsRuntimeKernelFeature().ConfigureServices(services);
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var registry = scope.ServiceProvider.GetRequiredService<Declared.IActivityRegistry>();
        var installed = Assert.Single(registry.All, entry => entry.Descriptor.Type == activityKey);
        var legacy = Assert.Single(new LegacyActivitySource(
            [new RuntimeActivityRegistration(type, _ => reason)], scope.ServiceProvider).Activities());
        Assert.Equal(type, installed.ImplementationType);
        Assert.Equal(legacy.BindingImplementationType, installed.BindingImplementationType);
        Assert.Equal(JsonSerializer.Serialize(legacy.Descriptor), JsonSerializer.Serialize(installed.Descriptor));
        Assert.Equal(reason, installed.Unavailable);
        var node = Node("read", activityKey, version: installed.Descriptor.Version);
        var executable = Executable(node);
        var publication = Assert.Throws<NativeMappingRefusedException>(() =>
            NativeExecutableMapper.Map(executable, KernelHostCapabilities.All, null, activityRegistry: registry));
        Assert.True(publication.IsRegistrationRefusal);
        Assert.Equal(("read", reason), (publication.Node, publication.Reason));
        var run = Assert.Throws<NativeMappingRefusedException>(() =>
            NativeExecutableMapper.MapForRun(executable, new(Schedules: false, Timers: false), null, registry));
        Assert.True(run.IsRegistrationRefusal);
        Assert.Equal(("read", reason), (run.Node, run.Reason));

        Assert.Null(LegacyActivitySource.BridgeFor(installed));
        Assert.DoesNotContain(scope.ServiceProvider.GetServices<RuntimeActivityRegistration>(), item => item.ActivityType == type);
        Assert.Equal(reason, Assert.Throws<InvalidOperationException>(() => installed.Create(scope.ServiceProvider)).Message);
    }

    [Fact]
    public void Installed_activities_the_legacy_runner_does_not_run_are_refused_with_the_need_named()
    {
        var installed = new FixtureClrLeafInvocation(new Registry((Alias, typeof(GetCustomer)), ("Tests.Installed.Waiting", typeof(WaitingActivity)),
            ("Tests.Installed.Trigger", typeof(TriggerOnly)), ("Tests.Installed.Credential", typeof(CredentialInput)),
            ("Tests.Installed.Connection", typeof(ConnectionInput)), ("Tests.Installed.Structure", typeof(StructureActivity))));

        Assert.Null(installed.Refusal(Alias));
        Assert.Null(installed.Refusal("Tests.Installed.Connection"));
        Assert.Contains("takes child activities", installed.Refusal("Tests.Installed.Structure"), StringComparison.Ordinal);
        Assert.Contains("waits before it finishes", installed.Refusal("Tests.Installed.Trigger"), StringComparison.Ordinal);
        Assert.Contains("waits before it finishes", installed.Refusal("Tests.Installed.Waiting"), StringComparison.Ordinal);
        Assert.Null(installed.Refusal("Tests.Installed.Credential"));
    }

    [Fact]
    public async Task An_installed_activity_that_cannot_be_loaded_is_refused()
    {
        var installed = new FixtureClrLeafInvocation(new Registry(("Tests.Installed.Unloadable", new Unloadable())));

        const string refusal = "NeedsMissingDependency cannot be loaded on this host (Could not load file or assembly 'Missing.Dependency'). " +
            "Deploy what it needs, or remove the node.";
        Assert.Equal(refusal, installed.Refusal("Tests.Installed.Unloadable"));
        var transition = await installed.RunAsync(new ServiceCollection().BuildServiceProvider(),
            Call(new JsonObject()) with { Activity = "Tests.Installed.Unloadable" }, CancellationToken.None);
        Assert.Equal(Native.TransitionKind.Fault, transition.Kind);
        Assert.Equal(("hosted.unavailable", refusal), (transition.Fault!.Code, transition.Fault.Message));
    }

    private static Native.Binding? Read(Native.Workflow workflow, string node) => workflow.Nodes[node].Inputs["text"];

    private static Native.NativeHostedCall Call(JsonObject inputs) => new(Alias, inputs, "instance-1", "frame-1", "producer", 0, "effect-1");

    [Theory]
    [InlineData(false, "off")]
    [InlineData(true, "on")]
    public async Task An_installed_activity_sees_the_workflows_UndefinedAsNull_policy(bool undefinedAsNull, string seen)
    {
        // Spec 1232: an installed activity that evaluates a script itself passes the workflow's policy to its evaluator.
        var root = Sequence("root", Installed("producer", Literal("customerId", "policy", "String")),
            SetOutput("name", "name", ResultMember("value", "producer", "Customer", "display_name")));
        var workflow = MapPrototype(WithUndefinedAsNull(Executable(root), undefinedAsNull));
        var (runner, services) = Runner();

        var turn = await NativeTurn.StartAsync(workflow, new FixtureNativeOptions { RunRegisteredLeaf = new Hook(runner, services).ExecuteAsync });

        Assert.Equal(Contract.ActorStatus.Finished, turn.Status);
        Assert.Equal(seen, turn.Output!["name"]!.GetValue<string>());
    }

    private const string ShipAlias = "Tests.Installed.Ship";

    private static IServiceProvider NoServices => new ServiceCollection().BuildServiceProvider();

    private static FixtureClrLeafInvocation ShipRunner() => new(new Registry((ShipAlias, typeof(Ship))));

    private static Native.NativeHostedCall ShipCall(JsonObject inputs) => Call(inputs) with { Activity = ShipAlias };

    private static (FixtureClrLeafInvocation Runner, IServiceProvider Services) Runner()
    {
        var services = new ServiceCollection().AddSingleton<CustomerDirectory>().BuildServiceProvider();
        return (new FixtureClrLeafInvocation(new Registry((Alias, typeof(GetCustomer)))), services);
    }

    internal static ExecutableNode Installed(string id, RuntimeInputBinding? input = null, SideEffectProfile sideEffects = SideEffectProfile.External,
        ActivityExecutionPlacement placement = ActivityExecutionPlacement.Inline, ActivityInputContract[]? extraInputs = null,
        string projectionPath = "customer", string[]? outcomes = null, bool resultRequired = false, bool projectionRequired = false, string alias = Alias,
        string version = "1.0.0")
    {
        var kind = typeof(ClrActivityDescriptor).FullName!;
        var descriptor = JsonSerializer.SerializeToElement(new { typeAlias = alias });
        var customerId = new ActivityInputContract("customerId", "CustomerId", new ValueTypeDescriptor("String"), false, true, true,
            JsonSerializer.SerializeToElement("cust-1042"), ActivityValuePolicy.Default);
        var result = new ActivityResultContract(new ValueTypeDescriptor("Object"), resultRequired, ActivityValuePolicy.Default,
            [new ActivityResultProjectionContract("Customer", projectionPath, new ValueTypeDescriptor("Object"), projectionRequired, ActivityValuePolicy.Default)]);
        var contract = new ActivityContract(alias, version, kind, descriptor, [customerId, .. extraInputs ?? []], result, outcomes ?? ["Done", "Found"],
            new ActivityActivationRequirement(kind, alias), sideEffects);
        return new(id, id, alias, version, new RuntimeActivityDescriptor(WellKnownRuntimeActivityConsumers.ClrActivity, "1", descriptor),
            input is null ? new Dictionary<string, RuntimeInputBinding>() : new Dictionary<string, RuntimeInputBinding> { [input.InputKey] = input },
            new Dictionary<string, RuntimeOutputCapture>(), new Dictionary<string, string>(), placement, activityContract: contract);
    }

    private sealed class Hook(FixtureClrLeafInvocation runner, IServiceProvider services)
    {
        public ValueTask<Native.Transition> ExecuteAsync(Native.NativeHostedCall call, CancellationToken cancellationToken) =>
            runner.RunAsync(services, call, cancellationToken);
    }

    public sealed class CustomerDirectory
    {
        public string DisplayName => "Customer from directory";
    }

    [Activity(Alias)]
    [Version("1.0.0")]
    [ActivityOutcome("Found")]
    public sealed class GetCustomer(CustomerDirectory directory) : Activity<CustomerResult>
    {
        [ActivityInput(Key = "customerId")]
        public string CustomerId { get; set; } = "cust-1042";

        protected override ValueTask<ActivityTransition<CustomerResult>> ExecuteAsync(ActivityExecutionContext context) =>
            CustomerId switch
            {
                "throw" => throw new InvalidOperationException("The directory is down."),
                "missing" => ValueTask.FromResult(ActivityTransition.Fault<CustomerResult>(new ActivityFault("customer.missing", "No customer 'missing'."))),
                "empty" => ValueTask.FromResult(ActivityTransition.Complete<CustomerResult>(null!, "Found")),
                "no-customer" => ValueTask.FromResult(ActivityTransition.Complete(new CustomerResult(null!, context.AttemptId, context.OperationKey), "Found")),
                "policy" => ValueTask.FromResult(ActivityTransition.Complete(new CustomerResult(
                    new Customer(CustomerId, context.UndefinedAsNull ? "on" : "off", null), context.AttemptId, context.OperationKey), "Found")),
                _ => ValueTask.FromResult(ActivityTransition.Complete(new CustomerResult(new Customer(CustomerId, directory.DisplayName, null), context.AttemptId,
                    context.OperationKey), "Found")),
            };
    }

    public sealed record CustomerResult(Customer Customer, string Attempt, string OperationKey);

    public enum Delivery
    {
        Standard,
        Express,
    }

    public sealed record Address(string Street, string PostalCode);

    public sealed record ShipResult(Delivery Delivery, string? PostalCode);

    public sealed class Ship : Activity<ShipResult>
    {
        [ActivityInput(Key = "delivery")]
        public Delivery Delivery { get; set; }

        [ActivityInput(Key = "address")]
        [JsonConversion(NamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower)]
        public Address? Address { get; set; }

        protected override ValueTask<ActivityTransition<ShipResult>> ExecuteAsync(ActivityExecutionContext context) =>
            ValueTask.FromResult(ActivityTransition.Complete(new ShipResult(Delivery, Address?.PostalCode)));
    }

    public sealed record Customer(string CustomerId, [property: JsonPropertyName("display_name")] string DisplayName, string? Nickname);

    public sealed class WaitingActivity : IActivity, IStatefulActivity
    {
        public ValueTask<ActivityTransition> ExecuteAsync(ActivityExecutionContext context) => throw new NotSupportedException();
        public ValueTask<ActivityTransition> ResumeAsync(ActivityResumeRequest request) => throw new NotSupportedException();
    }

    [TriggerActivity]
    public sealed class TriggerOnly : Activity
    {
        protected override ValueTask<ActivityTransition<ActivityUnit>> ExecuteAsync(ActivityExecutionContext context) => throw new NotSupportedException();
    }

    public sealed class Cancelling : Activity, IDisposable
    {
        public static int Disposed;

        protected override ValueTask<ActivityTransition<ActivityUnit>> ExecuteAsync(ActivityExecutionContext context) =>
            ValueTask.FromResult(ActivityTransition.Cancel<ActivityUnit>("Nothing to do."));

        public void Dispose() => Interlocked.Increment(ref Disposed);
    }

    public sealed class Notify : Activity
    {
        protected override ValueTask<ActivityTransition<ActivityUnit>> ExecuteAsync(ActivityExecutionContext context) =>
            ValueTask.FromResult(ActivityTransition.Complete(ActivityUnit.Value));
    }

    [TriggerActivity]
    public sealed class ShadowsBuiltIn : Activity
    {
        protected override ValueTask<ActivityTransition<ActivityUnit>> ExecuteAsync(ActivityExecutionContext context) => throw new NotSupportedException();
    }

    public sealed class CredentialInput : Activity
    {
        [ActivityInput(Key = "apiKey", IsCredential = true)]
        public string? ApiKey { get; set; }

        protected override ValueTask<ActivityTransition<ActivityUnit>> ExecuteAsync(ActivityExecutionContext context) => throw new NotSupportedException();
    }

    public sealed class ConnectionLog
    {
        public ConnectionReference? Seen { get; set; }
    }

    public sealed class ConnectionInput(ConnectionLog log) : Activity
    {
        [ActivityInput(Key = "connection")]
        [ActivityConnection(ConnectionType = "http")]
        public ConnectionReference? Connection { get; set; }

        protected override ValueTask<ActivityTransition<ActivityUnit>> ExecuteAsync(ActivityExecutionContext context)
        {
            log.Seen = Connection;
            return ValueTask.FromResult(ActivityTransition.Complete(ActivityUnit.Value));
        }
    }

    /// <summary>Builds a connection reference itself, with no connection input.</summary>
    public sealed class BuildsItsOwnReference(ConnectionLog log, WorkflowConnectionAdmission admission) : Activity
    {
        protected override ValueTask<ActivityTransition<ActivityUnit>> ExecuteAsync(ActivityExecutionContext context)
        {
            log.Seen = admission.Applies ? new ConnectionReference("crm", "http") : null;
            return ValueTask.FromResult(ActivityTransition.Complete(ActivityUnit.Value));
        }
    }

    public abstract class ConnectorBase : Activity
    {
        [ActivityInput(Key = "connection")]
        [ActivityConnection(ConnectionType = "http")]
        public virtual ConnectionReference? Connection { get; set; }
    }

    /// <summary>Overrides its base's connection input without repeating the attributes.</summary>
    public sealed class InheritsConnectionInput(ConnectionLog log) : ConnectorBase
    {
        public override ConnectionReference? Connection { get; set; }

        protected override ValueTask<ActivityTransition<ActivityUnit>> ExecuteAsync(ActivityExecutionContext context)
        {
            log.Seen = Connection;
            return ValueTask.FromResult(ActivityTransition.Complete(ActivityUnit.Value));
        }
    }

    /// <summary>Registers a credential it revealed, completes, and then throws with it while it is disposed.</summary>
    public sealed class LeaksOnDispose(IRuntimeSecretMask mask) : Activity, IDisposable
    {
        protected override ValueTask<ActivityTransition<ActivityUnit>> ExecuteAsync(ActivityExecutionContext context)
        {
            mask.Register(context.InvocationId, "crm", RevealsSecret.Token);
            return ValueTask.FromResult(ActivityTransition.Complete(ActivityUnit.Value));
        }

        public void Dispose() => throw new InvalidOperationException($"Closing the session for {RevealsSecret.Token} failed.");
    }

    /// <summary>Registers a credential it revealed with the mask, as a connection applicator does, then answers as its mode says.</summary>
    public sealed class RevealsSecret(IRuntimeSecretMask mask) : Activity
    {
        public const string Token = "tok-8f3a91";

        [ActivityInput(Key = "mode")]
        public string Mode { get; set; } = "complete";

        protected override ValueTask<ActivityTransition<ActivityUnit>> ExecuteAsync(ActivityExecutionContext context)
        {
            mask.Register(context.InvocationId, "crm", Token);
            return Mode switch
            {
                "throw" => throw new HttpRequestException($"The server refused bearer {Token}."),
                "fault" => ValueTask.FromResult(ActivityTransition.Fault<ActivityUnit>(new ActivityFault("connection.refused", $"Refused {Token}."))),
                _ => ValueTask.FromResult(ActivityTransition.Complete(ActivityUnit.Value)),
            };
        }
    }

    /// <summary>A classified exception, as a connector's ConnectionUnavailableException is.</summary>
    public sealed class ClassifiedException(string code, string message) : Exception(message), IRuntimeFaultClassification
    {
        public bool IsRetryable => false;
        public string? FailureCode => code;
    }

    /// <summary>Throws a classified exception, optionally after it revealed a credential.</summary>
    public sealed class ThrowsClassified(IServiceProvider services) : Activity
    {
        [ActivityInput(Key = "code")]
        public string Code { get; set; } = "";

        [ActivityInput(Key = "message")]
        public string Message { get; set; } = "";

        [ActivityInput(Key = "reveal")]
        public bool Reveal { get; set; }

        protected override ValueTask<ActivityTransition<ActivityUnit>> ExecuteAsync(ActivityExecutionContext context)
        {
            if (Reveal) services.GetRequiredService<IRuntimeSecretMask>().Register(context.InvocationId, "crm", RevealsSecret.Token);
            throw new ClassifiedException(Code, Reveal ? $"{Message} {RevealsSecret.Token}" : Message);
        }
    }

    /// <summary>A replacement mask that forgets every value when its scope disposes it, and refuses use after that.</summary>
    public sealed class ForgetsOnDisposalMask : IRuntimeSecretMask, IDisposable
    {
        private readonly DefaultRuntimeSecretMask inner = new();
        private bool disposed;

        public void Register(string activityExecutionId, string referenceName, string value) => Live().Register(activityExecutionId, referenceName, value);
        public bool HasRegistrations(string activityExecutionId) => !disposed && inner.HasRegistrations(activityExecutionId);
        public string Mask(string activityExecutionId, string text) => Live().Mask(activityExecutionId, text);
        public void Release(string activityExecutionId) => Live().Release(activityExecutionId);
        public void Dispose() => disposed = true;

        private DefaultRuntimeSecretMask Live() => disposed ? throw new ObjectDisposedException(nameof(ForgetsOnDisposalMask)) : inner;
    }

    /// <summary>A scoped client that throws with the credential it was given when its scope disposes it.</summary>
    public sealed class LeakyClient : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => throw new InvalidOperationException($"Closing the session for {RevealsSecret.Token} failed.");
    }

    /// <summary>Registers a credential it revealed and completes; its scoped client fails when the scope is disposed.</summary>
    public sealed class UsesLeakyClient(IRuntimeSecretMask mask, LeakyClient client) : Activity
    {
        protected override ValueTask<ActivityTransition<ActivityUnit>> ExecuteAsync(ActivityExecutionContext context)
        {
            GC.KeepAlive(client);
            mask.Register(context.InvocationId, "crm", RevealsSecret.Token);
            return ValueTask.FromResult(ActivityTransition.Complete(ActivityUnit.Value));
        }
    }

    [ActivityStructure("tests.structure", "1.0.0")]
    public sealed class StructureActivity : Activity
    {
        protected override ValueTask<ActivityTransition<ActivityUnit>> ExecuteAsync(ActivityExecutionContext context) => throw new NotSupportedException();
    }

    public sealed class NeedsMissingDependency : Activity
    {
        [ActivityInput(Key = "value")]
        public string Value { get; set; } = "";

        protected override ValueTask<ActivityTransition<ActivityUnit>> ExecuteAsync(ActivityExecutionContext context) => throw new NotSupportedException();
    }

    // As a registered type whose input's type lives in an assembly that is not deployed: its properties reflect, and reading
    // an input's type fails, as the runtime fails it.
    private sealed class Unloadable() : System.Reflection.TypeDelegator(typeof(NeedsMissingDependency))
    {
        public override System.Reflection.PropertyInfo[] GetProperties(System.Reflection.BindingFlags bindingAttr) =>
            [.. base.GetProperties(bindingAttr).Select(property => new MissingTypeProperty(property))];
    }

    private sealed class MissingTypeProperty(System.Reflection.PropertyInfo property) : System.Reflection.PropertyInfo
    {
        public override Type PropertyType => throw new FileNotFoundException("Could not load file or assembly 'Missing.Dependency'.");
        public override System.Reflection.PropertyAttributes Attributes => property.Attributes;
        public override bool CanRead => property.CanRead;
        public override bool CanWrite => property.CanWrite;
        public override string Name => property.Name;
        public override Type? DeclaringType => property.DeclaringType;
        public override Type? ReflectedType => property.ReflectedType;
        public override System.Reflection.MethodInfo[] GetAccessors(bool nonPublic) => property.GetAccessors(nonPublic);
        public override System.Reflection.MethodInfo? GetGetMethod(bool nonPublic) => property.GetGetMethod(nonPublic);
        public override System.Reflection.MethodInfo? GetSetMethod(bool nonPublic) => property.GetSetMethod(nonPublic);
        public override System.Reflection.ParameterInfo[] GetIndexParameters() => property.GetIndexParameters();
        public override object? GetValue(object? obj, System.Reflection.BindingFlags invokeAttr, System.Reflection.Binder? binder, object?[]? index,
            System.Globalization.CultureInfo? culture) => property.GetValue(obj, invokeAttr, binder, index, culture);
        public override void SetValue(object? obj, object? value, System.Reflection.BindingFlags invokeAttr, System.Reflection.Binder? binder,
            object?[]? index, System.Globalization.CultureInfo? culture) => property.SetValue(obj, value, invokeAttr, binder, index, culture);
        public override object[] GetCustomAttributes(bool inherit) => property.GetCustomAttributes(inherit);
        public override object[] GetCustomAttributes(Type attributeType, bool inherit) => property.GetCustomAttributes(attributeType, inherit);
        public override bool IsDefined(Type attributeType, bool inherit) => property.IsDefined(attributeType, inherit);
    }

    internal sealed class Registry(params (string Alias, Type Type)[] types) : IWellKnownTypeRegistry
    {
        private readonly Dictionary<string, Type> _types = types.ToDictionary(item => item.Alias, item => item.Type, StringComparer.Ordinal);

        public void RegisterType(Type type, string alias) => _types[alias] = type;
        public bool TryGetAlias(Type type, out string alias)
        {
            alias = _types.FirstOrDefault(item => item.Value == type).Key;
            return alias is not null;
        }
        public bool TryGetType(string alias, out Type type) => _types.TryGetValue(alias, out type!);
        public IEnumerable<Type> ListTypes() => _types.Values;
        public string GetAliasOrDefault(Type type) => TryGetAlias(type, out var alias) ? alias : type.FullName!;
        public Type GetTypeOrDefault(string alias) => _types.GetValueOrDefault(alias) ?? typeof(object);
        public bool TryGetTypeOrDefault(string alias, out Type type) => TryGetType(alias, out type);
    }
}
