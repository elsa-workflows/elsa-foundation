using Elsa.Workflows.Engine.Serving;
using System.Text.Json;
using System.Text.Json.Nodes;
using Elsa.Activities.Testing;
using Elsa.Decisions.Core;
using Elsa.Decisions.Workflows;
using Elsa.Foundation.Identity.Core.Authorization;
using Elsa.Persistence.Core.Extensions;
using Elsa.Persistence.Core.Models;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Services.Executables;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using Activities = Elsa.Activities;
using Native = Elsa.Workflows.Engine.Model;

namespace Elsa.Workflows.Engine.Hosting.Tests;

public sealed class RegisteredDecisionCallbackTests
{
    [Theory]
    [InlineData("Success", "Done", nameof(Native.TransitionKind.Complete))]
    [InlineData("NullInputs", "Done", nameof(Native.TransitionKind.Complete))]
    [InlineData("NoMatch", "NoMatch", nameof(Native.TransitionKind.Complete))]
    [InlineData("InvalidInput", "Refused", nameof(Native.TransitionKind.Complete))]
    [InlineData("Cancelled", "Cancelled", nameof(Native.TransitionKind.Cancel))]
    [InlineData("Forbidden", null, nameof(Native.TransitionKind.Fault))]
    [InlineData("MalformedInput", null, nameof(Native.TransitionKind.Fault))]
    [InlineData("WrongArtifact", null, nameof(Native.TransitionKind.Fault))]
    public async Task The_installed_callback_reports_the_decision_transition(string status, string? outcome, string kindName)
    {
        var kind = Enum.Parse<Native.TransitionKind>(kindName);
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
        new DecisionsWorkflowsFeature().ConfigureServices(services);
        await using var provider = services.BuildServiceProvider();
        using var registry = provider.CreateScope();
        var registration = Assert.Single(registry.ServiceProvider.GetRequiredService<Activities.IActivityRegistry>().All);
        Assert.True(registration.UsesInvocationIdentity);
        Assert.NotNull(registration.BeforeExecution);
        Assert.Same(typeof(EvaluateDecision), registration.ImplementationType);

        var runner = new RegisteredLeafInvocation();
        var authored = JsonNode.Parse(
            """{"Decision":"asset@1","Inputs":{"amount":{"kind":"number","value":"9007199254740993"}},"OperationBudget":37}""")!.AsObject();
        if (status == "MalformedInput")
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

        var registered = await runner.RunInScopeAsync(await provider.GetRequiredService<IServiceScopeFactory>()
            .CreateAsyncScopeAsync(new PersistenceScope(tenant)), call, cancellation.Token, appliesConnections: true, secretTenant: null);

        Assert.True(kind == registered.Kind, $"Expected {kind}; got {registered.Kind}/{registered.Fault?.Code}: {registered.Fault?.Message}");
        if (outcome is not null) Assert.Equal(outcome, registered.Outcome);
        if (status == "NoMatch")
        {
            Assert.True(registered.Result!.AsObject().ContainsKey("result"));
            Assert.Null(registered.Result["result"]);
        }
        if (status == "Forbidden") Assert.Equal("decisions.forbidden", registered.Fault?.Code);
        if (status == "MalformedInput") Assert.Equal("decisions.inputs-invalid", registered.Fault?.Code);
        if (status == "WrongArtifact") Assert.Equal("decisions.invalid-pin", registered.Fault?.Code);
        Assert.Equal(status is "Forbidden" or "MalformedInput" or "WrongArtifact" ? 0 : 1, decision.Calls);
        Assert.Equal(status is "MalformedInput" or "WrongArtifact" ? 0 : 1, permission.Calls);
    }

    [Fact]
    public async Task The_installed_callback_replays_missing_invocation_identity_without_evaluating()
    {
        var evaluator = new Evaluator("Success", CancellationToken.None);
        var permission = new Permission(true);
        var services = new ServiceCollection().AddPersistenceCore("tenant")
            .AddSingleton<IWorkflowExecutableStore>(new InMemoryWorkflowExecutableStore())
            .AddSingleton<IDecisionEvaluator>(evaluator)
            .AddSingleton<ICurrentSubjectPermissionAuthorizer>(permission)
            .AddSingleton<Activities.IActivityInvocationIdentity>(new MissingIdentity());
        new DecisionsWorkflowsFeature().ConfigureServices(services);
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

    private sealed class MissingIdentity : Activities.IActivityInvocationIdentity
    {
        public Activities.ActivityInvocationIdentity? Current => null;
    }

    private sealed class UnusableIdentity : Activities.IActivityInvocationIdentity
    {
        public Activities.ActivityInvocationIdentity? Current => throw new InvalidOperationException("The DI substitute is not an invocation identity.");
    }
}
