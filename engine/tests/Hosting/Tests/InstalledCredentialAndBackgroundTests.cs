using Elsa.Workflows.Engine.Serving;
using System.Text.Json;
using System.Text.Json.Nodes;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Primitives.Models;
using Elsa.Workflows.Runtime.Services.Values;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static Elsa.Workflows.Engine.Hosting.Testing.Compiled;
using Contract = Elsa.Actors.Core;
using Declared = Elsa.Activities;
using Native = Elsa.Workflows.Engine.Model;
using ConnectionReference = Elsa.Activities.ConnectionReference;

namespace Elsa.Workflows.Engine.Hosting.Tests;

/// <summary>
/// Spec 1263: an installed activity with a credential input bound to a secret, and one that runs in the background, publish
/// and run on the engine host. The secret stays a reference everywhere the run keeps anything; the host resolves it each
/// time the activity runs, under the run's tenant, and masks it in the fault it records.
/// </summary>
public sealed class InstalledCredentialAndBackgroundTests
{
    private const string Alias = InstalledActivityTests.Alias;
    private const string RegisteredAlias = "Tests.RegisteredPartner";
    private const string SecretName = "payments.api-key";
    // Generated per run, as RuntimeSecretMaskTests does, so no literal in the source looks like a secret.
    private static readonly string SecretValue = $"canary{Guid.NewGuid():N}";
    private const string Tenant = "tenant-a";

    private static readonly Native.NativeSecretReference Reference = new(SecretName);

    // ---- mapping -------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(false, "completed")]
    [InlineData(true, "timed out")]
    public async Task A_registered_leaf_honors_credential_and_background_placement(bool timesOut, string expected)
    {
        var resolver = new FakeResolver();
        var log = new SecretLog { Hangs = timesOut };
        var services = new ServiceCollection()
            .AddSingleton<IRuntimeSecretResolver>(resolver).AddSingleton(log)
            .AddScoped<IRuntimeSecretMask, DefaultRuntimeSecretMask>();
        Declared.ActivityServiceCollectionExtensions.AddActivity<RegisteredPartner>(services);
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var registry = new EngineActivityRegistry(
            [.. FixtureActivityRegistry(EngineHostCapabilities.All).All, .. provider.GetServices<Declared.ActivityRegistration>()], [], InstalledServices());

        var connection = new ConnectionReference("partner", "http");
        var leaf = Node("partner", RegisteredAlias,
            [SecretRead("apiKey"), Literal("connection", connection)],
            descriptorType: Declared.ActivityRegistry.CatalogConsumer);
        var root = Node("flow", Types.Flowchart, structure: Structure("elsa.flowchart.structure", new
        {
            startNodeId = "partner",
            connections = new[]
            {
                new { source = new { nodeId = "partner", port = "Done" }, target = new { nodeId = "success" } },
                new { source = new { nodeId = "partner", port = "TimedOut" }, target = new { nodeId = "timeout" } }
            }
        }), slots: [Slot("Flowchart.Activities", leaf, WriteLine("success", Literal("text", "completed")),
            WriteLine("timeout", Literal("text", "timed out")))]);
        var workflow = NativeExecutableMapper.Map(Executable(root), EngineHostCapabilities.All, definition: null, activityRegistry: registry);
        using var output = new StringWriter();
        var runner = new RegisteredLeafInvocation();
        var model = new Native.NativeExecutionModel(new Native.WorkflowRegistry().Add(workflow), new FixtureNativeOptions
        {
            ConsoleOutput = output,
            RunRegisteredLeaf = (call, token) => runner.RunAsync(scope.ServiceProvider, call, token, secretTenant: Tenant)
        });

        var first = await NativeTurn.StartAsync(model, workflow);
        var (key, arguments) = Assert.Single(first.Jobs);
        Assert.Equal(5_000, TimeLimit(first));
        Assert.DoesNotContain(SecretName, arguments, StringComparison.Ordinal);
        Assert.Empty(resolver.Requests);

        if (timesOut) first.Jobs[0] = (key, JsonSerializer.Serialize(JsonSerializer.Deserialize<Native.BackgroundArgs>(arguments!)! with { TimeLimit = 1_000 }));
        var done = await first.FinishJobsAsync(model);

        Assert.Equal(Contract.ActorStatus.Finished, done.Status);
        Assert.Equal(expected, output.ToString().Trim());
        Assert.Equal(SecretValue, log.Seen);
        Assert.Equal(connection, log.Connection);
        Assert.Equal([(Tenant, SecretName)], resolver.Requests);
    }

    [Declared.Activity(RegisteredAlias), Declared.Version("1.0.0")]
    [Declared.ActivityOutcome("Done"), Declared.ActivityOutcome("TimedOut")]
    [Declared.Background(DefaultTimeoutMilliseconds = 5_000, TimeoutOutcome = "TimedOut")]
    public sealed class RegisteredPartner(SecretLog log) : Declared.Activity<string>
    {
        [Declared.ActivityInput(Key = "apiKey", IsCredential = true)]
        public string? ApiKey { get; set; }

        [Declared.ActivityInput(Key = "connection")]
        [Declared.ActivityConnection(ConnectionType = "http")]
        public ConnectionReference? Connection { get; set; }

