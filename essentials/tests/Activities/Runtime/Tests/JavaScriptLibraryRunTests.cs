using System.Text.Json;
using Elsa.Activities.Runtime.Core.Models;
using Elsa.Activities.Runtime.Services;
using Elsa.Activities.Runtime.Tests.VariableLifecycle;
using Elsa.Activities.Scripting;
using Elsa.Activities.Scripting.Activities;
using Elsa.Activities.Testing;
using Elsa.Events;
using Elsa.Expressions;
using Elsa.Expressions.Core.Models;
using Elsa.Expressions.JavaScript;
using Elsa.Expressions.JavaScript.Core.Exceptions;
using Elsa.Expressions.JavaScript.Jint;
using Elsa.Expressions.JavaScript.Jint.Options;
using Elsa.Primitives.Models;
using Elsa.Serialization.SystemText;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Elsa.Activities.Runtime.Tests;

/// <summary>
/// Spec 1252 end to end, through the real engine, the real JavaScript evaluators and Run JavaScript: a function the
/// operator keeps in a library is called from a script and from an input expression, changes the caller's object, and
/// the step's execution records which library it ran with. A background step's input expression is evaluated on the
/// coordinator, so no library function runs on a worker.
/// </summary>
public sealed class JavaScriptLibraryRunTests
{
    // An Elsa 3 script file, used unchanged: only the namespace is assigned, in configuration.
    private const string AcmeLibrary = """
        function acmeValueAt(order, path) {
          return order[path];
        }

        function validateAcmeOrder(order, results) {
          if (!acmeValueAt(order, "id")) results.errors.push({ path: "id", message: "missing" });
        }

        function twice(n) {
          return n * 2;
        }
        """;

    private const string Validate = "const results = { errors: [] }; acme.validateAcmeOrder({ total: 5 }, results);";

    [Fact]
    public async Task A_script_calls_a_library_function_that_changes_its_argument_and_the_step_records_the_library()
    {
        await using var harness = NewHarness();
        var run = await RunAsync(harness, $"{Validate} return results.errors;", ArgumentsLiteral());

        run.AssertWorkflowCompleted();
        var state = run.AssertCompleted("node-js");
        Assert.Equal(
            """[{"path":"id","message":"missing"}]""",
            state.Completion!.Result.InlineValue!.Value.GetProperty("value").GetRawText());
        AssertLibraryRecord(Assert.Single(state.Warnings!));
    }

    [Fact]
    public async Task An_input_expression_calls_a_library_function_that_changes_its_argument_and_the_step_records_the_library()
    {
        await using var harness = NewHarness();
        var run = await RunAsync(harness, "return args.errors;", ArgumentsExpression($"(() => {{ {Validate} return {{ errors: results.errors }}; }})()"));

        run.AssertWorkflowCompleted();
        var state = run.AssertCompleted("node-js");
        Assert.Equal(
            """[{"path":"id","message":"missing"}]""",
            state.Completion!.Result.InlineValue!.Value.GetProperty("value").GetRawText());
        // The expression used the library; the script itself did not.
        AssertLibraryRecord(Assert.Single(state.InputSnapshot!.Warnings!));
        Assert.Null(state.Warnings);
    }

    [Fact]
    public async Task A_script_step_that_fails_after_using_the_library_still_records_it()
    {
        await using var harness = NewHarness();
        var run = await RunAsync(harness, $"{Validate} throw new Error('acme said no');", ArgumentsLiteral());

        var state = run.State("node-js");
        Assert.Equal(ActivityExecutionStatus.Faulted, state.Status);
        AssertLibraryRecord(Assert.Single(state.Warnings!));
    }

    [Fact]
    public async Task A_step_that_does_not_use_the_library_records_nothing()
    {
        await using var harness = NewHarness();
        var run = await RunAsync(harness, "return 1;", ArgumentsLiteral());

        run.AssertWorkflowCompleted();
        var state = run.AssertCompleted("node-js");
        Assert.Null(state.Warnings);
        Assert.Null(state.InputSnapshot!.Warnings);
    }

