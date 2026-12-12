using Elsa.Workflows.Runtime.Core.Models;
using Kernel.Native;
using Xunit;
using Activities = Elsa.Activities;
using static Elsa.Workflows.Runtime.KernelHost.Tests.Compiled;

namespace Elsa.Workflows.Runtime.KernelHost.Tests;

public sealed class MappingDecisionBindingsTests
{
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
        var decision = Node("decision", EvaluateDecision.ActivityType,
        [
            Literal(nameof(EvaluateDecision.Decision), selection, "String"),
            Request(nameof(EvaluateDecision.Inputs), "PolicyInput"),
            RequestMember(nameof(EvaluateDecision.OperationBudget), "PolicyOptions", "budget")
        ], metadata: new Dictionary<string, string> { [key] = pin });
        foreach (var node in MapBoth(decision))
        {
            Assert.IsType<LiteralBinding>(node.Inputs[nameof(EvaluateDecision.Decision)]);
            Assert.Equal(verified, node.Inputs.ContainsKey(nameof(EvaluateDecision.Inputs)));
            Assert.Equal(verified, node.Inputs.ContainsKey(nameof(EvaluateDecision.OperationBudget)));
        }
    }

    [Fact]
    public void A_historical_decision_with_a_protected_selector_restores_without_materializing_it()
    {
        var selector = Literal(nameof(EvaluateDecision.Decision), "asset@1", "String");
        var protection = new ValueProtectionPolicy(DurableValueLifecycle.Instance, DurableValueStorage.External);
        var protectedSelector = new RuntimeInputBinding(selector.InputKey, selector.TargetType, protection,
            selector.Source, literal: selector.Literal);
        var decision = Node("decision", EvaluateDecision.ActivityType,
        [
            protectedSelector,
            Request(nameof(EvaluateDecision.Inputs), "PolicyInput")
        ], metadata: new Dictionary<string, string>
        {
            [ExecutableDecisionPinMetadata.BehavioralKey] = "{" + PinFields + "}"
        });

        foreach (var node in MapBoth(decision))
            Assert.Empty(node.Inputs);
    }

    private static Node[] MapBoth(ExecutableNode decision)
    {
        var executable = Executable(decision);
        var capabilities = KernelHostCapabilities.All with { Decisions = true };
        var descriptor = new Activities.ActivityDescriptor(decision.ActivityType, decision.ActivityTypeVersion,
            Activities.ActivityKind.Leaf, [], [], ["Done", "NoMatch", "Refused"], [], null, false,
            Activities.SideEffectProfile.ReplaySafe, false, false, null, new("Evaluate Decision"));
        var registration = new Activities.ActivityRegistration(descriptor,
            _ => throw new InvalidOperationException("Publication cannot evaluate a decision."));
        var registered = NativeExecutableMapper.Map(executable, capabilities, definition: null,
            activityRegistry: new Activities.ActivityRegistry([registration])).Root;
        Assert.NotNull(registered.Hosted);
        return [NativeExecutableMapper.Map(executable, capabilities).Root, registered];
    }
}