        protected override async ValueTask<Declared.ActivityTransition> ExecuteAsync(Declared.ActivityExecutionContext context)
        {
            log.Seen = ApiKey;
            log.Connection = Connection;
            if (log.Hangs) await Task.Delay(Timeout.InfiniteTimeSpan, context.CancellationToken);
            return Complete("received");
        }
    }

    [Fact]
    public void A_credential_input_bound_to_a_secret_maps_to_a_reference_and_to_no_input()
    {
        var workflow = InstalledActivityTests.MapInstalled(Executable(InstalledActivityTests.Installed("caller", SecretRead("apiKey"), extraInputs: [Credential()])));

        var node = workflow.Nodes["caller"];
        Assert.Equal(typeof(Native.RegisteredLeaf), node.Type);
        Assert.Equal(Reference, Assert.Single(node.Hosted!.Secrets!, pair => pair.Key == "apiKey").Value);
        Assert.False(node.Inputs.ContainsKey("apiKey"));
        Assert.DoesNotContain(SecretValue, JsonSerializer.Serialize(node.Hosted), StringComparison.Ordinal);
    }

    [Fact]
    public void An_unbound_credential_input_maps_with_no_secret()
    {
        var workflow = InstalledActivityTests.MapInstalled(Executable(InstalledActivityTests.Installed("caller", extraInputs: [Credential()])));

        Assert.Null(workflow.Nodes["caller"].Hosted!.Secrets);
    }