    // FR-019: the default is safe by construction. The input expression of a background step is evaluated on the
    // coordinator when the step starts; the worker gets the value from the input snapshot and runs no expression.
    [Fact]
    public async Task A_background_steps_input_expression_calls_the_library_on_the_coordinator_before_any_worker_runs()
    {
        await using var harness = NewHarness(background: true);
        var contract = ClrActivityContractTestBuilder.BuildContract(typeof(BackgroundIncrementActivity));
        var count = new ValueTypeDescriptor("Int32");
        var node = new ExecutableNode(
            executableNodeId: "node-bg",
            authoredActivityId: "authored-node-bg",
            activityType: typeof(BackgroundIncrementActivity).FullName!,
            activityTypeVersion: "1.0.0",
            descriptorType: WellKnownRuntimeActivityConsumers.ClrActivity,
            descriptorPayload: contract.DescriptorPayload,
            inputBindings: new Dictionary<string, RuntimeInputBinding>
            {
                [nameof(BackgroundIncrementActivity.Count)] = new(
                    nameof(BackgroundIncrementActivity.Count),
                    count,
                    ValueProtectionPolicy.InstanceInline,
                    RuntimeInputBindingSource.Expression,
                    expression: new RuntimeExpressionBinding(
                        "JavaScript",
                        "acme.twice(20)",
                        new RuntimeValueTypeDescriptor("alias", "Int32", null),
                        parameters: new Dictionary<string, ExpressionParameterBinding>(),
                        options: JsonSerializer.SerializeToElement(new { }),
                        capabilityProfile: ExpressionCapabilityProfiles.BindingReadonlyV1))
            },
            metadata: new Dictionary<string, string>(),
            executionPlacement: ActivityExecutionPlacement.Background,
            activityContract: contract);

        var reference = await harness.PublishAsync(WorkflowExecutionHarness.NewExecutable(node), "javascript-library-background");
        await harness.StartPublishedAsync(reference, harness.ExecutionId, tenantId: WorkflowExecutionHarness.Partition.Value);

        // No worker has run: the coordinator admitted the step with the value the library function gave.
        BackgroundActivityWorkClaim? claim;
        await using (var scope = await harness.Services.GetRequiredService<IPersistenceOperationScopeFactory>()
                         .CreateAsync(new PersistenceScope(WorkflowExecutionHarness.Partition.Value)))
        {
            var runtime = scope.ServiceProvider.GetRequiredService<IRuntimeResumptionService>();
            for (var pass = 0; pass < 4; pass++)
                await runtime.SweepAsync(new RuntimeResumptionSweepRequest(backlogBatchSize: 100, recoveryScanBatchSize: 100, maxExecutionsPerSweep: 100));
            var admitted = (await harness.ReadRunAsync(harness.ExecutionId)).State("node-bg");
            Assert.NotEqual(ActivityExecutionStatus.Completed, admitted.Status);
            Assert.Equal(40, admitted.InputSnapshot!.Values[nameof(BackgroundIncrementActivity.Count)].InlineValue!.Value.GetInt32());
            AssertLibraryRecord(Assert.Single(admitted.InputSnapshot.Warnings!));
            claim = await scope.ServiceProvider.GetRequiredService<IBackgroundActivityWorkStore>()
                .ClaimNextAsync("library-test-worker", DateTimeOffset.UtcNow, TimeSpan.FromMinutes(1));
        }

        Assert.NotNull(claim);
        await harness.Services.GetRequiredService<BackgroundActivityWorker>()
            .ExecuteClaimAsync(new PersistenceScope(WorkflowExecutionHarness.Partition.Value), claim);
        await using (var scope = await harness.Services.GetRequiredService<IPersistenceOperationScopeFactory>()
                         .CreateAsync(new PersistenceScope(WorkflowExecutionHarness.Partition.Value)))
        {
            var runtime = scope.ServiceProvider.GetRequiredService<IRuntimeResumptionService>();
            for (var pass = 0; pass < 4; pass++)
                await runtime.SweepAsync(new RuntimeResumptionSweepRequest(backlogBatchSize: 100, recoveryScanBatchSize: 100, maxExecutionsPerSweep: 100));
        }

        var run = await harness.ReadRunAsync(harness.ExecutionId);
        run.AssertWorkflowCompleted();
        // The worker ran the body on the value the coordinator had already put in the snapshot.
        run.AssertCompleted("node-bg");
    }

