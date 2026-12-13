using System.Text.Json;
using System.Text.Json.Nodes;
using Elsa.Persistence.Core.Extensions;
using Elsa.Workflows.Runtime.Core.Models;
using Kernel.Native;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using Activities = Elsa.Activities;
using Contract = Kernel.Foundation.Contracts;
using Models = Kernel.Model.Contracts;
using static Elsa.Workflows.Runtime.KernelHost.Tests.Compiled;

namespace Elsa.Workflows.Runtime.KernelHost.Tests;

public sealed class MappingDecisionBindingsTests
{
    private const string DecisionType = "Elsa.EvaluateDecision";
    private const string SelectionKey = "Decision";
    private const string InputsKey = "Inputs";
    private const string BudgetKey = "OperationBudget";
    private const string PinFields = """
        "selection":"asset@1","tenantId":"tenant","assetId":"asset","versionId":"1","artifact":{"contentHash":"sha256:example"}
        """;

    [Theory]
    [InlineData(ExecutableDecisionPinMetadata.HistoricalKey, "{" + PinFields + ",\"inputProtectionVersion\":1}", "asset@1", false)]
    [InlineData(ExecutableDecisionPinMetadata.BehavioralKey, "{" + PinFields + "}", "asset@1", false)]
    [InlineData(ExecutableDecisionPinMetadata.BehavioralKey, """{"inputProtectionVersion":1}""", "asset@1", false)]
    [InlineData(ExecutableDecisionPinMetadata.BehavioralKey, "{" + PinFields + ",\"inputProtectionVersion\":1,\"inputProtectionVersion\":1}", "asset@1", false)]
    [InlineData(ExecutableDecisionPinMetadata.BehavioralKey, "{" + PinFields + ",\"inputProtectionVersion\":1}", "asset@2", false)]
    [InlineData(ExecutableDecisionPinMetadata.BehavioralKey, "{" + PinFields + ",\"inputProtectionVersion\":1}", "asset@1", true)]
    public void A_decision_only_materializes_workflow_inputs_verified_by_its_behavioral_pin(string key, string pin, string selection, bool verified)
    {
        var decision = Node("decision", DecisionType,
        [
            Literal(SelectionKey, selection, "String"),
            Request(InputsKey, "PolicyInput"),
            RequestMember(BudgetKey, "PolicyOptions", "budget")
        ], metadata: new Dictionary<string, string> { [key] = pin });
        var node = Map(decision).Root;
        Assert.IsType<LiteralBinding>(node.Inputs[SelectionKey]);
        Assert.Equal(verified, node.Inputs.ContainsKey(InputsKey));
        Assert.Equal(verified, node.Inputs.ContainsKey(BudgetKey));
    }

    [Fact]
    public void A_historical_decision_with_a_protected_selector_restores_without_materializing_it()
    {
        var selector = Literal(SelectionKey, "asset@1", "String");
        var protection = new ValueProtectionPolicy(DurableValueLifecycle.Instance, DurableValueStorage.External);
        var protectedSelector = new RuntimeInputBinding(selector.InputKey, selector.TargetType, protection,
            selector.Source, literal: selector.Literal);
        var decision = Node("decision", DecisionType,
        [
            protectedSelector,
            Request(InputsKey, "PolicyInput")
        ], metadata: new Dictionary<string, string>
        {
            [ExecutableDecisionPinMetadata.BehavioralKey] = "{" + PinFields + "}"
        });

        Assert.Empty(Map(decision).Root.Inputs);
    }

    [Theory]
    [InlineData("tenant", true, null)]
    [InlineData("tenant", false, "decisions.authority-unavailable")]
    [InlineData("other-tenant", true, "decisions.invalid-pin")]
    public async Task A_registered_decision_binds_actor_attribution_inside_its_constructor_service(
        string partition, bool authenticated, string? refusal)
    {
        var raw = JsonNode.Parse("""{"amount":{"kind":"number","value":"1.00"}}""")!;
        var decision = Node("decision", DecisionType,
            [Literal(SelectionKey, "asset@1", "String"), Literal(InputsKey, raw), Literal(BudgetKey, 23)],
            metadata: new Dictionary<string, string> { [ExecutableDecisionPinMetadata.BehavioralKey] = "{" + PinFields + "}" });

        IInvocationDecisionEvaluator? bound = null;
        var workflow = Map(decision, sp => new DecisionLeaf(bound = sp.GetService<IInvocationDecisionEvaluator>()));
        Assert.Null(bound);
        var backend = new RecordingDecisions();
        await using var services = new ServiceCollection()
            .AddPersistenceCore(partition)
            .AddSingleton<INativeDecisions>(backend)
            .BuildServiceProvider();
        var invoker = new RegisteredLeafInvocation(null);
        var model = new NativeExecutionModel(new WorkflowRegistry().Add(workflow), new FixtureNativeOptions
        {
            RunRegisteredLeaf = (call, cancellationToken) => invoker.RunInScopeAsync(services.CreateAsyncScope(), call, cancellationToken, appliesConnections: true, secretTenant: null)
        });

        var turn = await NativeTurn.StartAsync(model, workflow,
            subject: authenticated ? new Models.WorkflowExecutionSubject("tenant", "admitted-user") : null);

        if (refusal is null)
        {
            var invocation = Assert.Single(backend.Invocations);
            Assert.Equal((workflow.Id, workflow.ExecutableSelection, "decision", "tenant", "admitted-user", "asset@1", 23),
                (invocation.Artifact, invocation.ExecutableSelection, invocation.NodeId, invocation.Tenant, invocation.SubjectId,
                    invocation.Selection, invocation.OperationBudget));
            Assert.True(JsonNode.DeepEquals(raw, invocation.Inputs));
            Assert.Equal(Contract.ActorStatus.Finished, turn.Status);
        }
        else
        {
            Assert.Empty(backend.Invocations);
            Assert.Equal(Contract.ActorStatus.Faulted, turn.Status);
            Assert.Equal(refusal, turn.SubStatus);
        }

        if (authenticated)
        {
            Assert.NotNull(bound);
            await Assert.ThrowsAsync<InvalidOperationException>(async () =>
                await bound.EvaluateAsync("asset@1", null, 23, CancellationToken.None));
        }
        else
            Assert.Null(bound);
    }