    [Fact]
    public void A_secret_on_an_input_that_is_no_credential_is_refused_with_the_attribute_it_needs()
    {
        var refused = Assert.Throws<NativeMappingRefusedException>(() =>
            InstalledActivityTests.MapInstalled(Executable(InstalledActivityTests.Installed("caller", SecretRead("customerId")))));

        Assert.Equal("caller", refused.Node);
        Assert.Equal("customerId", refused.Input);
        Assert.Contains("[ActivityInput(IsCredential = true)]", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void An_installed_activity_placed_in_the_background_maps_to_a_background_node_with_no_deadline()
    {
        var workflow = InstalledActivityTests.MapInstalled(Executable(InstalledActivityTests.Installed("caller", placement: ActivityExecutionPlacement.Background)));

        var node = workflow.Nodes["caller"];
        Assert.Equal(new Native.NativeBackgroundPlacement(), node.Hosted!.Background);
        Assert.True(node.Background);
    }

    [Fact]
    public void A_registration_that_declares_background_placement_maps_with_its_timeout_rule()
    {
        var workflow = NativeExecutableMapper.Map(Executable(InstalledActivityTests.Installed("caller")), EngineHostCapabilities.All, definition: null,
            activityRegistry: Registry(new Declared.BackgroundPlacement("timeout", 5_000, "TimedOut")));

        var node = workflow.Nodes["caller"];
        Assert.Equal(new Native.NativeBackgroundPlacement("timeout", 5_000, "TimedOut"), node.Hosted!.Background);
        Assert.True(node.Background);
    }

    [Fact]
    public void An_installed_activity_inline_maps_to_no_background()
    {
        var workflow = InstalledActivityTests.MapInstalled(Executable(InstalledActivityTests.Installed("caller")));

        Assert.Null(workflow.Nodes["caller"].Hosted!.Background);
        Assert.False(workflow.Nodes["caller"].Background);
    }

    [Fact]
    public void The_registration_reads_the_background_trait_a_class_declares()
    {
        var services = new ServiceCollection().AddSingleton(new SecretLog());
        Declared.ActivityServiceCollectionExtensions.AddActivity<RegisteredPartner>(services);
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var registration = Assert.Single(scope.ServiceProvider.GetRequiredService<Declared.IActivityRegistry>().All);

        Assert.Equal(new Declared.BackgroundPlacement(null, 5_000, "TimedOut"), registration.Descriptor.Background);
        Assert.Null(registration.Unavailable);
        Assert.Contains(registration.Descriptor.Inputs, input => input is { Key: "apiKey", IsCredential: true });
    }

    [Fact]
    public void An_inherited_timeout_property_name_resolves_to_its_registered_input_key()
    {
        var services = new ServiceCollection();
        Declared.ActivityServiceCollectionExtensions.AddActivity<TimeoutByProperty>(services);
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var registration = Assert.Single(scope.ServiceProvider.GetRequiredService<Declared.IActivityRegistry>().All);

        Assert.Equal(new Declared.BackgroundPlacement("timeout", 1_000, null), registration.Descriptor.Background);
    }

    // ---- resolution --------------------------------------------------------------------------------------------------

    [Fact]
    public async Task The_host_resolves_the_secret_under_the_runs_tenant_and_sets_it_on_the_input()
    {
        var (runner, services, resolver, log) = Host();
        await using var scope = services.CreateAsyncScope();

        var transition = await runner.RunAsync(scope.ServiceProvider, Call("ok"), CancellationToken.None, secretTenant: Tenant);

        Assert.Equal(Native.TransitionKind.Complete, transition.Kind);
        Assert.Equal(SecretValue, log.Seen);
        Assert.Equal((Tenant, SecretName), Assert.Single(resolver.Requests));
        Assert.False(scope.ServiceProvider.GetRequiredService<IRuntimeSecretMask>().HasRegistrations("producer"));
    }

    [Fact]
    public async Task Each_activation_reads_the_secrets_current_value()
    {
        var (runner, services, resolver, log) = Host();

        await runner.RunAsync(services, Call("ok"), CancellationToken.None, secretTenant: Tenant);
        resolver.Values[SecretName] = "rotated-value";
        await runner.RunAsync(services, Call("ok"), CancellationToken.None, secretTenant: Tenant);

        Assert.Equal("rotated-value", log.Seen);
        Assert.Equal(2, resolver.Requests.Count);
    }

    [Theory]
    [InlineData("fault", "partner.refused")]
    [InlineData("throw", "exception")]
    public async Task A_fault_that_carries_the_secret_is_recorded_masked(string mode, string code)
    {
        var (runner, services, _, _) = Host();
        await using var scope = services.CreateAsyncScope();

        var transition = await runner.RunAsync(scope.ServiceProvider, Call(mode), CancellationToken.None, secretTenant: Tenant);

        Assert.Equal(Native.TransitionKind.Fault, transition.Kind);
        Assert.Equal(code, transition.Fault!.Code);
        Assert.DoesNotContain(SecretValue, transition.Fault.Message, StringComparison.Ordinal);
        Assert.Contains($"[secret:{SecretName}]", transition.Fault.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_run_of_no_tenant_this_host_resolves_for_does_not_resolve_the_secret()
    {
        var (runner, services, resolver, log) = Host();

        var transition = await runner.RunAsync(services, Call("ok"), CancellationToken.None, secretTenant: null);

        Assert.Equal(RegisteredLeafInvocation.SecretNotAdmittedCode, transition.Fault!.Code);
        Assert.Empty(resolver.Requests);
        Assert.Null(log.Seen);
    }

    [Fact]
    public async Task A_host_without_a_secret_store_faults_the_step()
    {
        var log = new SecretLog();
        var services = new ServiceCollection().AddSingleton(log).AddScoped<IRuntimeSecretMask, DefaultRuntimeSecretMask>().BuildServiceProvider();
        var runner = new FixtureLeafInvocation(new InstalledActivityTests.Registry((Alias, typeof(CallPartner))));

        var transition = await runner.RunAsync(services, Call("ok"), CancellationToken.None, secretTenant: Tenant);

        Assert.Equal(RegisteredLeafInvocation.SecretUnavailableCode, transition.Fault!.Code);
        Assert.Null(log.Seen);
    }

    [Fact]
    public async Task A_secret_the_store_does_not_resolve_faults_with_its_failure_code_and_no_value()
    {
        var (runner, services, resolver, log) = Host();
        resolver.Values.Clear();

        var transition = await runner.RunAsync(services, Call("ok"), CancellationToken.None, secretTenant: Tenant);

        Assert.Equal(RegisteredLeafInvocation.SecretUnresolvedCode, transition.Fault!.Code);
        Assert.Equal("CallPartner's credential input 'apiKey' was not resolved: NotFound.", transition.Fault.Message);
        Assert.Null(log.Seen);
    }

    [Fact]
    public async Task What_a_secret_store_throws_never_reaches_the_fault()
    {
        var (runner, services, resolver, log) = Host();
        resolver.Error = new InvalidOperationException("Cannot open vault.internal with password hunter2.");

        var transition = await runner.RunAsync(services, Call("ok"), CancellationToken.None, secretTenant: Tenant);

        Assert.Equal(RegisteredLeafInvocation.SecretUnresolvedCode, transition.Fault!.Code);
        Assert.Equal("CallPartner's credential input 'apiKey' was not resolved: ResolverFailed.", transition.Fault.Message);
        Assert.Null(log.Seen);
    }

    [Fact]
    public async Task What_a_secret_store_throws_while_it_is_created_never_reaches_the_fault()
    {
        var services = new ServiceCollection().AddSingleton(new SecretLog()).AddScoped<IRuntimeSecretMask, DefaultRuntimeSecretMask>()
            .AddScoped<IRuntimeSecretResolver>(_ => throw new InvalidOperationException("Cannot open vault.internal with password hunter2."))
            .BuildServiceProvider();
        var runner = new FixtureLeafInvocation(new InstalledActivityTests.Registry((Alias, typeof(CallPartner))));

        var transition = await runner.RunAsync(services, Call("ok"), CancellationToken.None, secretTenant: Tenant);

        Assert.Equal("CallPartner's credential input 'apiKey' was not resolved: ResolverFailed.", transition.Fault!.Message);
    }

    [Fact]
    public async Task A_canceled_secret_read_cancels_the_step_and_a_store_timeout_fails_it()
    {
        var (runner, services, resolver, _) = Host();
        resolver.Error = new OperationCanceledException();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await runner.RunAsync(services, Call("ok"), new CancellationToken(canceled: true), secretTenant: Tenant));
        var transition = await runner.RunAsync(services, Call("ok"), CancellationToken.None, secretTenant: Tenant);

        Assert.Equal("CallPartner's credential input 'apiKey' was not resolved: ResolverFailed.", transition.Fault!.Message);
    }

    [Fact]
    public async Task A_secret_for_an_input_that_is_no_credential_faults_before_it_is_resolved()
    {
        var (runner, services, resolver, _) = Host();
        var call = Call("ok") with { Secrets = new Dictionary<string, Native.NativeSecretReference> { ["apiKey"] = Reference, ["mode"] = Reference } };

        var transition = await runner.RunAsync(services, call, CancellationToken.None, secretTenant: Tenant);

        Assert.Equal("hosted.input-unknown", transition.Fault!.Code);
        Assert.Empty(resolver.Requests);
    }

    [Fact]
    public async Task A_host_without_a_secret_mask_faults_the_step_before_it_resolves()
    {
        var resolver = new FakeResolver();
        var log = new SecretLog();
        var services = new ServiceCollection().AddSingleton<IRuntimeSecretResolver>(resolver).AddSingleton(log).BuildServiceProvider();
        var runner = new FixtureLeafInvocation(new InstalledActivityTests.Registry((Alias, typeof(CallPartner))));

        var transition = await runner.RunAsync(services, Call("ok"), CancellationToken.None, secretTenant: Tenant);

        Assert.Equal(RegisteredLeafInvocation.SecretUnavailableCode, transition.Fault!.Code);
        Assert.Contains("no secret mask", transition.Fault.Message, StringComparison.Ordinal);
        Assert.Empty(resolver.Requests);
        Assert.Null(log.Seen);
    }

    [Fact]
    public async Task A_secret_the_credential_input_cannot_hold_faults_without_quoting_it()
    {
        var (_, services, _, _) = Host();
        var runner = new FixtureLeafInvocation(new InstalledActivityTests.Registry(("Tests.Installed.NumericKey", typeof(NumericKey))));

        var transition = await runner.RunAsync(services, Call("ok") with { Activity = "Tests.Installed.NumericKey", Inputs = [] }, CancellationToken.None,
            secretTenant: Tenant);

        Assert.Equal("hosted.input-invalid", transition.Fault!.Code);
        Assert.DoesNotContain(SecretValue, transition.Fault.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Two_credential_inputs_are_both_resolved_and_both_masked()
    {
        var (_, services, resolver, _) = Host();
        resolver.Values["payments.api-secret"] = $"canary{Guid.NewGuid():N}";
        var runner = new FixtureLeafInvocation(new InstalledActivityTests.Registry(("Tests.Installed.TwoKeys", typeof(TwoKeys))));
        var call = new Native.NativeHostedCall("Tests.Installed.TwoKeys", [], "instance-1", "frame-1", "producer", 0, "effect-1")
        {
            Secrets = new Dictionary<string, Native.NativeSecretReference>
            {
                ["apiKey"] = Reference, ["apiSecret"] = new("payments.api-secret")
            }
        };

        var transition = await runner.RunAsync(services, call, CancellationToken.None, secretTenant: Tenant);

        Assert.Equal("partner.refused", transition.Fault!.Code);
        Assert.Equal($"Rejected [secret:{SecretName}] with [secret:payments.api-secret].", transition.Fault.Message);
        Assert.Equal(2, resolver.Requests.Count);
    }

    // ---- background ---------------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_background_installed_activity_runs_as_a_job_whose_arguments_hold_no_secret()
    {
        var (runner, services, _, log) = Host();
        var workflow = InstalledActivityTests.MapInstalled<CallPartner>(Executable(InstalledActivityTests.Installed("producer", SecretRead("apiKey"),
            placement: ActivityExecutionPlacement.Background, extraInputs: [Credential()], alias: Alias)));
        var model = new Native.NativeExecutionModel(new Native.WorkflowRegistry().Add(workflow),
            new FixtureNativeOptions { RunRegisteredLeaf = (call, token) => runner.RunAsync(services, call, token, secretTenant: Tenant) });

        var first = await NativeTurn.StartAsync(model, workflow);

        Assert.Equal(Contract.ActorStatus.Running, first.Status);
        var (_, arguments) = Assert.Single(first.Jobs);
        Assert.DoesNotContain(SecretValue, arguments, StringComparison.Ordinal);
        Assert.DoesNotContain(SecretValue, JsonSerializer.Serialize(first.Native), StringComparison.Ordinal);
        Assert.Null(log.Seen);

        var done = await first.FinishJobsAsync(model);

        Assert.Equal(Contract.ActorStatus.Finished, done.Status);
        Assert.Equal(SecretValue, log.Seen);
        Assert.DoesNotContain(SecretValue, JsonSerializer.Serialize(done.Native), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_background_installed_activity_faults_masked_in_its_job()
    {
        var (runner, services, _, _) = Host();
        var workflow = InstalledActivityTests.MapInstalled<CallPartner>(Executable(InstalledActivityTests.Installed("producer", SecretRead("apiKey"),
            placement: ActivityExecutionPlacement.Background, extraInputs: [Credential(), Mode()], alias: Alias)), EngineHostCapabilities.All);
        workflow.Nodes["producer"].Inputs["mode"] = Native.Binding.Literal("fault");
        var model = new Native.NativeExecutionModel(new Native.WorkflowRegistry().Add(workflow),
            new FixtureNativeOptions { RunRegisteredLeaf = (call, token) => runner.RunAsync(services, call, token, secretTenant: Tenant) });

        var done = await (await NativeTurn.StartAsync(model, workflow)).FinishJobsAsync(model);

        Assert.Equal(Contract.ActorStatus.Faulted, done.Status);
        Assert.Equal("partner.refused", done.Output?["Code"]?.GetValue<string>());
        Assert.DoesNotContain(SecretValue, done.Output?["Message"]?.GetValue<string>(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null, 5_000)]
    [InlineData("null", 5_000)]
    [InlineData("2000", 2_000)]
    [InlineData("\"2000\"", 2_000)]
    [InlineData("\"00:00:02\"", 2_000)]
    [InlineData("\"PT2S\"", 2_000)]
    [InlineData("1", 1)]
    [InlineData("86400000", 86_400_000)]
    [InlineData("\"P1D\"", 86_400_000)]
    [InlineData("86400001", 5_000)]
    [InlineData("0", 5_000)]
    [InlineData("true", 5_000)]
    public async Task A_declared_placement_sets_the_time_limit_from_its_timeout_input_or_default(string? timeoutJson, long milliseconds)
    {
        var node = HostedBackground(timeout: null);
        if (timeoutJson is not null)
            node.Inputs["timeout"] = Native.Binding.Literal(JsonNode.Parse(timeoutJson));

        var turn = await NativeTurn.StartAsync(Native.Wf.Workflow("background", node), new FixtureNativeOptions());

        Assert.Equal(milliseconds, TimeLimit(turn));
    }

    [Fact]
    public async Task A_declared_default_sets_the_time_limit_when_the_activity_declares_no_timeout_input()
    {
        var node = new Native.Node("partner", typeof(Native.RegisteredLeaf))
        {
            Hosted = new Native.HostedActivityRef(Alias) { Background = new(DefaultTimeoutMilliseconds: 3_000, TimeoutOutcome: "TimedOut") }
        };

        var turn = await NativeTurn.StartAsync(Native.Wf.Workflow("background", node), new FixtureNativeOptions());

        Assert.Equal(3_000, TimeLimit(turn));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_activity_that_runs_past_its_time_limit_completes_on_the_declared_timeout_outcome(bool ignoresCancellation)
    {
        var told = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var workflow = Native.Wf.Workflow("background", HostedBackground(timeout: 50));
        var model = new Native.NativeExecutionModel(new Native.WorkflowRegistry().Add(workflow),
            new FixtureNativeOptions { RunRegisteredLeaf = Hang(ignoresCancellation, told) });
        var first = await NativeTurn.StartAsync(model, workflow);

        // A host runs its jobs without xUnit's synchronization context, which changes the order of cancellation callbacks.
        var done = await Task.Run(() => first.FinishJobsAsync(model));

        Assert.Equal(Contract.ActorStatus.Finished, done.Status);
        await told.Task.WaitAsync(TimeSpan.FromSeconds(10));
    }

    [Fact]
    public async Task An_activity_that_runs_past_its_time_limit_without_a_declared_timeout_outcome_faults()
    {
        var node = new Native.Node("partner", typeof(Native.RegisteredLeaf))
        {
            Hosted = new Native.HostedActivityRef(Alias) { Background = new(DefaultTimeoutMilliseconds: 50) }
        };
        var workflow = Native.Wf.Workflow("background", node);
        var model = new Native.NativeExecutionModel(new Native.WorkflowRegistry().Add(workflow),
            new FixtureNativeOptions { RunRegisteredLeaf = Hang(ignoresCancellation: false) });

        var done = await (await NativeTurn.StartAsync(model, workflow)).FinishJobsAsync(model);

        Assert.Equal(Contract.ActorStatus.Faulted, done.Status);
        Assert.Equal("job", done.Output?["Code"]?.GetValue<string>());
        Assert.Equal("The activity did not finish within its time limit.", done.Output?["Message"]?.GetValue<string>());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_workflow_can_let_a_time_limit_fault_instead_of_selecting_the_outcome(bool faults)
    {
        var node = new Native.Node("partner", typeof(Native.RegisteredLeaf))
        {
            Hosted = new Native.HostedActivityRef(Alias) { Background = new(null, 50, "TimedOut", "failWhenLate") }
        };
        node.Inputs["failWhenLate"] = Native.Binding.Literal(JsonValue.Create(faults));
        var workflow = Native.Wf.Workflow("background", node);
        var model = new Native.NativeExecutionModel(new Native.WorkflowRegistry().Add(workflow),
            new FixtureNativeOptions { RunRegisteredLeaf = Hang(ignoresCancellation: false) });
        var first = await NativeTurn.StartAsync(model, workflow);
        var (key, arguments) = Assert.Single(first.Jobs);

        var result = Assert.IsType<Native.BackgroundResult>(await model.ExecuteJobAsync(new TenantJob(first.Instance.Ref, key, arguments, Tenant), CancellationToken.None));

        Assert.Equal(faults ? ("Faulted", "The activity did not finish within its time limit.") : ("TimedOut", null), (result.Outcome, result.Fault?.Message));
    }

    // The host gives a cancelled job back, or its workflow is gone. Neither is a timeout.
    [Fact]
    public async Task A_cancelled_job_does_not_time_out()
    {
        var workflow = Native.Wf.Workflow("background", HostedBackground(timeout: 60_000));
        var model = new Native.NativeExecutionModel(new Native.WorkflowRegistry().Add(workflow),
            new FixtureNativeOptions { RunRegisteredLeaf = Hang(ignoresCancellation: false) });
        var first = await NativeTurn.StartAsync(model, workflow);
        var (key, arguments) = Assert.Single(first.Jobs);
        using var cancelled = new CancellationTokenSource(50);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await model.ExecuteJobAsync(new TenantJob(first.Instance.Ref, key, arguments, Tenant), cancelled.Token));
    }

    // Code that reports every timeout as a failure cannot tell a stopping host apart. The attempt must not count.
    [Fact]
    public async Task A_cancelled_job_that_reports_a_retryable_fault_has_not_failed()
    {
        var workflow = Native.Wf.Workflow("background", HostedBackground(timeout: 60_000));
        var model = new Native.NativeExecutionModel(new Native.WorkflowRegistry().Add(workflow), new FixtureNativeOptions
        {
            RunRegisteredLeaf = (_, _) => ValueTask.FromResult(new Native.Transition(Native.TransitionKind.Fault,
                Fault: new("service.timeout", "The service did not answer.") { IsRetryable = true }))
        });
        var first = await NativeTurn.StartAsync(model, workflow);
        var (key, arguments) = Assert.Single(first.Jobs);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await model.ExecuteJobAsync(new TenantJob(first.Instance.Ref, key, arguments, Tenant), new CancellationToken(canceled: true)));
    }

    // Its code still runs, so giving the job back would run it twice at the same time.
    [Fact]
    public async Task A_cancelled_job_whose_code_runs_past_its_time_limit_times_out()
    {
        var workflow = Native.Wf.Workflow("background", HostedBackground(timeout: 200));
        var model = new Native.NativeExecutionModel(new Native.WorkflowRegistry().Add(workflow),
            new FixtureNativeOptions { RunRegisteredLeaf = Hang(ignoresCancellation: true) });
        var first = await NativeTurn.StartAsync(model, workflow);
        var (key, arguments) = Assert.Single(first.Jobs);

        var result = await model.ExecuteJobAsync(new TenantJob(first.Instance.Ref, key, arguments, Tenant), new CancellationToken(canceled: true));

        Assert.Equal("TimedOut", Assert.IsType<Native.BackgroundResult>(result).Outcome);
    }

    [Fact]
    public async Task The_wait_for_a_host_costs_no_time_limit_and_is_recorded()
    {
        var workflow = Native.Wf.Workflow("background", HostedBackground(timeout: 1_000));
        var model = new Native.NativeExecutionModel(new Native.WorkflowRegistry().Add(workflow),
            new FixtureNativeOptions { UseStructuralJournal = true, RunRegisteredLeaf = new Recording([]).ExecuteAsync });
        // The turn's clock is years behind, so the job has waited far longer than its limit.
        var first = await NativeTurn.StartAsync(model, workflow);
        Assert.True(Assert.Single(first.Native.Waits).Value.Job!.Deadline > DateTimeOffset.UtcNow.AddYears(50).ToUnixTimeMilliseconds());
        var before = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        var done = await first.FinishJobsAsync(model);

        Assert.Equal(Contract.ActorStatus.Finished, done.Status);
        Assert.Contains(done.Recorded, entry => Native.NativeStructuralJournal.Read(entry, out var record) &&
            record is { Kind: Native.NativeJournalKind.Completed, Node: "partner" } && record.StartedAt >= before);
    }

    [Fact]
    public async Task A_background_installed_activity_on_a_host_that_runs_none_faults_unavailable()
    {
        var workflow = InstalledActivityTests.MapInstalled(Executable(InstalledActivityTests.Installed("producer", placement: ActivityExecutionPlacement.Background)));
        var model = new Native.NativeExecutionModel(new Native.WorkflowRegistry().Add(workflow), new Native.NativeExecutionOptions());

        var done = await (await NativeTurn.StartAsync(model, workflow)).FinishJobsAsync(model);

        Assert.Equal(Contract.ActorStatus.Faulted, done.Status);
        Assert.Equal("hosted.unavailable", done.Output?["Code"]?.GetValue<string>());
    }

    // The job carries the tenant the foundation ran it under, which the host's runner admits connections and secrets by.
    [Fact]
    public async Task A_background_job_hands_the_runner_its_tenant_and_null_reading()
    {
        var seen = new List<Native.NativeHostedCall>();
        var mapped = InstalledActivityTests.MapInstalled(Executable(InstalledActivityTests.Installed("producer", placement: ActivityExecutionPlacement.Background)));
        var workflow = new Native.Workflow(mapped.Id, mapped.Root, mapped.Variables, mapped.Definition) { DefaultOnNull = true, UndefinedAsNull = true };
        var model = new Native.NativeExecutionModel(new Native.WorkflowRegistry().Add(workflow),
            new FixtureNativeOptions { RunRegisteredLeaf = new Recording(seen).ExecuteAsync });
        var first = await NativeTurn.StartAsync(model, workflow);
        var (key, arguments) = Assert.Single(first.Jobs);

        await model.ExecuteJobAsync(new TenantJob(first.Instance.Ref, key, arguments, "tenant-b"), CancellationToken.None);

        var call = Assert.Single(seen);
        Assert.Equal("tenant-b", call.Tenant);
        // The job reads nulls as the workflow does, as an inline step does.
        Assert.True(call.DefaultOnNull);
        Assert.True(call.UndefinedAsNull);
    }

    // A durable external node commits attempt 1 before it runs; its job reports that attempt, as an inline step does.
    [Fact]
    public async Task A_background_job_hands_the_runner_its_committed_attempt()
    {
        var seen = new List<Native.NativeHostedCall>();
        var workflow = InstalledActivityTests.MapInstalled(Executable(InstalledActivityTests.Installed("producer", placement: ActivityExecutionPlacement.Background)));
        var model = new Native.NativeExecutionModel(new Native.WorkflowRegistry().Add(workflow),
            new FixtureNativeOptions { RunRegisteredLeaf = new Recording(seen).ExecuteAsync });
        var first = await NativeTurn.StartAsync(model, workflow);
        var (key, arguments) = Assert.Single(first.Jobs);
        var committed = JsonSerializer.Serialize(JsonSerializer.Deserialize<Native.BackgroundArgs>(arguments!)! with { Attempt = 1 });

        await model.ExecuteJobAsync(new TenantJob(first.Instance.Ref, key, committed, "tenant-b"), CancellationToken.None);

        Assert.Equal(1, Assert.Single(seen).Attempt);
    }

    // A duration too long for a TimeSpan takes the declared default, as a malformed one does.
    [Fact]
    public async Task A_timeout_too_long_for_a_time_span_takes_the_declared_default()
    {
        Assert.False(BoundedTimeout.TryParse(System.Text.Json.Nodes.JsonValue.Create("P1000000000D"), BoundedTimeout.OneDay, out _));
        var node = HostedBackground(timeout: null);
        node.Inputs["timeout"] = Native.Binding.Literal("P1000000000D");

        var turn = await NativeTurn.StartAsync(Native.Wf.Workflow("background", node), new FixtureNativeOptions());

        Assert.Equal(5_000, TimeLimit(turn));
    }

    [Theory]
    [InlineData("-1e300")]
    [InlineData("-5")]
    [InlineData("0")]
    public void A_timeout_of_no_positive_milliseconds_is_refused_without_overflowing(string milliseconds)
    {
        Assert.False(BoundedTimeout.TryParse(System.Text.Json.Nodes.JsonNode.Parse(milliseconds), BoundedTimeout.OneDay, out var timeout));
        Assert.Null(timeout);
    }

    // ---- fixtures -----------------------------------------------------------------------------------------------------

    private sealed record TenantJob(Contract.ActorRef Actor, string Key, string? Arguments, string? Tenant) : Contract.IJob
    {
        public string AttemptId => "attempt-1";
        public int AttemptNumber => 1;
        public int FailedAttempts => 0;
        public long? Deadline => null;
    }

    private sealed class Recording(List<Native.NativeHostedCall> seen)
    {
        public ValueTask<Native.Transition> ExecuteAsync(Native.NativeHostedCall call, CancellationToken cancellationToken)
        {
            seen.Add(call);
            return ValueTask.FromResult(new Native.Transition(Native.TransitionKind.Complete, null, "Done"));
        }
    }

    private static Func<Native.NativeHostedCall, CancellationToken, ValueTask<Native.Transition>> Hang(bool ignoresCancellation,
        TaskCompletionSource? told = null) =>
        async (_, token) =>
        {
            token.Register(() => told?.TrySetResult());
            await Task.Delay(Timeout.InfiniteTimeSpan, ignoresCancellation ? CancellationToken.None : token);
            throw new InvalidOperationException("Unreachable.");
        };

    private static long? TimeLimit(NativeTurn turn) =>
        JsonSerializer.Deserialize<Native.BackgroundArgs>(Assert.Single(turn.Jobs).Arguments!)!.TimeLimit;

    private static Native.Node HostedBackground(int? timeout)
    {
        var node = new Native.Node("partner", typeof(Native.RegisteredLeaf))
        {
            Hosted = new Native.HostedActivityRef(Alias) { Background = new("timeout", 5_000, "TimedOut") }
        };
        if (timeout is { } given) node.Inputs["timeout"] = Native.Binding.Literal(given);
        return node;
    }

    private static Native.NativeHostedCall Call(string mode) =>
        new(Alias, new JsonObject { ["mode"] = mode }, "instance-1", "frame-1", "producer", 0, "effect-1")
        {
            Secrets = new Dictionary<string, Native.NativeSecretReference> { ["apiKey"] = Reference }
        };

    private static (FixtureLeafInvocation Runner, IServiceProvider Services, FakeResolver Resolver, SecretLog Log) Host()
    {
        var resolver = new FakeResolver();
        var log = new SecretLog();
        var services = new ServiceCollection().AddSingleton<IRuntimeSecretResolver>(resolver).AddSingleton(log)
            .AddScoped<IRuntimeSecretMask, DefaultRuntimeSecretMask>().BuildServiceProvider();
        return (new FixtureLeafInvocation(new InstalledActivityTests.Registry((Alias, typeof(CallPartner)))), services, resolver, log);
    }

    private static ActivityInputContract Credential() =>
        new("apiKey", "ApiKey", new ValueTypeDescriptor("String"), false, true, false, null, ActivityValuePolicy.Default, isCredential: true);

    private static ActivityInputContract Mode() =>
        new("mode", "Mode", new ValueTypeDescriptor("String"), false, true, false, null, ActivityValuePolicy.Default);

    private static RuntimeInputBinding SecretRead(string input) =>
        new(input, new ValueTypeDescriptor("String"),
            new ValueProtectionPolicy(DurableValueLifecycle.Instance, DurableValueStorage.Inline, isSensitive: true, requiresEncryption: true),
            RuntimeInputBindingSource.SecretRead, secret: new RuntimeSecretReference(SecretName));

    private static Declared.IActivityRegistry Registry(Declared.BackgroundPlacement background) =>
        new Declared.ActivityRegistry([new Declared.ActivityRegistration(
            new Declared.ActivityDescriptor(Alias, "1.0.0", Declared.ActivityKind.Leaf, [], [], ["Done", "Found"], [], null, false,
                Declared.SideEffectProfile.External, background, new(Alias)),
            (_, _) => throw new InvalidOperationException("Not created while mapping."))]);

    public sealed class SecretLog
    {
        public string? Seen { get; set; }
        public ConnectionReference? Connection { get; set; }
        public bool Hangs { get; init; }
    }

    private sealed class FakeResolver : IRuntimeSecretResolver
    {
        public Dictionary<string, string> Values { get; } = new(StringComparer.Ordinal) { [SecretName] = SecretValue };
        public List<(string Tenant, string Name)> Requests { get; } = [];
        public Exception? Error { get; set; }

        public ValueTask<RuntimeSecretResolution> ResolveAsync(RuntimeSecretResolutionRequest request, CancellationToken cancellationToken = default)
        {
            Requests.Add((request.TenantId, request.Reference.Name));
            if (Error is not null) throw Error;
            return ValueTask.FromResult(Values.TryGetValue(request.Reference.Name, out var value)
                ? RuntimeSecretResolution.Success(value)
                : RuntimeSecretResolution.Failure("NotFound", isRetryable: false));
        }
    }

    [Declared.Background(TimeoutInput = nameof(Timeout), DefaultTimeoutMilliseconds = 1_000)]
    public abstract class TimeoutDeclaration : Declared.Activity<string>
    {
        [Declared.ActivityInput(Key = "timeout")]
        public string? Timeout { get; set; }
    }

    [Declared.Activity("Tests.TimeoutByProperty"), Declared.Version("1.0.0")]
    public sealed class TimeoutByProperty : TimeoutDeclaration
    {
        protected override ValueTask<Declared.ActivityTransition> ExecuteAsync(Declared.ActivityExecutionContext context) =>
            ValueTask.FromResult(Complete("finished"));
    }

    public sealed class NumericKey : Declared.Activity<Declared.ActivityUnit>
    {
        [Declared.ActivityInput(Key = "apiKey", IsCredential = true)]
        public int ApiKey { get; set; }

        protected override ValueTask<Declared.ActivityTransition> ExecuteAsync(Declared.ActivityExecutionContext context) =>
            ValueTask.FromResult(Complete(Declared.ActivityUnit.Value));
    }

    public sealed class TwoKeys : Declared.Activity<Declared.ActivityUnit>
    {
        [Declared.ActivityInput(Key = "apiKey", IsCredential = true)]
        public string? ApiKey { get; set; }

        [Declared.ActivityInput(Key = "apiSecret", IsCredential = true)]
        public string? ApiSecret { get; set; }

        protected override ValueTask<Declared.ActivityTransition> ExecuteAsync(Declared.ActivityExecutionContext context) =>
            ValueTask.FromResult(Fault("partner.refused", $"Rejected {ApiKey} with {ApiSecret}."));
    }

    [Declared.Activity(Alias)]
    [Declared.Version("1.0.0")]
    public sealed class CallPartner(SecretLog log) : Declared.Activity<Declared.ActivityUnit>
    {
        [Declared.ActivityInput(Key = "apiKey", IsCredential = true)]
        public string? ApiKey { get; set; }

        [Declared.ActivityInput(Key = "mode")]
        public string? Mode { get; set; }

        [Declared.ActivityInput(Key = "customerId")]
        public string? CustomerId { get; set; }

        protected override ValueTask<Declared.ActivityTransition> ExecuteAsync(Declared.ActivityExecutionContext context)
        {
            log.Seen = ApiKey;
            return Mode switch
            {
                "fault" => ValueTask.FromResult(Fault("partner.refused", $"The partner refused key {ApiKey}.")),
                "throw" => throw new InvalidOperationException($"Key {ApiKey} was rejected."),
                _ => ValueTask.FromResult(Complete(Declared.ActivityUnit.Value)),
            };
        }
    }

}