    private static void AssertLibraryRecord(ExecutionWarning record)
    {
        Assert.Equal(JavaScriptValueDiagnostics.LibraryUsed, record.Code);
        Assert.Equal(ExecutionWarningSeverity.Information, record.Severity);
        Assert.Equal("acme", record.Details!["namespace"]);
        Assert.Equal(
            Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(AcmeLibrary))),
            record.Details["hash"]);
    }

    private static WorkflowExecutionHarness NewHarness(bool background = false)
    {
        var builder = WorkflowExecutionHarness.Create()
            .WithFeature(services => new ActivitiesScriptingFeature().ConfigureServices(services));
        if (background)
            builder = builder.WithFeature(services => new BackgroundActivitiesFeature { RunWorkers = false }.ConfigureServices(services));
        return builder
            .ConfigureServices(services =>
            {
                services.AddLogging();
                services.AddMemoryCache();
                services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
                if (background)
                    services.AddScoped<IRuntimeResumptionService, Elsa.Workflows.Runtime.Services.Recovery.RuntimeResumptionService>();
                new EventsFeature().ConfigureServices(services);
                new SerializationFeature().ConfigureServices(services);
                new ExpressionsFeature().ConfigureServices(services);
                new JavaScriptFeature().ConfigureServices(services);
                new JintFeature { Libraries = [new JavaScriptLibraryOptions { Namespace = "acme", Text = AcmeLibrary }] }.ConfigureServices(services);
            })
            .Build("actexec-js-library");
    }

    private static async Task<WorkflowExecutionRun> RunAsync(WorkflowExecutionHarness harness, string script, RuntimeInputBinding arguments)
    {
        var node = new ExecutableNode(
            executableNodeId: "node-js",
            authoredActivityId: "authored-js",
            activityType: typeof(RunJavaScript).FullName!,
            activityTypeVersion: "1.0.0",
            descriptorType: "test",
            descriptorPayload: JsonSerializer.SerializeToElement(new { }),
            inputBindings: new Dictionary<string, RuntimeInputBinding>
            {
                ["script"] = Literal("script", "String", JsonSerializer.SerializeToElement(script)),
                ["arguments"] = arguments
            },
            metadata: new Dictionary<string, string>());

        return await harness.RunAsync(
            WorkflowExecutionHarness.NewExecutable(node),
            allowPendingWorkOnTerminalCompletion: true,
            allowAcceptedButFaulted: true);
    }

    private static RuntimeInputBinding ArgumentsLiteral() => Literal("arguments", "JsonElement", JsonSerializer.SerializeToElement(new { }));

    private static RuntimeInputBinding Literal(string key, string alias, JsonElement value)
    {
        var type = new ValueTypeDescriptor(alias);
        var policy = ValueProtectionPolicy.InstanceInline;
        return new RuntimeInputBinding(key, type, policy, RuntimeInputBindingSource.Literal, literal: ValueEnvelope.Inline(type, value, policy));
    }

    private static RuntimeInputBinding ArgumentsExpression(string source)
    {
        var type = new ValueTypeDescriptor("JsonElement");
        var policy = ValueProtectionPolicy.InstanceInline;
        return new RuntimeInputBinding(
            "arguments",
            type,
            policy,
            RuntimeInputBindingSource.Expression,
            expression: new RuntimeExpressionBinding(
                "JavaScript",
                source,
                new RuntimeValueTypeDescriptor("alias", "JsonElement", null),
                parameters: new Dictionary<string, ExpressionParameterBinding>(),
                options: JsonSerializer.SerializeToElement(new { }),
                capabilityProfile: ExpressionCapabilityProfiles.BindingReadonlyV1));
    }
}
