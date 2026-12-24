using System.Text.Json;
using System.Text.Json.Nodes;
using Elsa.Workflows.Runtime.Core.Models;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static Elsa.Workflows.Runtime.KernelHost.Tests.Compiled;
using Activities = Elsa.Activities;
using Contract = Kernel.Foundation.Contracts;
using Native = Kernel.Native;

namespace Elsa.Workflows.Runtime.KernelHost.Tests;

public sealed class GraphBodyRetryTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_selective_graph_body_retries_in_its_original_scope(bool continueWithIncidents)
    {
        using var fixture = new Fixture(selective: true, continueWithIncidents);
        var started = await NativeTurn.StartAsync(fixture.Open(), fixture.Workflow);
        Assert.Single(started.Jobs);
        var waiting = await started.FinishJobsAsync(fixture.Open());
        var original = AssertPending(waiting);
        var parent = waiting.Native.Frames[original.Parent!];
        Assert.Equal("reusable", parent.Node);
        Assert.NotNull(original.LexicalScope);
        Assert.Equal(original.LexicalScope, parent.State!.Deserialize<Native.GraphState>()!.Scope);
        Assert.Null(original.Tag);
        Assert.Null(original.Scope);
        Assert.NotNull(original.OperationKey);
        Assert.Equal(["healthy", "body"], fixture.Calls);

        var refaulted = await RetryAndFinishAsync(waiting, original, "still-broken");
        var failedAgain = AssertPending(refaulted);
        Assert.NotEqual(original.Id, failedAgain.Id);
        Assert.NotEqual(original.Intervention!.Id, failedAgain.Intervention!.Id);
        Assert.Equal(["healthy", "body", "body"], fixture.Calls);

        var stale = await refaulted.DeliverAsync(fixture.Open(), Retry(original, "stale"));
        Assert.Equal(failedAgain.Id, AssertPending(stale).Id);
        Assert.Single(stale.Native.Retries!);
        AssertVerdict(stale, "NotEligible");

        fixture.Repaired = true;
        var finished = await RetryAndFinishAsync(stale, failedAgain, "repaired");
        Assert.Equal(Contract.ActorStatus.Finished, finished.Status);
        Assert.Equal(7, finished.Output?["result"]?.GetValue<int>());
        Assert.Equal("Approved", finished.Native.Results["observer"]!["selection"]!.GetValue<string>());
        Assert.False(Native.LexicalScopes.Present(finished.Native));
        Assert.Equal(["healthy", "body", "body", "body", "successor"], fixture.Calls);

        var replay = await finished.DeliverAsync(fixture.Open(), Retry(failedAgain, "repaired"));
        Assert.Empty(replay.Jobs);
        Assert.Equal(["healthy", "body", "body", "body", "successor"], fixture.Calls);

        async Task<NativeTurn> RetryAndFinishAsync(NativeTurn source, Native.Frame frame, string operation)
        {
            var admitted = await source.DeliverAsync(fixture.Open(), Retry(frame, operation));
            var running = await admitted.ResumeAsync(fixture.Open());
            Assert.Single(running.Jobs);
            var replacement = Assert.Single(running.Native.Frames.Values, f => f.RetrySource == frame.Id);
            Assert.Equal((frame.Node, frame.Parent, frame.LexicalScope, frame.Tag, frame.OperationKey),
                (replacement.Node, replacement.Parent, replacement.LexicalScope, replacement.Tag, replacement.OperationKey));
            Assert.Null(replacement.Scope);
            Assert.True(JsonNode.DeepEquals(parent.State, running.Native.Frames[parent.Id].State));
            Assert.True(JsonNode.DeepEquals(JsonSerializer.SerializeToNode(waiting.Native.LexicalScopes),
                JsonSerializer.SerializeToNode(running.Native.LexicalScopes)));
            return await running.FinishJobsAsync(fixture.Open());
        }
    }

    [Theory]
    [InlineData("foreign-owner")]
    [InlineData("other-scope")]
    [InlineData("tag")]
    [InlineData("scheduling-variables")]
    [InlineData("unselected-parent")]
    public async Task A_reopened_body_refuses_retry_if_the_original_parent_scheduling_does_not_match(string mismatch)
    {
        using var fixture = new Fixture(selective: true, continueWithIncidents: false);
        var started = await NativeTurn.StartAsync(fixture.Open(), fixture.Workflow);
        var waiting = await started.FinishJobsAsync(fixture.Open());
        var source = AssertPending(waiting);
        var parent = waiting.Native.Frames[source.Parent!];
        var scopes = waiting.Native.LexicalScopes!;
        var scope = scopes[source.LexicalScope!];

        switch (mismatch)
        {
            case "foreign-owner":
                MoveScopeToAncestor(waiting.Native, parent, source.LexicalScope!);
                break;
            case "other-scope":
                source.LexicalScope = scope.Parent;
                break;
            case "tag":
                source.Tag = "different";
                break;
            case "scheduling-variables":
                source.Scope = [];
                break;
            case "unselected-parent":
                parent.SelectiveRetry = false;
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(mismatch));
        }

        var refused = await waiting.DeliverAsync(fixture.Open(), Retry(source, "mismatched"));
        Assert.Equal(source.Id, AssertPending(refused).Id);
        Assert.True(refused.Native.Retries is null or { Count: 0 });
        AssertVerdict(refused, "UnsupportedBoundary");
        Assert.Equal(["healthy", "body"], fixture.Calls);
    }

    [Fact]
    public async Task A_reopened_graph_rechecks_scope_ownership_before_capturing_the_fault()
    {
        using var fixture = new Fixture(selective: true, continueWithIncidents: false);
        var started = await NativeTurn.StartAsync(fixture.Open(), fixture.Workflow);
        var body = Assert.Single(started.Native.Frames.Values, frame => frame.Node == "body");
        Assert.NotNull(body.RecoveryInputs);
        MoveScopeToAncestor(started.Native, started.Native.Frames[body.Parent!], body.LexicalScope!);

        var faulted = await started.FinishJobsAsync(fixture.Open());
        Assert.Equal(Contract.ActorStatus.Faulted, faulted.Status);
        Assert.DoesNotContain(faulted.Native.Frames.Values, frame => frame.Intervention is not null);
        Assert.Equal(["healthy", "body"], fixture.Calls);
    }

    [Fact]
    public async Task A_reopened_retry_successor_refuses_a_scope_that_changed_owner_after_admission()
    {
        using var fixture = new Fixture(selective: true, continueWithIncidents: false);
        var started = await NativeTurn.StartAsync(fixture.Open(), fixture.Workflow);
        var waiting = await started.FinishJobsAsync(fixture.Open());
        var source = AssertPending(waiting);
        var admitted = await waiting.DeliverAsync(fixture.Open(), Retry(source, "repaired"));
        Assert.Single(admitted.Native.Retries!);
        MoveScopeToAncestor(admitted.Native, admitted.Native.Frames[source.Parent!], source.LexicalScope!);

        var refusal = await Assert.ThrowsAsync<InvalidOperationException>(() => admitted.ResumeAsync(fixture.Open()));
        Assert.Equal("Scheduled retry boundary is unsupported.", refusal.Message);
        Assert.Equal(["healthy", "body"], fixture.Calls);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task A_graph_body_outside_selective_scheduling_keeps_ordinary_incident_routing(
        bool generalIntervention, bool continueWithIncidents)
    {
        // Use an inline body so background's selective-only restriction cannot mask a widened general intervention gate.
        using var fixture = new Fixture(selective: false, continueWithIncidents);
        fixture.Workflow.InterventionRequested = generalIntervention;
        var end = await NativeTurn.StartAsync(fixture.Open(), fixture.Workflow);
        Assert.Empty(end.Jobs);
        Assert.DoesNotContain(end.Native.Frames.Values, frame => frame.Intervention is not null);
        Assert.Equal(continueWithIncidents ? Contract.ActorStatus.Finished : Contract.ActorStatus.Faulted, end.Status);
        if (continueWithIncidents)
        {
            Assert.Equal(7, end.Output?["result"]?.GetValue<int>());
            Assert.Equal(["body", "successor"], fixture.Calls);
        }
        else
        {
            Assert.Equal("item.failed", end.SubStatus);
            Assert.Equal(["body"], fixture.Calls);
        }
        Assert.False(Native.LexicalScopes.Present(end.Native));
    }

    private static Native.Frame AssertPending(NativeTurn turn)
    {
        Assert.Equal(Contract.ActorStatus.Running, turn.Status);
        return Assert.Single(turn.Native.Frames.Values, frame => frame.Intervention is not null);
    }

    private static Contract.Message Retry(Native.Frame source, string operation) =>
        new(operation, Native.NativeRetry.Kind, JsonSerializer.Serialize(
            new Native.NativeRetry(operation, source.Id, source.Intervention!.Id, "operator repaired the item") { RequireSelective = true }));

    private static void AssertVerdict(NativeTurn turn, string verdict) =>
        Assert.Contains(turn.Recorded, record => record.ValueKind == JsonValueKind.String &&
            record.GetString()!.Contains(verdict, StringComparison.Ordinal));

    private static void MoveScopeToAncestor(Native.NativeState state, Native.Frame parent, string handle)
    {
        // Keep the handle accessible and equal to GraphState.Scope, but assign the resources to an ancestor.
        var ancestor = parent.Parent!;
        var scopes = state.LexicalScopes!;
        var scope = scopes[handle];
        scopes[handle] = scope with { Owner = ancestor };
        scopes[scope.Parent!] = scopes[scope.Parent!] with { Owner = ancestor };
        Assert.Equal(ancestor, Native.LexicalScopes.Accessible(state, parent.Id, handle).Owner);
    }

    private sealed class Fixture : IDisposable
    {
        private readonly ServiceProvider _services = RegisteredParallelTests.Host.BuildServices(services =>
        {
            Activities.ActivityServiceCollectionExtensions.AddActivity<SelectiveItemRetryTests.RetryableItems>(services);
            Activities.ActivityServiceCollectionExtensions.AddActivity<SelectiveItemRetryTests.BackgroundItem>(services);
        });

        public Fixture(bool selective, bool continueWithIncidents)
        {
            var boundary = Node("reusable", "Acme.Reusable", [Literal("amount", 7, "Int32")],
                slots: [Slot("activity-graph", Leaf("body", selective))], captures: [Capture("result", "out")],
                descriptorType: "elsa.graph-activity", descriptor: new
                {
                    entryNodeId = "body",
                    inputs = new[] { new { referenceKey = "amount", type = new { alias = "Int32" } } },
                    requiredInputReferenceKeys = new[] { "amount" },
                    variables = new[] { new { referenceKey = "v-total", name = "total", type = new { alias = "Int32" },
                        initialValue = new { syntax = "Input", value = new { referenceKey = "amount" } } } },
                    outputs = new[] { new { referenceKey = "result", type = new { alias = "Int32" } } },
                    requiredOutputReferenceKeys = new[] { "result" },
                    outputMappings = new[] { new { outputReferenceKey = "result",
                        source = new { syntax = "Variable", value = new { referenceKey = "v-total" } } } },
                    outcomeMappings = new[] { new { sourceOutcomeName = "Done", boundaryOutcomeName = "Approved" } }
                });
            var observer = Node("observer", "Tests.ObserveOutcomes", descriptorType: Activities.ActivityRegistry.CatalogConsumer,
                slots: [Slot("Steps", boundary)]);
            var items = Node("items", "Tests.RetryableItems", descriptorType: Activities.ActivityRegistry.CatalogConsumer,
                slots: [Slot("Items", Leaf("healthy", background: false), observer)]);
            var executable = Executable(Sequence("root", selective ? items : observer, Leaf("successor", background: false),
                SetOutput("after", "result", VariableRead("value", "v-out"))), Variable("v-out", "out"));
            if (continueWithIncidents)
                executable = WithIncidentStrategy(executable, IncidentStrategyBuiltIns.ContinueWithIncidentsReference);
            Workflow = NativeExecutableMapper.Map(executable, KernelHostCapabilities.All, null,
                activityRegistry: _services.GetRequiredService<Activities.IActivityRegistry>());
        }

        public Native.Workflow Workflow { get; }
        public List<string> Calls { get; } = [];
        public bool Repaired { get; set; }

        public Native.NativeExecutionModel Open() => new(new Native.WorkflowRegistry().Add(Workflow), new FixtureNativeOptions
        {
            MaxOutstandingJobs = 1,
            HostedComposites = new InstalledComposites(_services.GetRequiredService<IServiceScopeFactory>()),
            RunRegisteredLeaf = (call, _) =>
            {
                Calls.Add(call.Node);
                return ValueTask.FromResult(call.Node != "body" || Repaired
                    ? new Native.Transition(Native.TransitionKind.Complete, Outcome: "Done")
                    : new Native.Transition(Native.TransitionKind.Fault, Fault: new("item.failed", "Repair this item.")));
            }
        });

        private static ExecutableNode Leaf(string node, bool background) =>
            Node(node, background ? "Tests.BackgroundItem" : "Tests.Leaf", descriptorType: Activities.ActivityRegistry.CatalogConsumer);

        public void Dispose() => _services.Dispose();
    }
}
