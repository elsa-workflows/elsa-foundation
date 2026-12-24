using System.Text.Json;
using System.Text.Json.Nodes;
using Elsa.Activities.Runtime.Core.Models;
using Elsa.Activities.Testing;
using Elsa.Decisions.Core;
using Elsa.Decisions.Workflows.Actor;
using Elsa.Decisions.Workflows.Runtime.Activities;
using Elsa.Foundation.Identity.Core.Authorization;
using Elsa.Persistence.Core.Extensions;
using Elsa.Persistence.Core.Models;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Services.Executables;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using Activities = Elsa.Activities;
using Native = Kernel.Native;

namespace Elsa.Workflows.Runtime.KernelHost.Tests;

public sealed class RegisteredDecisionCallbackTests
{
    [Fact]
    public void The_installed_decision_is_registered_once_without_the_legacy_bridge()
    {
        var services = new ServiceCollection();
        new ActorDecisionsWorkflowsFeature().ConfigureServices(services);
        new WorkflowsRuntimeKernelFeature().ConfigureServices(services);
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var registry = scope.ServiceProvider.GetRequiredService<Activities.IActivityRegistry>();
        var registration = Assert.Single(registry.All, item => item.Descriptor.Type == EvaluateDecision.ActivityType);

        Assert.Same(typeof(EvaluateDecision), registration.ImplementationType);
        Assert.True(registration.FactoryBindsDeclaredImplementation);
        Assert.True(registration.UsesInvocationIdentity);
        Assert.NotNull(registration.BeforeExecution);
        Assert.Same(registration, registry.Find(EvaluateDecision.ActivityType, Compiled.VersionOf(EvaluateDecision.ActivityType)));
        Assert.Null(registry.Find(EvaluateDecision.ActivityType, "2.0.0"));
        Assert.Null(registration.Unavailable);
        Assert.Null(LegacyActivitySource.BridgeFor(registration));
        Assert.DoesNotContain(scope.ServiceProvider.GetServices<RuntimeActivityRegistration>(), item => item.ActivityType == typeof(EvaluateDecision));
        var legacy = Assert.Single(new LegacyActivitySource([new RuntimeActivityRegistration(typeof(EvaluateDecision))],
            scope.ServiceProvider).Activities());
        Assert.Equal(JsonSerializer.Serialize(legacy.Descriptor), JsonSerializer.Serialize(registration.Descriptor));
        Assert.Null(RegisteredLeafInvocation.AdapterBindingRefusal(typeof(EvaluateDecision), registration.BindingImplementationType!));
        Assert.Contains("registered more than once", Assert.Throws<ArgumentException>(() =>
            new Activities.ActivityRegistry([legacy, registration])).Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Success", "Done", Native.TransitionKind.Complete)]
    [InlineData("NullInputs", "Done", Native.TransitionKind.Complete)]
    [InlineData("NoMatch", "NoMatch", Native.TransitionKind.Complete)]
    [InlineData("InvalidInput", "Refused", Native.TransitionKind.Complete)]
    [InlineData("Cancelled", "Cancelled", Native.TransitionKind.Cancel)]
    [InlineData("Forbidden", null, Native.TransitionKind.Fault)]
    [InlineData("MalformedInput", null, Native.TransitionKind.Fault)]
    [InlineData("WrongArtifact", null, Native.TransitionKind.Fault)]
    public async Task The_installed_callback_retains_the_legacy_decision_transition(string status, string? outcome, Native.TransitionKind kind)
    {
        const string tenant = "tenant";
        var executable = Compiled.Executable(MappingDecisionBindingsTests.AuthorizedDecision(tenant));
        var store = new InMemoryWorkflowExecutableStore();
        await store.SaveAsync(executable);
        using var cancellation = new CancellationTokenSource();
        var decision = new Evaluator(status, cancellation.Token);
        var permission = new Permission(status != "Forbidden");
        var services = new ServiceCollection().AddPersistenceCore(tenant)
            .AddSingleton<IWorkflowExecutableStore>(store)
            .AddSingleton<IDecisionEvaluator>(decision)
            .AddSingleton<ICurrentSubjectPermissionAuthorizer>(permission)
            .AddSingleton<Activities.IActivityInvocationIdentity>(new UnusableIdentity());
        new ActorDecisionsWorkflowsFeature().ConfigureServices(services);
        await using var provider = services.BuildServiceProvider();
        using var registry = provider.CreateScope();
        var registration = Assert.Single(registry.ServiceProvider.GetRequiredService<Activities.IActivityRegistry>().All);
        Assert.True(registration.UsesInvocationIdentity);
        Assert.NotNull(registration.BeforeExecution);
        Assert.Same(typeof(EvaluateDecision), registration.ImplementationType);

        var runner = new RegisteredLeafInvocation();
        var authored = JsonNode.Parse(
            """{"Decision":"asset@1","Inputs":{"amount":{"kind":"number","value":"9007199254740993"}},"OperationBudget":37}""")!.AsObject();
        if (status is "Forbidden" or "MalformedInput")
            authored["Inputs"]!["amount"]!["undeclared"] = true;
        if (status == "NullInputs")
            authored["Inputs"] = null;
        var identity = status == "WrongArtifact" ? executable.Identity with { ArtifactHash = "another-artifact-hash" } : executable.Identity;
        var call = new Native.NativeHostedCall(registration.Descriptor.Type, authored,
            "run", "frame", "decision", 1, "key")
        {
            UsesInvocationIdentity = registration.UsesInvocationIdentity,
            ActivationRegistration = registration,
            ExactStart = new(executable.Identity.ArtifactId, JsonSerializer.Serialize(identity), tenant, "accepted")
        };

        var registered = await InvokeAsync(call);
        var legacy = await InvokeAsync(call with
        {
            ActivationRegistration = null,
            CreateActivity = scope => new LegacyActivitySource.LegacyImplementation(ActivatorUtilities.CreateInstance<EvaluateDecision>(scope))
        });

        Assert.True(kind == registered.Kind && registered.Fault?.Code == legacy.Fault?.Code,
            $"Expected {kind}/{legacy.Fault?.Code}; got {registered.Kind}/{registered.Fault?.Code}: {registered.Fault?.Message}");
        if (outcome is not null) Assert.Equal(outcome, registered.Outcome);
        Assert.Equal(legacy.Outcome, registered.Outcome);
        Assert.Equal(legacy.Fault, registered.Fault);
        Assert.Equal(legacy.Result?.ToJsonString(), registered.Result?.ToJsonString());
        Assert.True(registration.FactoryBindsDeclaredImplementation);
        Assert.NotNull(registration.BindingImplementationType);
        Assert.True(typeof(Activities.IActivity).IsAssignableFrom(registration.BindingImplementationType));
        Assert.Same(registration.BindingImplementationType, registration.FindInputMember(nameof(EvaluateDecision.Inputs))?.DeclaringType);
        if (status == "NoMatch")
        {
            Assert.True(registered.Result!.AsObject().ContainsKey("result"));
            Assert.Null(registered.Result["result"]);
        }
        if (status == "Forbidden") Assert.Equal("decisions.forbidden", registered.Fault?.Code);
        if (status == "MalformedInput") Assert.Equal("decisions.inputs-invalid", registered.Fault?.Code);
        if (status == "WrongArtifact") Assert.Equal("decisions.invalid-pin", registered.Fault?.Code);
        Assert.Equal(status is "Forbidden" or "MalformedInput" or "WrongArtifact" ? 0 : 2, decision.Calls);
        Assert.Equal(status == "WrongArtifact" ? 0 : 2, permission.Calls);

        async ValueTask<Native.Transition> InvokeAsync(Native.NativeHostedCall invocation) =>
            await runner.RunInScopeAsync(await provider.GetRequiredService<IServiceScopeFactory>()
                .CreateAsyncScopeAsync(new PersistenceScope(tenant)), invocation, cancellation.Token, appliesConnections: true, secretTenant: null);
    }

    [Fact]
    public async Task The_installed_callback_replays_missing_invocation_identity_without_evaluating()
    {
        var evaluator = new Evaluator("Success", CancellationToken.None);
        var permission = new Permission(true);
        var services = new ServiceCollection().AddPersistenceCore("tenant")
            .AddSingleton<IWorkflowExecutableStore>(new InMemoryWorkflowExecutableStore())
            .AddSingleton<IDecisionEvaluator>(evaluator)
            .AddSingleton<ICurrentSubjectPermissionAuthorizer>(permission);
        new ActorDecisionsWorkflowsFeature().ConfigureServices(services);
        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        var registration = Assert.Single(scope.ServiceProvider.GetRequiredService<Activities.IActivityRegistry>().All);

        await ActivityConformance.Check(new ActivityScenario<Activities.IActivity>(
            () => (Activities.IActivity)registration.Create(scope.ServiceProvider), async run =>
            {
                var transition = await run.ExecuteAsync(new("run", "decision", "-", 0, "effect"));
                Assert.Equal(Activities.ActivityTransitionKind.Fault, transition.Kind);
                Assert.Equal("decisions.authority-unavailable", transition.Fault?.Code);
                Assert.Null(transition.Result);
                Assert.Null(transition.Effects);
            }, (activity, _) => activity.GetType().GetProperty(nameof(EvaluateDecision.Decision))!.SetValue(activity, "asset@1")));

        Assert.Equal(0, evaluator.Calls);
        Assert.Equal(0, permission.Calls);
    }

    private sealed class Evaluator(string status, CancellationToken token) : IDecisionEvaluator
    {
        public int Calls { get; private set; }

        public DecisionEvaluation Evaluate(DecisionArtifact artifact, IReadOnlyDictionary<string, DecisionValue> inputs, int operationBudget,
            CancellationToken cancellationToken)
        {
            Calls++;
            Assert.Equal("sha256:example", artifact.ContentHash);
            Assert.Equal(37, operationBudget);
            Assert.Equal(token, cancellationToken);
            if (status == "NullInputs")
                Assert.Empty(inputs);
            else
                Assert.Equal(new DecisionValue("number", "9007199254740993"), inputs["amount"]);
            using var json = JsonDocument.Parse(status == "NoMatch" ? "null" : """{"ordered":[null,9007199254740993]}""");
            return new(status == "NullInputs" ? "Success" : status, artifact.DecisionId, artifact.ContentHash,
                artifact.ProfileId, artifact.SemanticsId, json.RootElement, [], [], 4);
        }
    }

    private sealed class Permission(bool granted) : ICurrentSubjectPermissionAuthorizer
    {
        public int Calls { get; private set; }

        public ValueTask<CurrentSubjectPermissionResult> AuthorizeAsync(CurrentSubjectPermissionRequest request,
            CancellationToken cancellationToken = default)
        {
            Calls++;
            Assert.Equal(("tenant", "accepted", "asset"), (request.TenantId, request.SubjectId, request.Resource));
            return ValueTask.FromResult(granted ? CurrentSubjectPermissionResult.Granted : CurrentSubjectPermissionResult.Denied("revoked"));
        }
    }

    private sealed class UnusableIdentity : Activities.IActivityInvocationIdentity
    {
        public Activities.ActivityInvocationIdentity? Current => throw new InvalidOperationException("The DI substitute is not an invocation identity.");
    }
}