    [Fact]
    public async Task A_bound_decision_passes_cancellation_to_an_async_backend()
    {
        using var cancellation = new CancellationTokenSource();
        var backendEntered = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        var backend = new RecordingDecisions
        {
            Evaluate = async token =>
            {
                backendEntered.SetResult(token);
                await Task.Delay(Timeout.InfiniteTimeSpan, token);
                throw new InvalidOperationException("The delay should end through cancellation.");
            }
        };
        await using var services = new ServiceCollection()
            .AddPersistenceCore("tenant")
            .AddSingleton<INativeDecisions>(backend)
            .BuildServiceProvider();
        await using var scope = services.CreateAsyncScope();
        using var activation = new RegisteredActivationServices(scope.ServiceProvider, null, new(DecisionType, [],
            "run", "frame", "decision", 1, "key")
        {
            UsesDecisions = true,
            ExactStart = new("artifact", "pin", "tenant", "admitted-user")
        });
        var bound = ((IServiceProvider)activation).GetRequiredService<IInvocationDecisionEvaluator>();

        var evaluation = bound.EvaluateAsync("asset@1", null, 23, cancellation.Token).AsTask();
        Assert.Equal(cancellation.Token, await backendEntered.Task.WaitAsync(TimeSpan.FromSeconds(5)));
        await cancellation.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => evaluation);
    }

    private static Workflow Map(ExecutableNode decision, Func<IServiceProvider, Activities.IActivityImplementation>? create = null)
    {
        var capabilities = KernelHostCapabilities.All with { Decisions = true };
        var descriptor = new Activities.ActivityDescriptor(decision.ActivityType, decision.ActivityTypeVersion,
            Activities.ActivityKind.Leaf, [], [], ["Done", "NoMatch", "Refused"], [], null, false,
            Activities.SideEffectProfile.ReplaySafe, false, false, null, new("Evaluate Decision"));
        var registration = new Activities.ActivityRegistration(descriptor,
            create ?? (_ => throw new InvalidOperationException("Publication cannot evaluate a decision.")));
        var workflow = NativeExecutableMapper.Map(Executable(decision), capabilities, definition: null,
            activityRegistry: new Activities.ActivityRegistry([registration]));
        Assert.NotNull(workflow.Root.Hosted);
        return workflow;
    }

    private sealed class DecisionLeaf(IInvocationDecisionEvaluator? evaluator) : Activities.Activity<JsonNode?>
    {
        [Activities.ActivityInput] public string Decision { get; set; } = "";
        [Activities.ActivityInput] public JsonObject Inputs { get; set; } = [];
        [Activities.ActivityInput] public int OperationBudget { get; set; }

        protected override async ValueTask<Activities.ActivityTransition> ExecuteAsync(Activities.ActivityExecutionContext context)
        {
            if (evaluator is null)
                return new(Activities.ActivityTransitionKind.Fault,
                    Fault: new("decisions.authority-unavailable", "No authenticated start."));
            var result = await evaluator.EvaluateAsync(Decision, Inputs, OperationBudget, context.CancellationToken);
            return result.Fault is { } fault
                ? new(Activities.ActivityTransitionKind.Fault, Fault: new(fault.Code, fault.Message))
                : new(Activities.ActivityTransitionKind.Complete, JsonSerializer.SerializeToElement(result.Value), result.Outcome);
        }
    }

    private sealed class RecordingDecisions : INativeDecisions
    {
        public List<NativeDecisionInvocation> Invocations { get; } = [];
        public Func<CancellationToken, ValueTask<NativeDecisionResult>>? Evaluate { get; init; }

        public ValueTask<NativeDecisionResult> EvaluateAsync(NativeDecisionInvocation invocation, CancellationToken cancellationToken)
        {
            Invocations.Add(invocation);
            return Evaluate?.Invoke(cancellationToken) ?? ValueTask.FromResult(new NativeDecisionResult("Done", invocation.Inputs));
        }
    }
}
