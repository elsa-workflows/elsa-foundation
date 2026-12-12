using System.Text.Json.Nodes;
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
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_registered_decision_receives_actor_attribution_and_its_original_input(bool authenticated)
    {
        var raw = JsonNode.Parse("""{"amount":{"kind":"number","value":"1.00"}}""")!;
        var decision = Node("decision", DecisionType,
            [Literal(SelectionKey, "asset@1", "String"), Literal(InputsKey, raw), Literal(BudgetKey, 23)],
            metadata: new Dictionary<string, string> { [ExecutableDecisionPinMetadata.BehavioralKey] = "{" + PinFields + "}" });

        RecordingDecision? leaf = null;
        var workflow = Map(decision, _ => leaf = new RecordingDecision());
        Assert.Null(leaf);
        await using var services = new ServiceCollection().BuildServiceProvider();
        var invoker = new RegisteredLeafInvocation(null);
        var model = new NativeExecutionModel(new WorkflowRegistry().Add(workflow), new NativeExecutionOptions
        {
            RunRegisteredLeaf = (call, cancellationToken) => invoker.RunAsync(services, call, cancellationToken)
        });

        var turn = await NativeTurn.StartAsync(model, workflow, subject: authenticated ? new Models.WorkflowExecutionSubject("tenant", "admitted-user") : null);

        Assert.NotNull(leaf);
        Assert.Equal("asset@1", leaf.Decision);
        Assert.Equal(23, leaf.OperationBudget);
        Assert.Equal("decision", leaf.Node);
        Assert.True(JsonNode.DeepEquals(raw, leaf.RawInput));
        Assert.Equal(authenticated ? new ExactWorkflowStart(workflow.Id, workflow.ExecutableSelection!, "tenant", "admitted-user") : null, leaf.Start);
        Assert.Equal(authenticated ? Contract.ActorStatus.Finished : Contract.ActorStatus.Faulted, turn.Status);
        if (!authenticated)
            Assert.Equal("decisions.authority-unavailable", turn.SubStatus);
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

    private sealed class RecordingDecision : Activities.Activity<JsonNode?>, IScopedRegisteredLeaf
    {
        [Activities.ActivityInput] public string Decision { get; set; } = "";
        [Activities.ActivityInput] public Dictionary<string, int> Inputs { get; set; } = [];
        [Activities.ActivityInput] public int OperationBudget { get; set; }
        public bool ReadsInput(string key) => key == InputsKey;
        public ExactWorkflowStart? Start { get; private set; }
        public string? Node { get; private set; }
        public JsonNode? RawInput { get; private set; }

        protected override ValueTask<Activities.ActivityTransition> ExecuteAsync(Activities.ActivityExecutionContext context) =>
            throw new InvalidOperationException("The exact decision requires its admitted start.");

        public ValueTask<Transition> ExecuteAsync(NativeHostedCall call, IServiceProvider services, string? admittedConnectionTenant,
            CancellationToken cancellationToken)
        {
            Start = call.ExactStart;
            Node = call.Node;
            RawInput = call.Inputs[InputsKey];
            return ValueTask.FromResult(Start is null
                ? new Transition(TransitionKind.Fault, Fault: new ActivityFault("decisions.authority-unavailable", "No authenticated start."))
                : new Transition(TransitionKind.Complete, RawInput, "Done"));
        }
    }
}
