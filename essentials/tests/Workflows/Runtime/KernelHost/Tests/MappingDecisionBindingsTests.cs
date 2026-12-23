using System.Text.Json;
using Elsa.Activities.Runtime.Core.Models;
using Elsa.Decisions.Core;
using Elsa.Decisions.Workflows.Actor;
using Elsa.Persistence.Core.Extensions;
using Elsa.Primitives.Models;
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
    internal const string DecisionType = "Elsa.EvaluateDecision";
    private const string SelectionKey = "Decision";
    private const string InputsKey = "Inputs";
    private const string BudgetKey = "OperationBudget";
    private const string PinFields = """
        "selection":"asset@1","tenantId":"tenant","assetId":"asset","versionId":"1","artifact":{"decisionId":"decision","sourceHash":"sha256:source","contentHash":"sha256:example","profileId":"profile","semanticsId":"test","executableBytes":"AQ=="}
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
        var decision = Decision(
        [
            Literal(SelectionKey, selection, "String"),
            Request(InputsKey, "PolicyInput"),
            RequestMember(BudgetKey, "PolicyOptions", "budget")
        ], metadata: new Dictionary<string, string> { [key] = pin });
        var node = Map(decision).Root;
        if (verified)
        {
            Assert.Null(node.PreExecutionRefusal);
            Assert.IsType<LiteralBinding>(node.Inputs[SelectionKey]);
            Assert.Contains(InputsKey, node.Inputs.Keys);
            Assert.Contains(BudgetKey, node.Inputs.Keys);
        }
        else
        {
            Assert.Equal("decisions.republish-required", node.PreExecutionRefusal?.Code);
            Assert.Empty(node.Inputs);
        }
    }

    [Theory]
    [InlineData("{", "asset@1")]
    [InlineData("""{"selection":"asset@1"}""", "asset@1")]
    [InlineData("{" + PinFields + "}", "asset@2")]
    [InlineData("{" + PinFields + """, "selection":"asset@1"}""", "asset@1")]
    [InlineData("""{"selection":"asset@1","tenantId":"tenant","assetId":"asset","versionId":"1","artifact":{}}""", "asset@1")]
    public async Task An_all_literal_decision_refuses_an_invalid_pin_before_starting(string pin, string selection)
    {
        var decision = Decision(
            [Literal(SelectionKey, selection, "String"), Literal(InputsKey, new { }, "JsonObject")],
            metadata: new Dictionary<string, string> { [ExecutableDecisionPinMetadata.HistoricalKey] = pin });
        var mapped = Map(decision);
        Assert.Empty(mapped.Root.Inputs);
        var calls = 0;
        var turn = await NativeTurn.StartAsync(mapped, new FixtureNativeOptions
        {
            RunRegisteredLeaf = (_, _) =>
            {
                calls++;
                throw new InvalidOperationException("The refused activity was activated.");
            }
        });
        Assert.Equal("decisions.invalid-pin", turn.SubStatus);
        Assert.Equal(0, calls);
        Assert.Empty(turn.Native.Frames);
    }

    [Fact]
    public void A_historical_decision_with_a_protected_selector_restores_without_materializing_it()
    {
        var node = Map(ProtectedDecision()).Root;
        Assert.Empty(node.Inputs);
        Assert.Equal("decisions.republish-required", node.PreExecutionRefusal?.Code);
    }

    internal static ExecutableNode ProtectedDecision()
    {
        var selector = Literal(SelectionKey, "asset@1", "String");
        var protection = new ValueProtectionPolicy(DurableValueLifecycle.Instance, DurableValueStorage.External);
        var protectedSelector = new RuntimeInputBinding(selector.InputKey, selector.TargetType, protection,
            selector.Source, literal: selector.Literal);
        return Decision(
        [
            protectedSelector,
            Request(InputsKey, "PolicyInput")
        ], metadata: new Dictionary<string, string>
        {
            [ExecutableDecisionPinMetadata.BehavioralKey] = "{" + PinFields + "}"
        });
    }

    internal static ExecutableNode AuthorizedDecision(string tenant) =>
        Decision([Literal(SelectionKey, "asset@1", "String")],
            metadata: new Dictionary<string, string>
            {
                [ExecutableDecisionPinMetadata.HistoricalKey] = JsonSerializer.Serialize(new
                {
                    selection = "asset@1", tenantId = tenant, assetId = "asset", versionId = "1",
                    artifact = new
                    {
                        decisionId = "decision", sourceHash = "sha256:source", contentHash = "sha256:example",
                        profileId = "profile", semanticsId = "test", executableBytes = "AQ=="
                    }
                })
            });

    [Theory]
    [InlineData("tenant", "tenant", false, true)]
    [InlineData("tenant", null, false, false)]
    [InlineData("other-tenant", "tenant", false, false)]
    [InlineData("tenant", "other-tenant", false, false)]
    [InlineData("tenant", "tenant", true, false)]
    public async Task A_registered_invocation_exposes_only_its_host_identity(
        string partition, string? subjectTenant, bool background, bool allowed)
    {
        var decision = Decision([Literal(SelectionKey, "asset@1", "String")],
            metadata: new Dictionary<string, string> { [ExecutableDecisionPinMetadata.BehavioralKey] = "{" + PinFields + "}" });
        Activities.IActivityInvocationIdentity? bound = null;
        Activities.ActivityInvocationIdentity? observed = null;
        var workflow = Map(decision, sp => new DecisionLeaf(bound = sp.GetRequiredService<Activities.IActivityInvocationIdentity>(),
            identity => observed = identity), background);
        await using var services = new ServiceCollection()
            .AddPersistenceCore(partition)
            .AddSingleton<Activities.IActivityInvocationIdentity>(new SubstitutedIdentity())
            .AddKeyedSingleton<Activities.IActivityInvocationIdentity>("substitute", new SubstitutedIdentity())
            .BuildServiceProvider();
        var invoker = new RegisteredLeafInvocation();
        var model = new NativeExecutionModel(new WorkflowRegistry().Add(workflow), new FixtureNativeOptions
        {
            RunRegisteredLeaf = (call, token) => invoker.RunInScopeAsync(services.CreateAsyncScope(), call, token,
                appliesConnections: true, secretTenant: null)
        });

        var turn = await NativeTurn.StartAsync(model, workflow,
            subject: subjectTenant is not null ? new Models.WorkflowExecutionSubject(subjectTenant, "admitted-user") : null);
        if (background)
        {
            Assert.Single(turn.Jobs);
            Assert.Null(bound);
            turn = await turn.FinishJobsAsync(model);
        }
        if (allowed)
        {
            Assert.NotNull(observed);
            Assert.Equal((workflow.Id, "decision", "tenant", "admitted-user"),
                (observed.ArtifactId, observed.NodeId, observed.TenantId, observed.SubjectId));
            Assert.Equal(Contract.ActorStatus.Finished, turn.Status);
        }
        else
        {
            Assert.Null(observed);
            Assert.Equal(Contract.ActorStatus.Faulted, turn.Status);
            Assert.Equal("decisions.authority-unavailable", turn.SubStatus);
        }
        Assert.NotNull(bound);
        Assert.Null(bound.Current);
    }

    private static ExecutableNode Decision(RuntimeInputBinding[] inputs, IReadOnlyDictionary<string, string> metadata)
    {
        const string version = "1.0.0";
        var kind = typeof(ClrActivityDescriptor).FullName!;
        var payload = JsonSerializer.SerializeToElement(new { typeAlias = DecisionType });
        var result = new ActivityResultContract(new(TypeAliasConvention.CanonicalAlias(typeof(DecisionEvaluation))),
            false, ActivityValuePolicy.Default, []);
        var contract = new ActivityContract(DecisionType, version, kind, payload, [], result, ["Done", "NoMatch", "Refused"],
            new ActivityActivationRequirement(kind, DecisionType), SideEffectProfile.ReplaySafe);
        return new("decision", "decision", DecisionType, version,
            new RuntimeActivityDescriptor(WellKnownRuntimeActivityConsumers.ClrActivity, "1", payload),
            inputs.ToDictionary(input => input.InputKey, StringComparer.Ordinal), new Dictionary<string, RuntimeOutputCapture>(),
            metadata, activityContract: contract);
    }

    private static Workflow Map(ExecutableNode decision, Func<IServiceProvider, Activities.IActivityImplementation>? create = null,
        bool background = false)
    {
        var services = new ServiceCollection();
        new ActorDecisionsWorkflowsFeature().ConfigureServices(services);
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var installed = Assert.Single(scope.ServiceProvider.GetRequiredService<Activities.IActivityRegistry>().All);
        // Only the invocation-identity test substitutes a callback to observe the scope directly.
        var registration = create is null ? installed : new Activities.ActivityRegistration(
            installed.Descriptor with { Background = background ? new(null, 0, null) : null }, create)
        {
            BeforeExecution = installed.BeforeExecution,
            UsesInvocationIdentity = installed.UsesInvocationIdentity
        };
        return NativeExecutableMapper.Map(Executable(decision), KernelHostCapabilities.All, definition: null,
            activityRegistry: new Activities.ActivityRegistry([registration]));
    }

    private sealed class DecisionLeaf(Activities.IActivityInvocationIdentity identity,
        Action<Activities.ActivityInvocationIdentity?> observe) : Activities.Activity<string>
    {
        [Activities.ActivityInput] public string Decision { get; set; } = "";

        protected override ValueTask<Activities.ActivityTransition> ExecuteAsync(Activities.ActivityExecutionContext context)
        {
            var current = identity.Current;
            observe(current);
            return ValueTask.FromResult(current is null
                ? Fault("decisions.authority-unavailable", "No authenticated start.")
                : Complete(Decision));
        }
    }

    private sealed class SubstitutedIdentity : Activities.IActivityInvocationIdentity
    {
        public Activities.ActivityInvocationIdentity Current { get; } =
            new("other-artifact", "other-hash", "other-node", "other-tenant", "other-subject");
    }
}
