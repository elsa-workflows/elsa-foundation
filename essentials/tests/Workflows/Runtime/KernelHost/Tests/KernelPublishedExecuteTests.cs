using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using CShells;
using Elsa.Activities.DispatchWorkflow.Design;
using Elsa.ActorFoundation.Hosting;
using Elsa.Api.AspNetCore;
using Elsa.Expressions.Core.Contracts;
using Elsa.Expressions.Core.Models;
using Elsa.Expressions.JavaScript.Core.Contracts;
using Elsa.Foundation.Identity.Authorization;
using Elsa.Foundation.Identity.Core.Authorization;
using Elsa.Foundation.Identity.Extensions;
using Elsa.Primitives.Models;
using Elsa.Serialization.Core;
using Elsa.Workflows.Publishing.Api.Authorization;
using Elsa.Workflows.Runtime.Api;
using Elsa.Workflows.Runtime.Api.Authorization;
using Elsa.Workflows.Runtime.Api.Handlers;
using Elsa.Workflows.Runtime.Api.Models;
using Elsa.Workflows.Runtime.Api.Services;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Persistence.Core.Extensions;
using Elsa.Persistence.Core.Models;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Extensions;
using Elsa.Workflows.Runtime.KernelApi;
using Elsa.Workflows.Runtime.KernelHost;
using Elsa.Workflows.Runtime.KernelHosting;
using Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore;
using Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.DependencyInjection;
using Kernel.Foundation.Hosting;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Xunit;
using Xunit.Abstractions;
using static Elsa.Workflows.Runtime.KernelHost.Tests.Compiled;
using Contract = Kernel.Foundation.Contracts;

namespace Elsa.Workflows.Runtime.KernelHost.Tests;

public sealed partial class KernelPublishedExecuteTests(ITestOutputHelper output)
{
    private const string FoundationDatabase = "KERNEL_EXECUTE_FOUNDATION_POSTGRES";
    private const string RuntimeDatabase = "KERNEL_EXECUTE_RUNTIME_POSTGRES";
    private const string RateLimitedSubject = "rate-limited-inline";
    private static readonly PersistenceScope Scope = new(PersistenceScope.DefaultValue);

    private enum StandardExecuteCoverage { Combined, Admission, Recovery, InlineJobs, InlineJobsBFirst, InlineJobsSequential }

    [Fact]
    public Task Sqlite_standard_execute_admits_published_native_and_flowchart() =>
        RunAsync(false, coverage: StandardExecuteCoverage.Admission, timing: new(output));

    [Fact]
    public Task Sqlite_standard_execute_recovers_published_native_and_flowchart() =>
        RunAsync(false, coverage: StandardExecuteCoverage.Recovery, timing: new(output));

    [Fact]
    public Task Sqlite_workflow_recovery_projects_reduced_history() => RunAsync(false, reducedHistoryOnly: true);

    [Fact]
    public Task Sqlite_direct_test_runs_use_an_isolated_prepared_root() => RunAsync(false, directTests: true);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task Sqlite_ephemeral_test_runs_preserve_completion_policy(bool recordCompletion) =>
        RunAsync(false, directTests: true, recordEphemeralTestCompletion: recordCompletion);

    [Fact]
    public Task Sqlite_ephemeral_test_runs_attach_the_exact_compiled_child() =>
        RunAsync(false, directTests: true, recordEphemeralTestCompletion: false, attachedTests: true);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task Sqlite_held_ephemeral_http_keeps_exact_owner_completion(bool recordCompletion) =>
        RunAsync(false, directTests: true, recordEphemeralTestCompletion: recordCompletion, heldEphemeralTests: true);

    [SkippableFact]
    public Task PostgreSql_held_ephemeral_http_records_completion() => PostgreSqlHeldEphemeralAsync(true);

    [SkippableFact]
    public Task PostgreSql_held_ephemeral_http_settles_after_observation_timeout() => PostgreSqlHeldEphemeralAsync(false);

    private static Task PostgreSqlHeldEphemeralAsync(bool recordCompletion)
    {
        Skip.If(string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(FoundationDatabase)) ||
            string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(RuntimeDatabase)), "Requires two dedicated PostgreSQL databases.");
        return RunAsync(true, directTests: true, recordEphemeralTestCompletion: recordCompletion, heldEphemeralTests: true);
    }

    [SkippableFact]
    public Task PostgreSql_ephemeral_test_runs_attach_the_exact_compiled_child()
    {
        Skip.If(string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(FoundationDatabase)) ||
            string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(RuntimeDatabase)), "Requires two dedicated PostgreSQL databases.");
        return RunAsync(true, directTests: true, recordEphemeralTestCompletion: false, attachedTests: true);
    }

    [SkippableFact]
    public Task PostgreSql_standard_execute_admits_published_native_and_flowchart()
    {
        Skip.If(string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(FoundationDatabase)) ||
            string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(RuntimeDatabase)), "Requires two dedicated PostgreSQL databases.");
        return RunAsync(true);
    }

    [SkippableFact]
    public Task PostgreSql_direct_test_runs_use_an_isolated_prepared_root()
    {
        Skip.If(string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(FoundationDatabase)) ||
            string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(RuntimeDatabase)), "Requires two dedicated PostgreSQL databases.");
        return RunAsync(true, directTests: true);
    }

    [SkippableFact]
    public Task PostgreSql_ephemeral_test_runs_record_completion_when_configured() => PostgreSqlEphemeralTestAsync(recordCompletion: true);

    [SkippableFact]
    public Task PostgreSql_ephemeral_test_runs_report_write_free_completion_and_promotion() => PostgreSqlEphemeralTestAsync(recordCompletion: false);

    private static Task PostgreSqlEphemeralTestAsync(bool recordCompletion)
    {
        Skip.If(string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(FoundationDatabase)) ||
            string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(RuntimeDatabase)), "Requires two dedicated PostgreSQL databases.");
        return RunAsync(true, directTests: true, recordEphemeralTestCompletion: recordCompletion);
    }

    [Fact]
    public Task Sqlite_shipped_ephemeral_execute_reports_volatile_completion_and_committed_promotion() => RunAsync(false, inline: true);

    [SkippableFact]
    public Task PostgreSql_shipped_ephemeral_execute_reports_volatile_completion_and_committed_promotion()
    {
        Skip.If(string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(FoundationDatabase)) ||
            string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(RuntimeDatabase)), "Requires two dedicated PostgreSQL databases.");
        return RunAsync(true, inline: true);
    }

    private static StandardExecuteCoverage JobCoverage(string order) => order switch
    {
        "a" => StandardExecuteCoverage.InlineJobs,
        "b" => StandardExecuteCoverage.InlineJobsBFirst,
        "sequence" => StandardExecuteCoverage.InlineJobsSequential,
        _ => throw new ArgumentOutOfRangeException(nameof(order))
    };

    [Theory]
    [InlineData("a")]
    [InlineData("b")]
    [InlineData("sequence")]
    public Task Published_ephemeral_execute_promotes_parallel_jobs_in_the_first_turn_on_Sqlite(string order) =>
        RunAsync(false, inline: true, coverage: JobCoverage(order));

    [SkippableTheory]
    [InlineData(true, "a")]
    [InlineData(true, "b")]
    [InlineData(true, "sequence")]
    [InlineData(false, "a")]
    [InlineData(false, "b")]
    [InlineData(false, "sequence")]
    public async Task Published_ephemeral_execute_promotes_parallel_jobs_in_the_first_turn_on_PostgreSql(bool shared, string order)
    {
        Skip.If(string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(SharedDatabase)), SharedDatabaseRequired);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        await using var runtime = await SharedPostgresDatabase.CreateAsync("inline_jobs", deadline.Token);
        await using var foundation = shared ? null : await SharedPostgresDatabase.CreateAsync("inline_engine", deadline.Token);
        await RunAsync("PostgreSql", null, foundation?.ConnectionString, runtime.ConnectionString, directTests: false, inline: true,
            recordEphemeralTestCompletion: null, attachedTests: false, heldEphemeralTests: false, reducedHistoryOnly: false,
            deadline.Token, timing: null, JobCoverage(order));
    }

    private static async Task RunAsync(bool postgres, bool directTests = false, bool inline = false, bool? recordEphemeralTestCompletion = null,
        bool attachedTests = false, bool heldEphemeralTests = false, bool reducedHistoryOnly = false,
        ExecuteTiming? timing = null, StandardExecuteCoverage coverage = StandardExecuteCoverage.Combined)
    {
        var budget = TimeSpan.FromSeconds(60);
        using var deadline = new CancellationTokenSource(budget);
        timing?.Start(budget);
        DirectoryInfo? directory = null;
        try
        {
            directory = postgres ? null : Directory.CreateDirectory(
                Path.Combine(Directory.GetCurrentDirectory(), $"kernel-published-execute-{Guid.NewGuid():N}"));
            var foundation = postgres ? Environment.GetEnvironmentVariable(FoundationDatabase) : null;
            var runtime = postgres ? Environment.GetEnvironmentVariable(RuntimeDatabase)! : new SqliteConnectionStringBuilder
            {
                DataSource = Path.Combine(directory!.FullName, "runtime.db"), Pooling = false
            }.ToString();
            if (postgres) Assert.NotEqual(new Npgsql.NpgsqlConnectionStringBuilder(foundation).Database,
                new Npgsql.NpgsqlConnectionStringBuilder(runtime).Database);
            await RunAsync(postgres ? "PostgreSql" : "Sqlite", directory?.FullName, foundation, runtime, directTests, inline,
                recordEphemeralTestCompletion, attachedTests, heldEphemeralTests, reducedHistoryOnly, deadline.Token, timing, coverage);
        }
        catch
        {
            timing?.CaptureFailure(deadline.Token);
            timing?.WriteFailure();
            throw;
        }
        finally { directory?.Delete(recursive: true); }
    }

    private static async Task RunAsync(string provider, string? directory, string? foundation, string runtime, bool directTests, bool inline,
        bool? recordEphemeralTestCompletion, bool attachedTests, bool heldEphemeralTests, bool reducedHistoryOnly,
        CancellationToken token, ExecuteTiming? timing, StandardExecuteCoverage coverage)
    {
        var canonical = ExecutableOf("execute-native", "canonical-publication", Sequence("sequence",
            SetOutput("input", "message", Request("input", "message")), SetOutput("variable", "seed", VariableRead("input", "seed-key"))),
            Variable("seed-key", "seed", "authored-variable"));
        var contract = new WorkflowExecutableInputContract(WorkflowExecutableInputContract.CurrentVersion,
            [new("message", new TypeReference("String"), isRequired: false, JsonSerializer.SerializeToElement("authored-input"))]);
        canonical = new(canonical.Identity, canonical.RootActivity, canonical.ResumeTargets, canonical.CreatedAt,
            canonical.CompatibilityMetadata, contract, canonical.Dependencies, canonical.RuntimeRequirements, canonical.StorageDriverRequirements,
            canonical.IncidentStrategy, workflowVariables: canonical.WorkflowVariables);
        var alias = PublishedAs(canonical, "native-blue", "2");
        var sibling = PublishedAs(canonical, "native-sibling", "3");
        var flowchart = ExecutableOf("execute-flowchart", "flowchart", Node("flow", Types.Flowchart,
            structure: Structure("elsa.flowchart.structure", new { startNodeId = "output", connections = Array.Empty<object>(), variables = Array.Empty<object>() }),
            slots: [Slot("Flowchart.Activities", SetOutput("output", "message", Request("input", "message")))]));

        var waiting = ExecutableOf("execute-waiting", "waiting", Sequence("sequence",
            Node("delay", Types.Delay, [Literal("Duration", "00:00:45", "TimeSpan")])));
        const string nativeRoute = "recoverable-native";
        const string flowchartRoute = "recoverable-flowchart";
        var recoverable = ExecutableOf("execute-recoverable", "recoverable", Sequence("sequence", RecoveryNodes(nativeRoute)));
        var recoverableFlowchart = ExecutableOf("execute-recoverable-flow", "recoverable-flow", Node("flow", Types.Flowchart,
            structure: Structure("elsa.flowchart.structure", new
            {
                startNodeId = "wait",
                connections = new[]
                {
                    new { source = new { nodeId = "wait", port = "Done" }, target = new { nodeId = "output" } },
                    new { source = new { nodeId = "output", port = "Done" }, target = new { nodeId = "reply" } }
                }
            }), slots: [Slot("Flowchart.Activities", RecoveryNodes(flowchartRoute))]));
        var pure = Ephemeral(ExecutableOf("inline-native", "inline-native", Sequence("sequence", SetOutput("inline-output", "message", Literal("value", "no durable run")))));
        var slow = Ephemeral(ExecutableOf("inline-flowchart", "inline-flowchart", Node("flow", Types.Flowchart,
            structure: Structure("elsa.flowchart.structure", new
            {
                startNodeId = "delay",
                connections = new[] { new { source = new { nodeId = "delay", port = "Done" }, target = new { nodeId = "output" } } },
                variables = Array.Empty<object>()
            }), slots: [Slot("Flowchart.Activities", Node("delay", Types.Delay, [Literal("Duration", "00:00:06", "TimeSpan")]),
                SetOutput("output", "message", Literal("value", "flowchart finished")))])));
        var retractedInline = Ephemeral(ExecutableOf("inline-retracted", "inline-retracted", Sequence("sequence",
            Node("delay", Types.Delay, [Literal("Duration", "00:00:06", "TimeSpan")]))));
        var initialFault = Ephemeral(ExecutableOf("inline-initial-fault", "inline-initial-fault", Sequence("sequence",
            SetOutput("first-output", "message", Expression("value", "JavaScript", "'recovered'", "String")))));
        var uncertain = Ephemeral(ExecutableOf("inline-uncertain", "inline-uncertain", Sequence("sequence",
            Node("blocked-script", Types.RunJavaScript, [Literal("Script", "return 1;", "String")]))));
        var refusedInlineTest = Ephemeral(ExecutableOf("inline-test-refused", "inline-test-refused", Sequence("sequence",
            Node("missing", "Acme.NotInstalled"))));

        var builder = WebApplication.CreateBuilder();
        builder.WebHost.ConfigureKestrel(kestrel => kestrel.Listen(IPAddress.Loopback, 0));
        builder.Logging.SetMinimumLevel(LogLevel.Warning);
        builder.Services.AddElsaEndpoints();
        builder.Services.AddHttpContextAccessor();
        builder.Services.AddAuthentication("KernelExecuteFixture").AddScheme<AuthenticationSchemeOptions, FixtureAuthentication>("KernelExecuteFixture", _ => { });
        builder.Services.AddFoundationIdentityAbstractions(options => options.NormalizedAuthenticationTypes = new HashSet<string>(StringComparer.Ordinal)
            { "KernelExecuteFixture" });
        builder.Services.AddPermissionContributor<WorkflowPublishingPermissionContributor>();
        builder.Services.ReplaceCurrentSubjectPermissionAuthorizer<FixtureReadAuthorizer>();
        builder.Services.AddAuthorization();
        builder.Services.AddSingleton<IWorkflowExecutableStartPolicy>(new FixturePolicy(directTests ? WorkflowRunKind.TestRun : WorkflowRunKind.PublishedRun));
        builder.Services.AddSingleton<IPermissionResourceHandler, FixtureRunPolicy>();
        builder.Services.AddSingleton<IWellKnownTypeRegistry, FixtureTypes>();
        builder.Services.AddSingleton(new ShellSettings(new ShellId("default")));
        var expressions = new FixtureExpressions();
        builder.Services.AddSingleton<IPortableExpressionEvaluator>(expressions);
        var scripts = new BlockingScript();
        if (inline || recordEphemeralTestCompletion is false) builder.Services.AddSingleton<IJavaScriptScriptEvaluator>(scripts);
        builder.Services.AddSingleton(new WorkflowHttpEndpointSettings("/fixture/workflows", TimeSpan.FromSeconds(3), 4096,
            (context, _, _) => { context.Response.StatusCode = 504; return ValueTask.CompletedTask; }));
        KernelRuntimeFixture.Add(builder.Services, provider, runtime);
        var pinBoundary = new PinBoundary();
        var sequential = coverage == StandardExecuteCoverage.InlineJobsSequential;
        var inlineJobs = sequential || coverage is StandardExecuteCoverage.InlineJobs or StandardExecuteCoverage.InlineJobsBFirst;
        // The real store also supplies the shared PostgreSQL atomic admission contract.
        if (!inlineJobs)
        {
            var pinDescriptor = builder.Services.Last(item => item.ServiceType == typeof(IRuntimeKernelExecutablePinStore));
            builder.Services.Remove(pinDescriptor);
            builder.Services.AddScoped<IRuntimeKernelExecutablePinStore>(services => new FixturePins(
                (IRuntimeKernelExecutablePinStore)ActivatorUtilities.CreateInstance(services, pinDescriptor.ImplementationType!), pinBoundary));
        }
        var retainedApi = new WorkflowsRuntimeKernelRetainedApiFeature();
        retainedApi.ConfigureServices(builder.Services);
        if (recordEphemeralTestCompletion is { } record)
            builder.Services.AddSingleton(new PersistenceModeOptions { RecordCompletion = record });
        var kernel = new WorkflowsRuntimeKernelFeature();
        kernel.ConfigureServices(builder.Services);
        // The imported compatibility fixture still reads a historical Event wait. Its module owns the old key.
        new Elsa.Activities.Primitives.ActivitiesPrimitivesFeature().ConfigureServices(builder.Services);
        var verifiesRecovery = !recordEphemeralTestCompletion.HasValue && !attachedTests && !directTests && !inline;
        var usesHttp = heldEphemeralTests || verifiesRecovery;
        if (!inlineJobs) Compiled.RegisterFixtureActivities(builder.Services, projectPrototypeRequests: false);
        var httpActivities = new Elsa.Activities.Http.KernelActivitiesHttpFeature();
        if (inlineJobs)
        {
            new Elsa.Activities.ControlFlow.ActivitiesControlFlowFeature().ConfigureServices(builder.Services);
            new Elsa.Activities.Sequence.ActivitiesSequenceFeature().ConfigureServices(builder.Services);
            httpActivities.ConfigureServices(builder.Services);
        }
        else if (usesHttp)
        {
            new Elsa.Activities.Sequence.ActivitiesSequenceFeature().ConfigureServices(builder.Services);
            new Elsa.Http.HttpFeature(new CShells.Features.ShellFeatureContext(new ShellSettings(new ShellId("default")), []))
                .ConfigureServices(builder.Services);
            httpActivities.ConfigureServices(builder.Services);
            Compiled.UseRegisteredHttpActivities(builder.Services);
        }
        var kernelHosting = new WorkflowsRuntimeKernelHostingFeature
        {
            LocalPickup = inlineJobs ? new KernelShellStorage.PickupSettings() : null,
            Provider = provider,
            SqlitePath = directory is null ? null : Path.GetRelativePath(Directory.GetCurrentDirectory(), Path.Combine(directory, "foundation.db")),
            PostgresConnectionString = foundation
        };
        kernelHosting.ConfigureServices(builder.Services);
        kernel.PostConfigureServices(builder.Services);
        retainedApi.PostConfigureServices(builder.Services);
        if (usesHttp || inlineJobs) httpActivities.PostConfigureServices(builder.Services);
        // #6752: Cancel's Terminate replies can be scripted, so its unconfirmed (503) answers are driven through the endpoint.
        var operatorDescriptor = builder.Services.Last(item => item.ServiceType == typeof(KernelOperatorIngress));
        var operators = (KernelOperatorIngress)operatorDescriptor.ImplementationInstance!;
        var terminates = new ScriptedTerminates();
        builder.Services.Remove(operatorDescriptor);
        builder.Services.AddSingleton(operators with { Open = async (accepts, cancel) => terminates.Wrap(await operators.Open(accepts, cancel)) });
        if (inline)
        {
            var startDescriptor = builder.Services.Last(item => item.ServiceType == typeof(IWorkflowExecutionStartService));
            builder.Services.Remove(startDescriptor);
            builder.Services.AddScoped<IWorkflowExecutionStartService>(services =>
            {
                var context = services.GetRequiredService<IHttpContextAccessor>();
                if (context.HttpContext?.User.FindFirstValue(IdentityClaimTypes.UserId) != RateLimitedSubject)
                    return (IWorkflowExecutionStartService)startDescriptor.ImplementationFactory!(services);
                var runtimeShell = services.GetRequiredService<KernelShellRuntime>();
                var dispatch = new KernelPublishedRunDispatcher(services.GetRequiredService<IServiceScopeFactory>(),
                    services.GetRequiredService<KernelServing>(), Scope, runtimeShell.StartPublishedAsync,
                    (_, _, _, _) => ValueTask.FromResult(new InlineStartOutcome(InlineStartDisposition.Unavailable)
                    {
                        RefusalReason = Contract.RefusalReason.RateLimited, RetryAfter = TimeSpan.FromMilliseconds(1250)
                    }));
                return new WorkflowExecutionStartService(dispatch, services.GetRequiredService<IWorkflowExecutableStore>(), context,
                    services.GetRequiredService<NormalizedPrincipalValidator>());
            });
        }

        var scopeAdmission = new FixtureTestScopeAdmission();
        if (recordEphemeralTestCompletion is false || heldEphemeralTests)
        {
            var admissionDescriptor = builder.Services.Single(item => item.ServiceType == typeof(IWorkflowTestScopeAdmissionStore));
            builder.Services.Remove(admissionDescriptor);
            builder.Services.AddScoped<IWorkflowTestScopeAdmissionStore>(services => new ObservedTestScopeAdmission(
                (IWorkflowTestScopeAdmissionStore)admissionDescriptor.ImplementationFactory!(services), scopeAdmission));
        }
        await using var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        retainedApi.MapEndpoints(app, app.Environment);
        kernelHosting.MapEndpoints(app, app.Environment);
        if (usesHttp) httpActivities.MapEndpoints(app, app.Environment);
        var calls = new System.Collections.Concurrent.ConcurrentQueue<string>();
        var started = new[] { "a", "b", "downstream" }.ToDictionary(id => id,
            _ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
        var release = started.Keys.ToDictionary(id => id,
            _ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
        if (inlineJobs)
        {
            app.MapGet("/fixture/job/{branch}", async (string branch, CancellationToken aborted) =>
            {
                calls.Enqueue(branch);
                started[branch].TrySetResult();
                using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, aborted);
                await release[branch].Task.WaitAsync(stop.Token);
                return Results.Ok();
            });
        }
        var scopes = app.Services.GetRequiredService<IServiceScopeFactory>();
        await using var publication = await scopes.CreateAsyncScopeAsync(Scope);
        var stores = publication.ServiceProvider;
        timing?.Mark("runtime-migration");
        await stores.GetRequiredService<RuntimeDbContext>().Database.MigrateAsync(token);
        timing?.Mark("workflow-publication");
        var materials = stores.GetRequiredService<IWorkflowExecutableStore>();
        if (!inlineJobs) await PublishFixturesAsync();

        async Task PublishFixturesAsync()
        {
            await materials.SaveAsync(canonical, token);
            await materials.SaveAsync(flowchart, token);
            await materials.SaveAsync(waiting, token);
            await PublishAsync(alias, "blue");
            await PublishAsync(sibling, "default");
            await PublishAsync(flowchart, "default");
            await PublishAsync(waiting, "default");
            if (verifiesRecovery)
            {
                await materials.SaveAsync(recoverable, token);
                await materials.SaveAsync(recoverableFlowchart, token);
                await PublishAsync(recoverable, "default");
                await PublishAsync(recoverableFlowchart, "default");
            }
            await materials.SaveAsync(pure, token);
            await PublishAsync(pure, "default");
            if (recordEphemeralTestCompletion.HasValue)
            {
                await materials.SaveAsync(slow, token);
                await materials.SaveAsync(refusedInlineTest, token);
                if (recordEphemeralTestCompletion is false) await materials.SaveAsync(uncertain, token);
            }
            if (inline)
            {
                foreach (var candidate in new[] { slow, retractedInline, initialFault, uncertain })
                {
                    await materials.SaveAsync(candidate, token);
                    await PublishAsync(candidate, "default");
                }
            }
        }

        var shell = app.Services.GetRequiredService<KernelShellRuntime>();
        timing?.Mark("shell-start");
        if (inlineJobs && directory is null && foundation is null) await shell.PrepareStoreAsync(token);
        await shell.StartAsync(token);
        try
        {
            timing?.Mark("app-start");
            await app.StartAsync(token);
            var address = Assert.Single(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses);
            using var http = new HttpClient { BaseAddress = new(address) };
            var isolatedActors = new List<Contract.ActorRef>();
            if (heldEphemeralTests)
            {
                await VerifyHeldEphemeralTestsAsync(recordEphemeralTestCompletion!.Value);
                if (!recordEphemeralTestCompletion.Value) await VerifyAttachedTestsAsync();
                return;
            }
            if (attachedTests)
            {
                await VerifyAttachedTestsAsync();
                return;
            }
            if (recordEphemeralTestCompletion is { } recordCompletion)
            {
                await VerifyEphemeralMappingRefusalAsync(refusedInlineTest);
                await VerifyEphemeralTestAsync(pure, recordCompletion);
                if (!recordCompletion)
                {
                    await VerifyEphemeralCancellationBeforeOfferAsync(uncertain);
                    await VerifyEphemeralCancellationAsync(uncertain);
                    await VerifyEphemeralTestAsync(slow, expectActor: true);
                    await VerifyInterruptedStopRejoinsSettlementsAsync(pure);
                }
                return;
            }
            if (directTests)
            {
                await VerifyDirectTestAsync(canonical, "workflow-draft-snapshot", "draft:witness", closeBeforePin: false, interruptAfterPin: true);
                await VerifyDirectTestAsync(flowchart, "workflow-definition-version", "saved-witness", closeBeforePin: false);
                await VerifyDirectTestAsync(waiting, "workflow-definition-version", "stop-witness", closeBeforePin: false, stop: true);
                await VerifyDirectTestAsync(waiting, "workflow-definition-version", "expire-witness", closeBeforePin: false, expire: true);
                await VerifyDirectTestAsync(waiting, "workflow-definition-version", "closed-witness", closeBeforePin: true);
                await VerifyExpiryAsync();
                return;
            }
            if (inline)
            {
                await VerifyInlineAsync();
                return;
            }
            if (reducedHistoryOnly)
            {
                await VerifyReducedHistoryProjectionsAsync();
                return;
            }

            if (coverage == StandardExecuteCoverage.Recovery)
            {
                await VerifyFullRecoveryAsync(EmbeddedTenant.Bind(Scope.Value), await shell.ReadAsync(token));
                return;
            }

            var target = WorkflowActivationReferenceIdentity.Create("publish-native-blue");
            timing?.Mark("execute-admission");
            using var ambiguous = await ExecuteAsync(canonical.Identity.ArtifactId, new { });
            Assert.Equal(HttpStatusCode.Conflict, ambiguous.StatusCode);
            using var wrongTenant = await ExecuteAsync(alias.Identity.ArtifactId, new { sourceReferenceId = target }, tenant: "another-tenant");
            Assert.Equal(HttpStatusCode.NotFound, wrongTenant.StatusCode);
            using var invalid = await ExecuteAsync(alias.Identity.ArtifactId, new { sourceReferenceId = target, inputs = new { unexpected = 1 } });
            Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
            using var denied = await ExecuteAsync(alias.Identity.ArtifactId, new { sourceReferenceId = target }, subject: "deny");
            Assert.True(denied.StatusCode == HttpStatusCode.InternalServerError,
                $"Expected Execute policy failure, got {denied.StatusCode}: {await denied.Content.ReadAsStringAsync(token)}");
            pinBoundary.BeforeAdmission = async (source, cancellationToken) =>
            {
                if (source.DefinitionId != sibling.Identity.DefinitionId) return;
                await using var retracting = await scopes.CreateAsyncScopeAsync(Scope);
                var coordinator = retracting.ServiceProvider.GetRequiredService<IWorkflowActivationCoordinator>();
                Assert.True((await coordinator.DeactivateAsync(new(sibling, "default", WorkflowActivationSource.Publishing, 1), cancellationToken)).Succeeded);
                pinBoundary.Retracted = true;
            };
            using var stale = await ExecuteAsync(sibling.Identity.ArtifactId,
                new { sourceReferenceId = WorkflowActivationReferenceIdentity.Create("publish-native-sibling") }, subject: "retract");
            Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
            Assert.True(pinBoundary.Retracted);
            var bound = EmbeddedTenant.Bind(Scope.Value);
            var reads = await shell.ReadAsync(token);
            Assert.Empty((await reads.ListAsync(bound, new(), cancellationToken: token)).Items);
            await using var pinScope = await scopes.CreateAsyncScopeAsync(Scope);
            var pins = pinScope.ServiceProvider.GetRequiredService<IRuntimeKernelExecutablePinStore>();
            Assert.Empty(await pins.ListPinnedExecutableArtifactIdsAsync(token));

            timing?.Mark("native-execution");
            using var native = await ExecuteAsync(alias.Identity.ArtifactId, new { sourceReferenceId = target });
            var completed = await VerifyAsync(native, alias, canonical.Identity, "blue", "authored-input", "authored-variable");
            // A published root is born with its definition and executable labels, and its birth row records the executable.
            var born = Assert.IsType<Contract.ActorView>(await reads.GetAsync(bound, new(completed), token)).Header.Labels;
            Assert.Equal(canonical.Identity.ArtifactId, born["executable"]);
            Assert.Equal(alias.Identity.DefinitionId, born["definition"]);
            Assert.Equal(canonical.Identity.ArtifactId, await BirthExecutableAsync(completed));
            timing?.Mark("flowchart-execution");
            using var flow = await ExecuteAsync(flowchart.Identity.ArtifactId, new { inputs = new { message = "flowchart-input" } }, tenant: "default");
            var completedFlow = await VerifyAsync(flow, flowchart, flowchart.Identity, "default", "flowchart-input");
            // The activations' open protection rows cover both published starts (#6350): neither writes a pin, and the
            // rows keep both executables rooted.
            Assert.Empty(await pins.ListPinnedExecutableArtifactIdsAsync(token));
            var rooted = await stores.GetRequiredService<IWorkflowExecutableStore>().ListMaterialRetentionRootIdsAsync(token);
            Assert.Contains(canonical.Identity.ArtifactId, rooted);
            Assert.Contains(flowchart.Identity.ArtifactId, rooted);
            timing?.Mark("execute-idempotency");
            await VerifyIdempotencyKeyAsync();

            timing?.Mark("retention-and-delete");
            var coordinator = stores.GetRequiredService<IWorkflowActivationCoordinator>();
            Assert.True((await coordinator.DeactivateAsync(new(alias, "blue", WorkflowActivationSource.Publishing, 1), token)).Succeeded);
            var references = stores.GetRequiredService<IWorkflowExecutableSourceReferenceStore>();
            await references.RetireAsync(target, DateTimeOffset.UtcNow, "retention-witness", token);
            Assert.NotNull((await references.FindAsync(target, token))?.DeletedAt);
            await VerifyExecutableRetentionAsync(http, canonical.Identity.ArtifactId, target, count: 1, HttpStatusCode.OK, token);
            var otherSource = WorkflowActivationReferenceIdentity.Create("publish-native-sibling");
            await references.RetireAsync(otherSource, DateTimeOffset.UtcNow, "retention-witness", token);
            await VerifyExecutableRetentionAsync(http, canonical.Identity.ArtifactId, otherSource, count: 1, HttpStatusCode.NotFound, token);

            using var forbiddenDelete = await DeleteAsync(completed, manage: false);
            Assert.Equal(HttpStatusCode.Forbidden, forbiddenDelete.StatusCode);
            using var foreignDelete = await DeleteAsync(completed, manage: true, tenant: "another-tenant");
            Assert.Equal(HttpStatusCode.NotFound, foreignDelete.StatusCode);
            using var aliasDelete = await DeleteAsync(completed, manage: true, tenantAlias: "another-tenant");
            Assert.Equal(HttpStatusCode.NotFound, aliasDelete.StatusCode);
            using var mismatchedDelete = await DeleteAsync(completed, manage: true, tenant: "default", tenantAlias: "another-tenant");
            Assert.Equal(HttpStatusCode.NotFound, mismatchedDelete.StatusCode);
            Assert.NotNull(await reads.GetAsync(bound, new(completed), token));
            if (directory is not null)
            {
                var connection = new SqliteConnectionStringBuilder { DataSource = Path.Combine(directory, "foundation.db"), Pooling = false };
                await using var locked = new SqliteConnection(connection.ToString());
                await locked.OpenAsync(token);
                await using var write = locked.BeginTransaction(deferred: false);
                timing?.Mark("delete-competing-writer");
                using var busy = await DeleteAsync(completed, manage: true);
                Assert.Equal(HttpStatusCode.Conflict, busy.StatusCode);
                await write.RollbackAsync(token);
                Assert.NotNull(await reads.GetAsync(bound, new(completed), token));
            }
            timing?.Mark("delete-and-authorization");
            await VerifyDeletedAsync(completed);
            await VerifyExecutableRetentionAsync(http, canonical.Identity.ArtifactId, target, count: 0, HttpStatusCode.NotFound, token);

            var delayed = await StartWaitingAsync();
            await VerifyDeletedAsync(delayed);

            var reauthorized = await StartWaitingAsync();
            using var deniedPurge = await DeleteAsync(reauthorized, manage: true, subject: "deny-terminal-purge");
            Assert.Equal(HttpStatusCode.NotFound, deniedPurge.StatusCode);
            Assert.Equal(Contract.ActorStatus.Cancelled, (await reads.GetAsync(bound, new(reauthorized), token))?.Header.Status);
            await VerifyDeletedAsync(reauthorized);
            timing?.Mark("cancellation");
            await VerifyCancellationAsync(completedFlow);
            if (coverage != StandardExecuteCoverage.Admission) await VerifyFullRecoveryAsync(bound, reads);
            if (provider == "PostgreSql") await VerifyReducedHistoryProjectionsAsync();

            async Task VerifyFullRecoveryAsync(Contract.BoundScope owner, Contract.IActorReads recoveryReads)
            {
                var nativeParkSelection = await VerifyRecoveryAsync(recoverable, nativeRoute, owner, recoveryReads);
                await VerifyRecoveryAsync(recoverableFlowchart, flowchartRoute, owner, recoveryReads, nativeParkSelection);
            }

            async Task VerifyReducedHistoryProjectionsAsync()
            {
                var bound = EmbeddedTenant.Bind(Scope.Value);
                var reads = await shell.ReadAsync(token);
                var serving = app.Services.GetRequiredService<KernelServing>();
                var slot = WorkflowActivationSlotIdentity.Create(recoverable.Identity.DefinitionId, "default");
                var workflow = (serving.Find(slot) ?? throw new InvalidOperationException("The recovery workflow is not served.")).Workflow;
                var ingress = await shell.IngressAsync(token);
                foreach (var history in new[] { Contract.History.State, Contract.History.Minimal })
                {
                    expressions.IsAvailable = false;
                    var start = Kernel.WorkflowActor.WorkflowActor.Start(Kernel.Native.NativeExecutionModel.Start(workflow) with { History = history });
                    var admission = await ingress.SendAsync(bound, new Contract.Target.Start(start), Guid.NewGuid().ToString("N"),
                        Contract.Kinds.Start, cancellationToken: token);
                    Assert.Equal(Contract.AdmissionOutcome.Accepted, admission.Outcome);
                    var actor = Assert.IsType<Contract.ActorRef>(admission.Actor);
                    var projected = new ProjectedRun(reads, bound, actor, recoverable.Identity.DefinitionId, history);
                    await projected.ReadAsync(Contract.ActorStatus.Running, parked: false, token);

                    using var fault = await http.PostAsync("/fixture/workflows/" + nativeRoute, null, token);
                    var park = await projected.ReadAsync(Contract.ActorStatus.Faulted, parked: true, token);
                    expressions.IsAvailable = true;
                    using var recovery = await RequestRecoveryAsync(actor, HttpMethod.Post, selection: park.Selection);
                    Assert.Equal(HttpStatusCode.Accepted, recovery.StatusCode);
                    await projected.ReadAsync(Contract.ActorStatus.Running, parked: false, token);

                    using var completed = await http.PostAsync("/fixture/workflows/" + nativeRoute, null, token);
                    Assert.Equal(HttpStatusCode.OK, completed.StatusCode);
                    await projected.ReadAsync(Contract.ActorStatus.Finished, parked: false, token);
                }
            }

            async Task VerifyIdempotencyKeyAsync()
            {
                const string key = "order-42:attempt";
                var keyed = new { inputs = new { message = "keyed-input" }, idempotencyKey = key };
                var runs = (await reads.ListAsync(bound, new(), cancellationToken: token)).Items.Count;
                using var first = await ExecuteAsync(flowchart.Identity.ArtifactId, keyed);
                var id = await VerifyAsync(first, flowchart, flowchart.Identity, "default", "keyed-input");

                // A retry with the same key and request answers with the first run, not a second one.
                using var retry = await ExecuteAsync(flowchart.Identity.ArtifactId, keyed);
                Assert.Equal(HttpStatusCode.OK, retry.StatusCode);
                var repeated = Assert.IsType<WorkflowExecutionStartDispatchView>(
                    await retry.Content.ReadFromJsonAsync<WorkflowExecutionStartDispatchView>(token));
                Assert.Equal(nameof(WorkflowExecutionCommandDispatchStatus.Duplicate), repeated.CommandDispatchStatus);
                Assert.Equal(id, repeated.WorkflowExecutionId);
                Assert.Equal(id, repeated.AgentId);
                Assert.Equal(flowchart.Identity.ArtifactId, repeated.ArtifactId);
                Assert.Equal(flowchart.Identity.ArtifactHash, repeated.ArtifactHash);
                Assert.Equal(WorkflowActivationSlotIdentity.Create(flowchart.Identity.DefinitionId, "default"), repeated.SlotId);
                Assert.Null(repeated.Reason);

                // The same key with different inputs is a conflict, never the first run.
                using var changed = await ExecuteAsync(flowchart.Identity.ArtifactId,
                    new { inputs = new { message = "other-input" }, idempotencyKey = key });
                Assert.Equal(HttpStatusCode.Conflict, changed.StatusCode);
                var conflict = Assert.IsType<WorkflowExecutionStartDispatchView>(
                    await changed.Content.ReadFromJsonAsync<WorkflowExecutionStartDispatchView>(token));
                Assert.Equal(nameof(WorkflowExecutionCommandDispatchStatus.Rejected), conflict.CommandDispatchStatus);
                Assert.Equal("IdempotencyKeyConflict", conflict.Reason);
                Assert.NotEqual(id, conflict.WorkflowExecutionId);
                // Every attempt with this key carries the same derived operation id.
                var envelope = KernelStartIdempotency.OperationId(Scope.Value, flowchart.Identity.ArtifactId, key);
                Assert.Equal(envelope, repeated.EnvelopeId);
                Assert.Equal(envelope, conflict.EnvelopeId);
                Assert.Equal(envelope, conflict.WorkflowExecutionId);

                foreach (var invalidKey in new[] { "", "has space", new string('k', 129), "naïve" })
                {
                    using var invalid = await ExecuteAsync(flowchart.Identity.ArtifactId, new { inputs = new { message = "x" }, idempotencyKey = invalidKey });
                    Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
                    // The dispatch request itself refuses an empty key; every other invalid key gets the key rule.
                    var problem = await invalid.Content.ReadAsStringAsync(token);
                    Assert.True(invalidKey.Length == 0 || problem.Contains("idempotency key must be 1 to 128", StringComparison.Ordinal),
                        $"[{invalidKey}] {problem}");
                }
                Assert.Equal(runs + 1, (await reads.ListAsync(bound, new(), cancellationToken: token)).Items.Count);
            }

            async Task VerifyInlineAsync()
            {
                var scope = EmbeddedTenant.Bind(Scope.Value);
                var read = await shell.ReadAsync(token);
                if (inlineJobs)
                {
                    if (directory is null)
                        Assert.Equal(foundation is null, app.Services.GetRequiredService<KernelShellStorage>().AtomicFirstTurn);
                    // Hold each request until the test observes its predecessor or its independent sibling.
                    ExecutableNode Call(string id) => SendHttp(id, [Literal("Url", $"{address}/fixture/job/{id}", "Uri")]);
                    var parallel = Node("parallel", "Elsa.Parallel",
                        structure: Structure("elsa.parallel.structure", new { branches = new[] { new { name = "a", activity = "a" }, new { name = "b", activity = "b" } } }),
                        slots: [Slot("Parallel.Branch[a]", Call("a")), Slot("Parallel.Branch[b]", Call("b"))]);
                    var workflow = Ephemeral(ExecutableOf("inline-jobs", "inline-jobs", Sequence("sequence",
                        sequential ? Sequence("ordered", Call("a"), Call("b")) : parallel, Call("downstream"),
                        SetOutput("joined", "message", Literal("value", "both finished")))));
                    await materials.SaveAsync(workflow, token);
                    await PublishAsync(workflow, "default");
                    var receipt = await InlineAsync(workflow, HttpStatusCode.OK, "Committed");
                    Assert.Equal("Running", receipt.ActorStatus);
                    Assert.Equal(nameof(WorkflowExecutionCommandDispatchStatus.Accepted), receipt.CommandDispatchStatus);
                    var execution = new Contract.ActorRef(Assert.IsType<string>(receipt.WorkflowExecutionId));
                    var first = coverage == StandardExecuteCoverage.InlineJobsBFirst ? "b" : "a";
                    var second = first == "b" ? "a" : "b";
                    await started[first].Task.WaitAsync(token);
                    if (sequential) Assert.Equal(new[] { "a" }, calls.ToArray());
                    else await started[second].Task.WaitAsync(token);
                    var initialRevision = Assert.IsType<long>((await read.TailAsync(scope, execution, cancellationToken: token)).JournalHeadRevision);
                    Assert.False(started["downstream"].Task.IsCompleted);
                    release[first].SetResult();
                    if (sequential) await started[second].Task.WaitAsync(token);
                    while ((await read.TailAsync(scope, execution, cancellationToken: token)).JournalHeadRevision == initialRevision)
                        await Task.Delay(25, token);
                    var partial = Assert.IsType<Contract.ActorView>(await read.GetAsync(scope, execution, token));
                    Assert.Equal(Contract.ActorStatus.Running, partial.Header.Status);
                    await AssertCompletionsAsync(first);
                    Assert.False(started["downstream"].Task.IsCompleted);
                    Assert.Equal(new[] { "a", "b" }, calls.Order(StringComparer.Ordinal));
                    release[second].SetResult();
                    await started["downstream"].Task.WaitAsync(token);
                    release["downstream"].SetResult();
                    var view = Assert.IsType<Contract.ActorView>(await read.GetAsync(scope, execution, token));
                    while (view.Header.Status == Contract.ActorStatus.Running)
                    {
                        await Task.Delay(25, token);
                        view = Assert.IsType<Contract.ActorView>(await read.GetAsync(scope, execution, token));
                    }
                    Assert.Equal(Contract.ActorStatus.Finished, view.Header.Status);
                    await AssertCompletionsAsync(first, second, sequential ? "ordered" : "parallel", "downstream");
                    Assert.Equal("downstream", calls.Last());
                    Assert.Equal(new[] { "a", "b", "downstream" }, calls.Order(StringComparer.Ordinal));
                    if (sequential) Assert.Equal(new[] { "a", "b", "downstream" }, calls.ToArray());
                    Assert.Equal(receipt.SourceReferenceId, Kernel.WorkflowActor.WorkflowActor.DescribeRun(view.Header)?.PublishedStart?.SourceReferenceId);
                    var result = await Assert.IsAssignableFrom<Contract.IActorTerminalOutputReads>(read).ReadTerminalOutputAsync(scope,
                        execution, view.Header.EndedAt!.Value, includeValues: true, cancellationToken: token);
                    using var values = JsonDocument.Parse(Assert.IsType<byte[]>(result?.Values));
                    Assert.Equal("both finished", values.RootElement.GetProperty("message").GetString());

                    async Task AssertCompletionsAsync(params string[] expected)
                    {
                        var journal = Assert.IsAssignableFrom<Contract.IActorSequencedJournalReads>(read);
                        var page = Assert.IsType<Contract.ActorSequencedJournalPage>(
                            await journal.ReadSequencedJournalAsync(scope, execution, 0, null, 100, token));
                        Assert.True(page.CapturedFromStart);
                        Assert.Equal(page.UpperSequence, page.ScannedThroughSequence);
                        var completed = new List<string>();
                        foreach (var item in page.Items)
                        {
                            using var document = JsonDocument.Parse(Assert.IsType<string>(item.Entry));
                            if (Kernel.Native.NativeStructuralJournal.Read(document.RootElement, out var entry) &&
                                entry is { Kind: Kernel.Native.NativeJournalKind.Completed, Node: "a" or "b" or "parallel" or "ordered" or "downstream" })
                                completed.Add(entry.Node);
                        }
                        Assert.Equal(expected, completed);
                    }
                    return;
                }
                var pinRead = stores.GetRequiredService<IRuntimeKernelExecutablePinStore>();
                var initial = await DurableRowCountAsync();
                var pinTail = await pinRead.ReadOpenTailAsync(Scope, token);

                using var wrongTenant = await ExecuteAsync(pure.Identity.ArtifactId, new { }, tenant: "different-tenant");
                Assert.Equal(HttpStatusCode.NotFound, wrongTenant.StatusCode);
                var volatileResult = await InlineAsync(pure, HttpStatusCode.OK, "Volatile");
                Assert.Equal("Finished", volatileResult.ActorStatus);
                Assert.Equal(nameof(WorkflowExecutionCommandDispatchStatus.Accepted), volatileResult.CommandDispatchStatus);
                Assert.Null(volatileResult.WorkflowExecutionId);
                Assert.Null(volatileResult.AgentId);
                Assert.Null(await read.GetAsync(scope, new(volatileResult.EnvelopeId), token));
                using (var response = await ReadRunAsync(volatileResult.EnvelopeId))
                    Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
                Assert.Equal(initial, await DurableRowCountAsync());
                Assert.Equal(pinTail, await pinRead.ReadOpenTailAsync(Scope, token));

                // An inline start keeps no durable receipt, so it refuses an idempotency key instead of ignoring it.
                using (var keyed = await ExecuteAsync(pure.Identity.ArtifactId, new
                {
                    sourceReferenceId = WorkflowActivationReferenceIdentity.Create("publish-" + pure.Identity.DefinitionId),
                    idempotencyKey = "inline-key"
                }))
                {
                    Assert.Equal(HttpStatusCode.Conflict, keyed.StatusCode);
                    var refusal = Assert.IsType<WorkflowExecutionStartDispatchView>(
                        await keyed.Content.ReadFromJsonAsync<WorkflowExecutionStartDispatchView>(token));
                    Assert.Equal("IdempotencyKeyRequiresDurableStart", refusal.Reason);
                }
                Assert.Equal(initial, await DurableRowCountAsync());

                var rateReceipt = await InlineAsync(pure, HttpStatusCode.TooManyRequests, "Unavailable", RateLimitedSubject);
                Assert.True(rateReceipt.Shed);
                Assert.Equal("RateLimited", rateReceipt.Reason);
                Assert.Equal(2, rateReceipt.RetryAfterSeconds);
                Assert.Null(rateReceipt.WorkflowExecutionId);

                pinBoundary.BeforeAdmission = async (source, ct) =>
                {
                    if (source.DefinitionId != retractedInline.Identity.DefinitionId) return;
                    await using var retract = await scopes.CreateAsyncScopeAsync(Scope);
                    var coordinator = retract.ServiceProvider.GetRequiredService<IWorkflowActivationCoordinator>();
                    Assert.True((await coordinator.DeactivateAsync(new(retractedInline, "default", WorkflowActivationSource.Publishing, 1), ct)).Succeeded);
                    pinBoundary.Retracted = true;
                };
                var refused = await InlineAsync(retractedInline, HttpStatusCode.Conflict, "Refused");
                Assert.True(pinBoundary.Retracted);
                Assert.Null(refused.WorkflowExecutionId);
                Assert.Equal(initial, await DurableRowCountAsync());
                Assert.Empty(await pinRead.ListPinnedExecutableArtifactIdsAsync(token));

                var promoted = await InlineAsync(slow, HttpStatusCode.OK, "Committed");
                Assert.Equal("Running", promoted.ActorStatus);
                var actor = new Contract.ActorRef(Assert.IsType<string>(promoted.WorkflowExecutionId));
                var row = Assert.IsType<Contract.ActorView>(await read.GetAsync(scope, actor, token));
                Assert.Equal(promoted.SourceReferenceId, Kernel.WorkflowActor.WorkflowActor.DescribeRun(row.Header)?.PublishedStart?.SourceReferenceId);
                using (var response = await ReadRunAsync(actor.Id))
                {
                    Assert.True(response.StatusCode == HttpStatusCode.OK, $"Committed run read returned {response.StatusCode}: {await response.Content.ReadAsStringAsync(token)}");
                    var details = Assert.IsType<WorkflowInstanceDetailsView>(await response.Content.ReadFromJsonAsync<WorkflowInstanceDetailsView>(token));
                    Assert.Equal(nameof(PersistenceMode.Ephemeral), details.PersistenceMode);
                    Assert.Equal("boundary-level", details.InspectionGranularity);
                }
                // The activation's open protection row covers the promoted start (#6350): no pin, and the material stays rooted.
                Assert.DoesNotContain(slow.Identity.ArtifactId, await pinRead.ListPinnedExecutableArtifactIdsAsync(token));
                Assert.Contains(slow.Identity.ArtifactId, await stores.GetRequiredService<IWorkflowExecutableStore>().ListMaterialRetentionRootIdsAsync(token));
                while ((row = (await read.GetAsync(scope, actor, token))!).Header.Status == Contract.ActorStatus.Running)
                    await Task.Delay(25, token);
                Assert.Equal(Contract.ActorStatus.Finished, row.Header.Status);
                var data = await Assert.IsAssignableFrom<Contract.IActorTerminalOutputReads>(read).ReadTerminalOutputAsync(scope, actor,
                    row.Header.EndedAt!.Value, includeValues: true, cancellationToken: token);
                using var output = JsonDocument.Parse(Assert.IsType<byte[]>(data?.Values));
                Assert.Equal("flowchart finished", output.RootElement.GetProperty("message").GetString());

                var parked = await InlineAsync(initialFault, HttpStatusCode.OK, "Committed");
                Assert.Equal("Faulted", parked.ActorStatus);
                Assert.Equal(nameof(WorkflowExecutionCommandDispatchStatus.AcceptedButFaulted), parked.CommandDispatchStatus);
                var parkedActor = new Contract.ActorRef(Assert.IsType<string>(parked.WorkflowExecutionId));
                Assert.True(await read.GetAsync(scope, parkedActor, token) is { Header: { Status: Contract.ActorStatus.Faulted, EndedAt: null } });
                Assert.DoesNotContain(initialFault.Identity.ArtifactId, await pinRead.ListPinnedExecutableArtifactIdsAsync(token));
                Assert.Contains(initialFault.Identity.ArtifactId, await stores.GetRequiredService<IWorkflowExecutableStore>().ListMaterialRetentionRootIdsAsync(token));

                try
                {
                    var pending = InlineAsync(uncertain, HttpStatusCode.GatewayTimeout, "Unknown");
                    await scripts.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5), token);
                    var waitingSince = System.Diagnostics.Stopwatch.GetTimestamp();
                    Assert.False(pending.IsCompleted);
                    var unknown = await pending;
                    Assert.True(System.Diagnostics.Stopwatch.GetElapsedTime(waitingSince) >= TimeSpan.FromSeconds(8));
                    Assert.False(unknown.Shed);
                    Assert.Null(unknown.WorkflowExecutionId);
                    Assert.Null(unknown.RetryAfterSeconds);
                }
                finally { scripts.Released.TrySetResult(); }

                await shell.StopAsync(token);
                var unavailable = await InlineAsync(pure, HttpStatusCode.TooManyRequests, "Unavailable");
                Assert.True(unavailable.Shed);
                Assert.Null(unavailable.WorkflowExecutionId);

                async Task<HttpResponseMessage> ReadRunAsync(string run)
                {
                    using var request = new HttpRequestMessage(HttpMethod.Get, $"/runtime/workflows/instances/{run}");
                    request.Headers.Add("X-Fixture-Subject", "accepted");
                    request.Headers.Add("X-Fixture-Tenant", Scope.Value);
                    request.Headers.Add("X-Fixture-Read", "yes");
                    request.Headers.Add("X-Fixture-Inspect", "yes");
                    return await http.SendAsync(request, token);
                }

                async Task<WorkflowExecutionStartDispatchView> InlineAsync(WorkflowExecutable executable, HttpStatusCode status,
                    string disposition, string subject = "accepted")
                {
                    var started = System.Diagnostics.Stopwatch.GetTimestamp();
                    while (true)
                    {
                        using var response = await ExecuteAsync(executable.Identity.ArtifactId, new
                        {
                            sourceReferenceId = WorkflowActivationReferenceIdentity.Create("publish-" + executable.Identity.DefinitionId)
                        }, subject: subject);
                        var receipt = Assert.IsType<WorkflowExecutionStartDispatchView>(await response.Content.ReadFromJsonAsync<WorkflowExecutionStartDispatchView>(token));
                        // A newly started owner can briefly have no partitions. Only definitive pre-queue responses can be retried.
                        if (status != HttpStatusCode.TooManyRequests && response.StatusCode == HttpStatusCode.TooManyRequests &&
                            receipt.PersistenceOutcome == "Unavailable" && System.Diagnostics.Stopwatch.GetElapsedTime(started) < TimeSpan.FromSeconds(8))
                        {
                            await Task.Delay(100, token);
                            continue;
                        }
                        Assert.True(response.StatusCode == status, $"Inline Execute returned {response.StatusCode}: {await response.Content.ReadAsStringAsync(token)}");
                        Assert.Equal(disposition, receipt.PersistenceOutcome);
                        Assert.Equal(executable.Identity.ArtifactId, receipt.ArtifactId);
                        if (status == HttpStatusCode.GatewayTimeout) Assert.Null(response.Headers.RetryAfter);
                        if (status == HttpStatusCode.TooManyRequests)
                            Assert.Equal(TimeSpan.FromSeconds(receipt.RetryAfterSeconds!.Value), response.Headers.RetryAfter?.Delta);
                        return receipt;
                    }
                }
            }

            async Task SeedAssignmentReadFixtureAsync(Contract.ActorRef actor, Contract.BoundScope owner)
            {
                await using System.Data.Common.DbConnection db = directory is null
                    ? new Npgsql.NpgsqlConnection(foundation)
                    : new SqliteConnection(new SqliteConnectionStringBuilder
                        { DataSource = Path.Combine(directory, "foundation.db"), ForeignKeys = true, Pooling = false }.ToString());
                await db.OpenAsync(token);
                await using var tx = await db.BeginTransactionAsync(token);
                await using var command = db.CreateCommand();
                command.Transaction = tx;
                command.CommandText = """
                    INSERT INTO "FoundationAssignmentOccurrences"
                        ("Tenant", "Reference", "Revision", "Ordinal", "Declaration", "ActivityExecution", "RecordedAt", "Disposition")
                    SELECT "Tenant", "Reference", 1, 1, 'fixture-declaration', 'fixture-write', "UpdatedAt", 0
                    FROM "FoundationWorkflowHistory" WHERE "Tenant" = @tenant AND "Reference" = @reference;
                    INSERT INTO "FoundationAssignmentPayloads" ("Tenant", "Reference", "Revision", "Ordinal", "ExpiresAt", "Payload")
                    VALUES (@tenant, @reference, 1, 1, @expires, @payload)
                    """;
                foreach (var (name, value) in new (string, object)[]
                    { ("tenant", owner.Tenant), ("reference", actor.Id),
                        ("expires", DateTimeOffset.UtcNow.AddMinutes(2).ToUnixTimeMilliseconds()), ("payload", "110"u8.ToArray()) })
                {
                    var parameter = command.CreateParameter();
                    (parameter.ParameterName, parameter.Value) = (name, value);
                    command.Parameters.Add(parameter);
                }
                Assert.Equal(2, await command.ExecuteNonQueryAsync(token));
                await tx.CommitAsync(token);
            }

            async Task<string?> BirthExecutableAsync(string reference)
            {
                await using System.Data.Common.DbConnection db = directory is null
                    ? new Npgsql.NpgsqlConnection(foundation)
                    : new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = Path.Combine(directory, "foundation.db"), Pooling = false }.ToString());
                await db.OpenAsync(token);
                await using var command = db.CreateCommand();
                command.CommandText = "SELECT \"Executable\" FROM \"FoundationRootBirths\" WHERE \"Reference\" = @reference";
                var parameter = command.CreateParameter();
                (parameter.ParameterName, parameter.Value) = ("reference", reference);
                command.Parameters.Add(parameter);
                return await command.ExecuteScalarAsync(token) as string;
            }

            async Task<long> DurableRowCountAsync(bool birthsOnly = false)
            {
                await using System.Data.Common.DbConnection db = directory is null
                    ? new Npgsql.NpgsqlConnection(foundation)
                    : new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = Path.Combine(directory, "foundation.db"), Pooling = false }.ToString());
                await db.OpenAsync(token);
                await using var command = db.CreateCommand();
                command.CommandText = birthsOnly ? "SELECT count(*) FROM \"FoundationRootBirths\"" : """
                    SELECT (SELECT count(*) FROM "Instances") + (SELECT count(*) FROM "FoundationRootBirths")
                       + (SELECT count(*) FROM "FoundationRootReceipts") + (SELECT count(*) FROM "FoundationPreparedRootStarts")
                       + (SELECT count(*) FROM "Journal")
                    """;
                return Convert.ToInt64(await command.ExecuteScalarAsync(token));
            }

            async Task<string> VerifyRecoveryAsync(WorkflowExecutable executable, string path,
                Contract.BoundScope bound, Contract.IActorReads reads, string? otherSelection = null)
            {
                // Both labels are fixed test phases. Never record URLs or actor references.
                var phase = otherSelection is null ? "native-recovery" : "flowchart-recovery";
                timing?.Mark($"{phase}/execute");
                expressions.IsAvailable = false;
                using var start = await ExecuteAsync(executable.Identity.ArtifactId, new { });
                Assert.Equal(HttpStatusCode.OK, start.StatusCode);
                var receipt = Assert.IsType<WorkflowExecutionStartDispatchView>(await start.Content.ReadFromJsonAsync<WorkflowExecutionStartDispatchView>(token));
                var actor = new Contract.ActorRef(Assert.IsType<string>(receipt.WorkflowExecutionId));
                var projected = new ProjectedRun(reads, bound, actor, executable.Identity.DefinitionId, Contract.History.Full);
                timing?.Mark($"{phase}/initial-projection");
                await projected.ReadAsync(Contract.ActorStatus.Running, parked: false, token);
                var waitRoute = "/fixture/workflows/" + path;
                timing?.Mark($"{phase}/faulting-post");
                using var first = await http.PostAsync(waitRoute, null, token);
                timing?.Mark($"{phase}/parked-projection");
                var park = await projected.ReadAsync(Contract.ActorStatus.Faulted, parked: true, token);
                timing?.Mark($"{phase}/recovery-status");
                using var forbidden = await RecoveryAsync(HttpMethod.Get, manage: false);
                Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
                using var hidden = await RecoveryAsync(HttpMethod.Get, tenant: "another-tenant");
                Assert.Equal(HttpStatusCode.NotFound, hidden.StatusCode);
                using var parked = await RecoveryAsync(HttpMethod.Get);
                Assert.Equal(HttpStatusCode.OK, parked.StatusCode);
                var status = await parked.Content.ReadFromJsonAsync<JsonElement>(token);
                Assert.True(status.GetProperty("status").GetString() == "Available",
                    $"Recovery status {status}; workflow HTTP {(int)first.StatusCode}: {await first.Content.ReadAsStringAsync(token)}");
                Assert.NotEmpty(status.GetProperty("token").GetString()!);
                var selected = Assert.IsType<string>(park.Selection);
                if (otherSelection is null)
                {
                    timing?.Mark($"{phase}/assignment-fixture");
                    if (reads is Contract.IActorAssignmentCapture { SupportsAssignmentCapture: true })
                        await SeedAssignmentReadFixtureAsync(actor, bound);
                    await VerifyTenantReadIsolationAsync(http, reads, bound, actor, executable.Identity.DefinitionId, token, timing);
                }
                timing?.Mark($"{phase}/park-inspection");
                using var missingGrant = await InspectParkAsync(inspect: false);
                Assert.Equal(HttpStatusCode.NotFound, missingGrant.StatusCode);
                using var foreignEvidence = await InspectParkAsync(tenant: "another-tenant");
                Assert.Equal(HttpStatusCode.NotFound, foreignEvidence.StatusCode);
                using var metadataOnly = await InspectParkAsync();
                Assert.Equal(HttpStatusCode.OK, metadataOnly.StatusCode);
                Assert.Equal("no-store", metadataOnly.Headers.CacheControl?.ToString());
                var evidence = await metadataOnly.Content.ReadFromJsonAsync<JsonElement>(token);
                Assert.Equal(status.GetProperty("parkedAt").GetDateTimeOffset(), evidence.GetProperty("parkedAt").GetDateTimeOffset());
                Assert.Equal("The workflow stopped before its turn committed.", evidence.GetProperty("faultSummary").GetString());
                Assert.False(evidence.TryGetProperty("token", out _));
                foreach (var delivery in evidence.GetProperty("deliveries").EnumerateArray())
                    Assert.False(delivery.TryGetProperty("payload", out _));
                using var sensitiveEvidence = await InspectParkAsync(values: true);
                Assert.Equal(HttpStatusCode.OK, sensitiveEvidence.StatusCode);
                var sensitive = await sensitiveEvidence.Content.ReadFromJsonAsync<JsonElement>(token);
                Assert.Contains("fixture evaluator is unavailable", sensitive.GetProperty("faultSummary").GetString(), StringComparison.OrdinalIgnoreCase);
                using var malformedCursor = await InspectParkAsync(cursor: "invalid");
                Assert.Equal(HttpStatusCode.BadRequest, malformedCursor.StatusCode);
                using var denied = await RecoveryAsync(HttpMethod.Post, selection: selected, subject: "deny-park-recover");
                Assert.Equal(HttpStatusCode.NotFound, denied.StatusCode);
                using var stale = await RecoveryAsync(HttpMethod.Post, selection: otherSelection ?? "stale");
                Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
                Assert.NotNull((await reads.GetAsync(bound, actor, token))?.Park);
                // #6212: a parked run is not cancelled; it is recovered or deleted.
                using var parkedCancel = await CancelAsync(actor.Id, manage: true);
                Assert.Equal(HttpStatusCode.Conflict, parkedCancel.StatusCode);
                Assert.Contains("parked", await parkedCancel.Content.ReadAsStringAsync(token), StringComparison.Ordinal);
                Assert.NotNull((await reads.GetAsync(bound, actor, token))?.Park);

                if (directory is not null && otherSelection is null)
                {
                    timing?.Mark($"{phase}/recover-competing-writer");
                    var pathToFoundation = Path.Combine(directory, "foundation.db");
                    var ingress = await app.Services.GetRequiredService<KernelShellStorage>().OpenOperatorsAsync(
                        (scope, target, kind) => scope.Tenant == bound.Tenant && target == actor && kind == Contract.Kinds.Recover,
                        token);
                    await using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
                        { DataSource = pathToFoundation, Pooling = false }.ToString());
                    await connection.OpenAsync(token);
                    await using var competingWriter = connection.BeginTransaction(deferred: false);
                    var refused = await ingress.SendAsync(bound, new Contract.Target.Ref(actor), "fixture-writer-held", Contract.Kinds.Recover,
                        JsonSerializer.Serialize(new Contract.OperatorCommand(selected, ExpectedTarget: actor)), cancellationToken: token);
                    Assert.Equal(Contract.AdmissionOutcome.Refused, refused.Outcome);
                    Assert.Equal(Contract.RefusalReason.NodeBusy, refused.Reason);
                    Assert.Equal(TimeSpan.FromSeconds(1), refused.RetryAfter);
                }

                timing?.Mark($"{phase}/first-recover");
                using var accepted = await RecoveryAsync(HttpMethod.Post, selection: selected);
                Assert.Equal(HttpStatusCode.Accepted, accepted.StatusCode);
                await projected.ReadAsync(Contract.ActorStatus.Running, parked: false, token);
                using var noPark = await RecoveryAsync(HttpMethod.Get);
                Assert.Equal("NotParked", (await noPark.Content.ReadFromJsonAsync<JsonElement>(token)).GetProperty("status").GetString());
                using var noEvidence = await InspectParkAsync();
                Assert.Equal(HttpStatusCode.NotFound, noEvidence.StatusCode);
                using var retiredSelection = await RecoveryAsync(HttpMethod.Post, selection: selected);
                Assert.Equal(HttpStatusCode.Conflict, retiredSelection.StatusCode);

                timing?.Mark($"{phase}/repark-post");
                using var repark = await http.PostAsync(waitRoute, null, token);
                using var parkedAgain = await RecoveryAsync(HttpMethod.Get);
                Assert.Equal(HttpStatusCode.OK, parkedAgain.StatusCode);
                var newPark = await parkedAgain.Content.ReadFromJsonAsync<JsonElement>(token);
                Assert.Equal("Available", newPark.GetProperty("status").GetString());
                var freshSelection = Assert.IsType<string>(newPark.GetProperty("token").GetString());
                using var previousPark = await RecoveryAsync(HttpMethod.Post, selection: selected);
                Assert.Equal(HttpStatusCode.Conflict, previousPark.StatusCode);
                Assert.NotNull((await reads.GetAsync(bound, actor, token))?.Park);
                expressions.IsAvailable = true;
                timing?.Mark($"{phase}/second-recover");
                using var acceptedAgain = await RecoveryAsync(HttpMethod.Post, selection: freshSelection);
                Assert.Equal(HttpStatusCode.Accepted, acceptedAgain.StatusCode);
                while (await reads.GetAsync(bound, actor, token) is not { Park: null }) await Task.Delay(40, token);

                timing?.Mark($"{phase}/recovered-post");
                using var second = await http.PostAsync(waitRoute, null, token);
                Assert.Equal(HttpStatusCode.OK, second.StatusCode);
                Assert.Equal("recovered", await second.Content.ReadAsStringAsync(token));
                timing?.Mark($"{phase}/terminal-projection");
                var ended = await projected.ReadAsync(Contract.ActorStatus.Finished, parked: false, token);
                var output = await Assert.IsAssignableFrom<Contract.IActorTerminalOutputReads>(reads)
                    .ReadTerminalOutputAsync(bound, actor, Assert.IsType<long>(ended.Header.EndedAt), includeValues: true, cancellationToken: token);
                using var values = JsonDocument.Parse(Assert.IsType<byte[]>(output?.Values));
                Assert.Equal("recovered", values.RootElement.GetProperty("result").GetString());
                return selected;

                async Task<HttpResponseMessage> InspectParkAsync(bool inspect = true, bool values = false, string? tenant = null,
                    string? cursor = null)
                {
                    var url = $"/runtime/workflows/instances/{actor.Id}/park";
                    if (cursor is not null) url += "?cursor=" + Uri.EscapeDataString(cursor);
                    using var request = new HttpRequestMessage(HttpMethod.Get, url);
                    request.Headers.Add("X-Fixture-Subject", "park-reader");
                    request.Headers.Add("X-Fixture-Read", "yes");
                    if (inspect) request.Headers.Add("X-Fixture-Inspect", "yes");
                    if (values) request.Headers.Add("X-Fixture-Inspect-Values", "yes");
                    request.Headers.Add("X-Fixture-Tenant", tenant ?? Scope.Value);
                    return await http.SendAsync(request, token);
                }

                Task<HttpResponseMessage> RecoveryAsync(HttpMethod method, bool manage = true, string? tenant = null, string? selection = null,
                    string subject = "accepted") => RequestRecoveryAsync(actor, method, manage, tenant, selection, subject);
            }

            async Task<HttpResponseMessage> RequestRecoveryAsync(Contract.ActorRef actor, HttpMethod method, bool manage = true,
                string? tenant = null, string? selection = null, string subject = "accepted")
            {
                using var request = new HttpRequestMessage(method, $"/runtime/workflows/instances/{actor.Id}/recovery");
                if (method == HttpMethod.Post) request.Content = JsonContent.Create(new { token = selection });
                request.Headers.Add("X-Fixture-Subject", subject);
                if (manage) request.Headers.Add("X-Fixture-Manage", "yes");
                if (tenant is not null) request.Headers.Add("X-Fixture-Tenant", tenant);
                return await http.SendAsync(request, token);
            }

            async Task<string> StartWaitingAsync()
            {
                using var delayed = await ExecuteAsync(waiting.Identity.ArtifactId, new { });
                Assert.Equal(HttpStatusCode.OK, delayed.StatusCode);
                var receipt = Assert.IsType<WorkflowExecutionStartDispatchView>(await delayed.Content.ReadFromJsonAsync<WorkflowExecutionStartDispatchView>(token));
                Contract.ActorView? actor;
                do
                {
                    await Task.Delay(50, token);
                    actor = await reads.GetAsync(bound, new(Assert.IsType<string>(receipt.WorkflowExecutionId)), token);
                } while (actor is null);
                Assert.Equal(Contract.ActorStatus.Running, actor.Header.Status);
                return receipt.WorkflowExecutionId!;
            }

            async Task VerifyDeletedAsync(string run)
            {
                using var response = await DeleteAsync(run, manage: true);
                Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync(token));
                Assert.Equal(new WorkflowInstanceDeletionView(run), await response.Content.ReadFromJsonAsync<WorkflowInstanceDeletionView>(token));
                Assert.Null(await reads.GetAsync(bound, new(run), token));
            }

            // #6212: Cancel ends a running run as Cancelled through the Terminate operator, and the Runs list filters by it.
            async Task VerifyCancellationAsync(string ended)
            {
                var running = await StartWaitingAsync();
                await VerifyRunActionHintsAsync(running, "accepted", manage: true, expected: true);
                await VerifyRunActionHintsAsync(running, "reader", manage: false, expected: false);
                await VerifyRunActionHintsAsync(running, "deny-cancel", manage: true, expected: false);
                using var forbidden = await CancelAsync(running, manage: false);
                Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
                using var foreign = await CancelAsync(running, manage: true, tenant: "another-tenant");
                Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
                using var aliased = await CancelAsync(running, manage: true, tenant: "default", tenantAlias: "another-tenant");
                Assert.Equal(HttpStatusCode.NotFound, aliased.StatusCode);
                using var missing = await CancelAsync("missing-run", manage: true);
                Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
                // The run's resource policy denies this caller, so the run is not disclosed.
                using var denied = await CancelAsync(running, manage: true, subject: "deny-cancel");
                Assert.Equal(HttpStatusCode.NotFound, denied.StatusCode);
                Assert.Equal(Contract.ActorStatus.Running, (await reads.GetAsync(bound, new(running), token))?.Header.Status);
                await VerifyUnconfirmedCancellationAsync(running);

                // This subject may manage a live run but not a Cancelled one: the policy is asked before the Terminate only.
                using var cancelled = await CancelAsync(running, manage: true, subject: "deny-terminal-purge");
                Assert.True(cancelled.StatusCode == HttpStatusCode.OK, await cancelled.Content.ReadAsStringAsync(token));
                Assert.Equal("no-store", cancelled.Headers.CacheControl?.ToString());
                Assert.Equal(new KernelRunCancellation.CancellationView(running, "Cancelled"),
                    await cancelled.Content.ReadFromJsonAsync<KernelRunCancellation.CancellationView>(token));
                Assert.Equal(Contract.ActorStatus.Cancelled, (await reads.GetAsync(bound, new(running), token))?.Header.Status);
                using var repeated = await CancelAsync(running, manage: true);
                Assert.Equal(HttpStatusCode.OK, repeated.StatusCode);
                using var deniedEnded = await CancelAsync(running, manage: true, subject: "deny-terminal-purge");
                Assert.Equal(HttpStatusCode.NotFound, deniedEnded.StatusCode);

                using var completedRun = await CancelAsync(ended, manage: true);
                Assert.Equal(HttpStatusCode.Conflict, completedRun.StatusCode);
                Assert.Contains("already ended", await completedRun.Content.ReadAsStringAsync(token), StringComparison.Ordinal);
                Assert.Equal(Contract.ActorStatus.Finished, (await reads.GetAsync(bound, new(ended), token))?.Header.Status);

                Assert.Equal(new[] { running }, await ListRunIdsAsync("Cancelled"));
                Assert.DoesNotContain(running, await ListRunIdsAsync("Running"));
                await VerifyDeletedAsync(running);
            }

            async Task VerifyRunActionHintsAsync(string run, string subject, bool manage, bool expected)
            {
                using var details = await ReadAsync($"/runtime/workflows/instances/{run}");
                using var list = await ReadAsync($"/runtime/workflows/instances/page?workflowExecutionId={run}");
                Assert.Equal(expected, details.RootElement.GetProperty("permissions").GetProperty("canManage").GetBoolean());
                Assert.Equal(expected, details.RootElement.GetProperty("instance").GetProperty("canManage").GetBoolean());
                var row = Assert.Single(list.RootElement.GetProperty("items").EnumerateArray());
                Assert.Equal(run, row.GetProperty("workflowExecutionId").GetString());
                Assert.Equal(expected, row.GetProperty("canManage").GetBoolean());

                async Task<JsonDocument> ReadAsync(string path)
                {
                    using var request = new HttpRequestMessage(HttpMethod.Get, path);
                    request.Headers.Add("X-Fixture-Subject", subject);
                    request.Headers.Add("X-Fixture-Tenant", Scope.Value);
                    request.Headers.Add("X-Fixture-Read", "yes");
                    request.Headers.Add("X-Fixture-Inspect", "yes");
                    if (manage) request.Headers.Add("X-Fixture-Manage", "yes");
                    using var response = await http.SendAsync(request, token);
                    var json = await response.Content.ReadAsStringAsync(token);
                    Assert.True(response.IsSuccessStatusCode, $"{path} returned {response.StatusCode}: {json}");
                    return JsonDocument.Parse(json);
                }
            }

            async Task<string[]> ListRunIdsAsync(string status)
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, $"/runtime/workflows/instances/page?status={status}");
                request.Headers.Add("X-Fixture-Subject", "accepted");
                request.Headers.Add("X-Fixture-Tenant", Scope.Value);
                request.Headers.Add("X-Fixture-Inspect", "yes");
                request.Headers.Add("X-Fixture-Read", "yes");
                using var response = await http.SendAsync(request, token);
                Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync(token));
                using var page = JsonDocument.Parse(await response.Content.ReadAsStringAsync(token));
                return [.. page.RootElement.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("workflowExecutionId").GetString()!)];
            }

            // #6752: a Terminate whose outcome is unknown answers 503; a Terminate the foundation refused answers 409.
            async Task VerifyUnconfirmedCancellationAsync(string running)
            {
                terminates.Answer(_ => ValueTask.FromResult(new Contract.Reply(null, null, Error: "timeout")));
                await ExpectAsync(HttpStatusCode.ServiceUnavailable, KernelRunCancellation.UnsettledDetail, requests: 1);

                // Every Terminate meets a selection another operation moved on, so the attempts run out while the run still runs.
                terminates.Answer(_ => ValueTask.FromResult(new Contract.Reply(null, null, Error: "stale selection")));
                await ExpectAsync(HttpStatusCode.ServiceUnavailable, KernelRunCancellation.ChangedDetail, requests: 3);

                // The foundation refuses a request it cannot hold a reply for, before admitting it: a definite refusal.
                terminates.Answer(_ => ValueTask.FromResult(new Contract.Reply(null, null, Error: "operator reply capacity")));
                await ExpectAsync(HttpStatusCode.Conflict, "could not be cancelled yet", requests: 1);

                // The 5 s budget runs on the real clock. Like the rest of the Cancel verification, it runs only in the standard rows.
                timing?.Mark("cancellation/reply-budget");
                terminates.Answer(async cancel => { await Task.Delay(Timeout.Infinite, cancel); throw new UnreachableException(); });
                await ExpectAsync(HttpStatusCode.ServiceUnavailable, KernelRunCancellation.UnsettledDetail, requests: 1);
                terminates.Answer(null);

                async Task ExpectAsync(HttpStatusCode status, string detail, int requests)
                {
                    var before = terminates.Requests;
                    using var response = await CancelAsync(running, manage: true);
                    var body = await response.Content.ReadAsStringAsync(token);
                    Assert.True(response.StatusCode == status, body);
                    Assert.Contains(detail, body, StringComparison.Ordinal);
                    Assert.Equal(requests, terminates.Requests - before);
                    Assert.Equal(Contract.ActorStatus.Running, (await reads.GetAsync(bound, new(running), token))?.Header.Status);
                }
            }

            async Task<HttpResponseMessage> CancelAsync(string run, bool manage, string? tenant = null, string? tenantAlias = null,
                string subject = "accepted")
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, $"/runtime/workflows/instances/{run}/cancel");
                request.Headers.Add("X-Fixture-Subject", subject);
                if (manage) request.Headers.Add("X-Fixture-Manage", "yes");
                if (tenantAlias is not null) request.Headers.Add("X-Fixture-Tenant-Alias", tenantAlias);
                if (tenant is not null) request.Headers.Add("X-Fixture-Tenant", tenant);
                return await http.SendAsync(request, token);
            }

            async Task<HttpResponseMessage> DeleteAsync(string run, bool manage, string? tenant = null, string subject = "accepted",
                string? tenantAlias = null)
            {
                using var request = new HttpRequestMessage(HttpMethod.Delete, $"/runtime/workflows/instances/{run}");
                request.Headers.Add("X-Fixture-Subject", subject);
                if (manage) request.Headers.Add("X-Fixture-Manage", "yes");
                if (tenantAlias is not null) request.Headers.Add("X-Fixture-Tenant-Alias", tenantAlias);
                if (tenant is not null) request.Headers.Add("X-Fixture-Tenant", tenant);
                return await http.SendAsync(request, token);
            }

            async Task<HttpResponseMessage> ExecuteAsync(string artifact, object body, string? tenant = null, string subject = "accepted")
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, $"/runtime/workflows/executables/{artifact}/execute")
                    { Content = JsonContent.Create(body) };
                request.Headers.Add("X-Fixture-Subject", subject);
                if (tenant is not null) request.Headers.Add("X-Fixture-Tenant", tenant);
                return await http.SendAsync(request, token);
            }

            async Task<string> VerifyAsync(HttpResponseMessage response, WorkflowExecutable source, WorkflowExecutableIdentity material, string slot,
                string message, string? seed = null)
            {
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                var receipt = Assert.IsType<WorkflowExecutionStartDispatchView>(await response.Content.ReadFromJsonAsync<WorkflowExecutionStartDispatchView>(token));
                Assert.Equal(nameof(WorkflowExecutionCommandDispatchStatus.Accepted), receipt.CommandDispatchStatus);
                Assert.Equal(material.ArtifactId, receipt.ArtifactId);
                Assert.Equal(material.ArtifactHash, receipt.ArtifactHash);
                Assert.Equal(source.Identity.ArtifactVersion, receipt.ArtifactVersion);
                Assert.Equal("publish-" + source.Identity.DefinitionId, receipt.PublicationId);
                Assert.Equal(WorkflowActivationSlotIdentity.Create(source.Identity.DefinitionId, slot), receipt.SlotId);
                var actor = new Contract.ActorRef(Assert.IsType<string>(receipt.WorkflowExecutionId));
                Contract.ActorView? view;
                do
                {
                    await Task.Delay(50, token);
                    view = await reads.GetAsync(bound, actor, token);
                } while (view is null || view.Header.Status == Contract.ActorStatus.Running);
                Assert.Equal(Contract.ActorStatus.Finished, view.Header.Status);
                var selection = Assert.IsType<KernelExecutableSelection>(KernelExecutableSelection.Read(view.Header.Type, view.Header.TypeData));
                Assert.Equal(source.Identity.DefinitionId, selection.Definition);
                Assert.Equal(material, selection.Executable);
                var run = Kernel.WorkflowActor.WorkflowActor.DescribeRun(view.Header);
                Assert.Equal("accepted", run?.PublishedStart?.SubjectId);
                Assert.Equal(receipt.SourceReferenceId, run?.PublishedStart?.SourceReferenceId);
                var output = await Assert.IsAssignableFrom<Contract.IActorTerminalOutputReads>(reads).ReadTerminalOutputAsync(bound, actor,
                    view.Header.EndedAt!.Value, includeValues: true, cancellationToken: token);
                using var document = JsonDocument.Parse(output!.Values!);
                Assert.Equal(message, document.RootElement.GetProperty("message").GetString());
                if (seed is not null) Assert.Equal(seed, document.RootElement.GetProperty("seed").GetString());
                return actor.Id;
            }

            async Task VerifyHeldEphemeralTestsAsync(bool recordCompletion)
            {
                var immediate = HeldExecutable("held-immediate", HeldResponse());
                var blocked = HeldExecutable("held-blocked", Node("script", Types.RunJavaScript, [Literal("Script", "return 1;", "String")]), HeldResponse());
                var replyFirst = HeldExecutable("held-reply-first", HeldResponse(),
                    Node("wait", Types.Delay, [Literal("Duration", "00:00:01", "TimeSpan")]),
                    Node("script", Types.RunJavaScript, [Literal("Script", BlockingScript.AfterReplySource, "String")]));
                await materials.SaveAsync(immediate, token);
                if (!recordCompletion)
                {
                    await materials.SaveAsync(blocked, token);
                    await materials.SaveAsync(replyFirst, token);
                }
                await using var authoring = await scopes.CreateAsyncScopeAsync(Scope);
                var services = authoring.ServiceProvider;
                var dispatcher = services.GetRequiredService<IWorkflowDirectTestRunDispatcher>();
                var production = app.Services.GetRequiredService<KernelRuns>();
                var scopeStore = services.GetRequiredService<IWorkflowTestScopeStore>();
                var durableBefore = await DurableRowCountAsync();
                var prepared = await PrepareAsync(immediate);
                var lostAcknowledgments = 0;
                scopeAdmission.BeganHeld = async (scope, attempt, cancellation) =>
                {
                    Assert.Equal(prepared.Test, scope);
                    var committed = await scopeStore.FindAsync(scope.ScopeId, cancellation);
                    Assert.Equal(WorkflowTestRunInlineState.Pending, committed?.InlineStart);
                    Assert.Equal(attempt, committed?.HeldInlineAttempt);
                    lostAcknowledgments++;
                    throw new TimeoutException("The physical reservation committed and its acknowledgment was lost.");
                };
                try
                {
                    var lost = await DispatchAsync(prepared.Request, TimeSpan.FromSeconds(5));
                    Assert.Equal(1, lostAcknowledgments);
                    Assert.True(lost.CommandDispatch.Status == WorkflowExecutionCommandDispatchStatus.Deferred, lost.CommandDispatch.Reason);
                    Assert.False(lost.CommandDispatch.IsShed);
                    Assert.Null(lost.TestRunHeldReply);
                    var restored = await scopeStore.FindAsync(prepared.Test.ScopeId, token);
                    Assert.Null(restored?.HeldInlineAttempt);
                    Assert.Null(restored?.InlineStart);
                    Assert.Equal(durableBefore, await DurableRowCountAsync());
                }
                finally { scopeAdmission.BeganHeld = null; }

                var unqueued = await DispatchAsync(prepared.Request, TimeSpan.Zero);
                Assert.Equal(408, unqueued.TestRunHeldReply?.Payload.GetProperty("StatusCode").GetInt32());
                var cleared = await scopeStore.FindAsync(prepared.Test.ScopeId, token);
                Assert.Null(cleared?.HeldInlineAttempt);
                Assert.Null(cleared?.InlineStart);
                Assert.Equal(durableBefore, await DurableRowCountAsync());

                if (!recordCompletion)
                {
                    var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    scopeAdmission.Settling = (_, state, deadline) =>
                    {
                        Assert.Equal(WorkflowTestRunInlineState.CompletedWithoutRecord, state);
                        entered.TrySetResult();
                        return release.Task.WaitAsync(deadline);
                    };
                    var waiting = StartPreparedAsync(prepared, TimeSpan.FromSeconds(5));
                    try
                    {
                        await entered.Task.WaitAsync(TimeSpan.FromSeconds(4), token);
                        Assert.Equal(WorkflowTestRunInlineState.Pending, (await scopeStore.FindAsync(prepared.Test.ScopeId, token))?.InlineStart);
                        Assert.False(waiting.IsCompleted);
                    }
                    finally
                    {
                        scopeAdmission.Settling = null;
                        release.TrySetResult();
                    }
                    await CheckImmediateAsync(await waiting);
                    scopeAdmission.Settling = (_, _, _) => Task.FromException(new TimeoutException("Scope settlement is unavailable."));
                    try
                    {
                        var uncertain = await StartAsync(immediate, TimeSpan.FromSeconds(5));
                        Assert.Equal(WorkflowExecutionCommandDispatchStatus.Deferred, uncertain.Dispatch.CommandDispatch.Status);
                        Assert.False(uncertain.Dispatch.TestRunCompletedWithoutRecord);
                        Assert.Null(uncertain.Dispatch.TestRunHeldReply);
                        Assert.Equal(WorkflowTestRunInlineState.Pending, (await scopeStore.FindAsync(uncertain.Test.ScopeId, token))?.InlineStart);
                    }
                    finally { scopeAdmission.Settling = null; }
                }
                else await CheckImmediateAsync(await StartPreparedAsync(prepared, TimeSpan.FromSeconds(5)));

                if (recordCompletion)
                {
                    pinBoundary.BeforeTestAdmission = (_, _) => ValueTask.FromException(new InvalidDataException("Refuse this exact fixture root pin."));
                    try
                    {
                        var elapsed = System.Diagnostics.Stopwatch.StartNew();
                        var refused = await StartAsync(immediate, TimeSpan.FromSeconds(10));
                        Assert.True(elapsed.Elapsed < TimeSpan.FromSeconds(5));
                        Assert.Equal(WorkflowExecutionCommandDispatchStatus.Rejected, refused.Dispatch.CommandDispatch.Status);
                        Assert.Null(refused.Dispatch.TestRunHeldReply);
                        Assert.Equal(WorkflowTestRunInlineState.Refused, (await scopeStore.FindAsync(refused.Test.ScopeId, token))?.InlineStart);
                    }
                    finally { pinBoundary.BeforeTestAdmission = null; }
                    return;
                }

                var beginning = StartAsync(blocked, TimeSpan.FromSeconds(2));
                try
                {
                    await scripts.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5), token);
                    var timedOut = await beginning;
                    Assert.Equal(408, timedOut.Dispatch.TestRunHeldReply?.Payload.GetProperty("StatusCode").GetInt32());
                    Assert.False(timedOut.Dispatch.TestRunHeldReply?.OwnerAccepted);
                    var during = await scopeStore.FindAsync(timedOut.Test.ScopeId, token);
                    Assert.Equal(WorkflowTestRunInlineState.Pending, during?.InlineStart);
                }
                finally { scripts.Released.TrySetResult(); }
                var finished = await beginning;
                await RequireNoRecordAsync(finished.Test, finished.Source);
                Assert.Equal(1, scripts.Calls);
                Assert.Equal(durableBefore, await DurableRowCountAsync());

                var answering = StartAsync(replyFirst, TimeSpan.FromSeconds(8));
                try
                {
                    await scripts.AfterReply.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5), token);
                    var live = await answering.WaitAsync(TimeSpan.FromSeconds(5), token);
                    var reply = Assert.IsType<WorkflowTestRunHeldReply>(live.Dispatch.TestRunHeldReply);
                    Assert.Equal(201, reply.Payload.GetProperty("StatusCode").GetInt32());
                    Assert.Equal("held-ephemeral-owner", reply.Payload.GetProperty("Body").GetString());
                    Assert.True(reply.OwnerAccepted);
                    Assert.False(reply.Payload.GetProperty("Headers").TryGetProperty("x-elsa-workflow-instance-id", out _));
                    Assert.False(live.Dispatch.TestRunCompletedWithoutRecord);
                    Assert.Equal(WorkflowExecutionCommandDispatchStatus.Deferred, live.Dispatch.CommandDispatch.Status);
                    Assert.Equal(WorkflowTestRunInlineState.Pending, (await scopeStore.FindAsync(live.Test.ScopeId, token))?.InlineStart);
                }
                finally { scripts.AfterReply.Released.TrySetResult(); }
                var answered = await answering;
                await RequireNoRecordAsync(answered.Test, answered.Source);
                Assert.Equal(2, scripts.Calls);
                Assert.Equal(durableBefore, await DurableRowCountAsync());

                var (fenced, _, _) = await PrepareAsync(immediate);
                var attempts = services.GetRequiredService<IWorkflowTestScopeAdmissionStore>();
                var previous = Guid.NewGuid();
                var current = Guid.NewGuid();
                Assert.True(await attempts.BeginHeldInlineStartAsync(fenced, previous, () => DateTimeOffset.UtcNow, token));
                Assert.True(await attempts.SettleHeldInlineStartAsync(fenced, previous, null, token));
                Assert.True(await attempts.BeginHeldInlineStartAsync(fenced, current, () => DateTimeOffset.UtcNow, token));
                Assert.False(await attempts.SettleHeldInlineStartAsync(fenced, previous, null, token));
                Assert.False(await attempts.SettleHeldInlineStartAsync(fenced, previous, WorkflowTestRunInlineState.CompletedWithoutRecord, token));
                Assert.Equal(current, (await scopeStore.FindAsync(fenced.ScopeId, token))?.HeldInlineAttempt);
                Assert.True(await attempts.SettleHeldInlineStartAsync(fenced, current, null, token));

                async Task CheckImmediateAsync((WorkflowTestScope Test, WorkflowExecutableSourceReference Source, WorkflowExecutionStartDispatchResult Dispatch) first)
                {
                    var reply = Assert.IsType<WorkflowTestRunHeldReply>(first.Dispatch.TestRunHeldReply);
                    Assert.Equal(201, reply.Payload.GetProperty("StatusCode").GetInt32());
                    Assert.Equal("held-ephemeral-owner", reply.Payload.GetProperty("Body").GetString());
                    Assert.True(reply.OwnerAccepted);
                    if (recordCompletion)
                    {
                        Assert.False(first.Dispatch.TestRunCompletedWithoutRecord);
                        Assert.Equal(first.Dispatch.WorkflowExecutionId, reply.Payload.GetProperty("Headers").GetProperty("x-elsa-workflow-instance-id").GetString());
                        Assert.True((await production.GetAsync(new(first.Dispatch.WorkflowExecutionId), token)).Missing);
                        Assert.False(await KernelRuntimeFixture.HasClassicExecutionAsync(services, first.Dispatch.WorkflowExecutionId, token));
                        return;
                    }

                    Assert.True(first.Dispatch.TestRunCompletedWithoutRecord);
                    Assert.False(reply.Payload.GetProperty("Headers").TryGetProperty("x-elsa-workflow-instance-id", out _));
                    await RequireNoRecordAsync(first.Test, first.Source);
                    Assert.Equal(durableBefore, await DurableRowCountAsync());
                }

                async Task<(WorkflowTestScope Test, WorkflowExecutableSourceReference Source, WorkflowExecutionStartDispatchResult Dispatch)>
                    StartAsync(WorkflowExecutable executable, TimeSpan budget) => await StartPreparedAsync(await PrepareAsync(executable), budget);

                async Task<(WorkflowTestScope Test, WorkflowExecutableSourceReference Source, WorkflowExecutionStartDispatchResult Dispatch)>
                    StartPreparedAsync((WorkflowTestScope Test, WorkflowExecutableSourceReference Source, WorkflowExecutionStartDispatchRequest Request) ready,
                        TimeSpan budget)
                {
                    var elapsed = System.Diagnostics.Stopwatch.StartNew();
                    while (true)
                    {
                        var result = await DispatchAsync(ready.Request, budget);
                        if (!result.CommandDispatch.IsShed || elapsed.Elapsed >= TimeSpan.FromSeconds(8)) return (ready.Test, ready.Source, result);
                        await Task.Delay(100, token);
                    }
                }

                async Task<WorkflowExecutionStartDispatchResult> DispatchAsync(WorkflowExecutionStartDispatchRequest request, TimeSpan budget) =>
                    await dispatcher.DispatchAsync(request, WorkflowExecutableReferenceScope.TestRun, new()
                    {
                        TestRunReplyBudget = new(System.Diagnostics.Stopwatch.GetTimestamp(), budget)
                    }, token);

                Task<(WorkflowTestScope Test, WorkflowExecutableSourceReference Source, WorkflowExecutionStartDispatchRequest Request)>
                    PrepareAsync(WorkflowExecutable executable) => PrepareEphemeralTestAsync(services, executable, httpStimulus: JsonSerializer.SerializeToElement(new
                    {
                        Path = "/held/entry", Method = "POST", Body = (string?)null,
                        Headers = new Dictionary<string, string[]>(), Query = new Dictionary<string, string[]>(), RouteData = new Dictionary<string, string>()
                    }, Elsa.Serialization.Core.JsonBaseline.Options)); // The wire form the HTTP Test Run middleware writes (spec 1207).

                async Task RequireNoRecordAsync(WorkflowTestScope test, WorkflowExecutableSourceReference source)
                {
                    await using var recovered = await scopes.CreateAsyncScopeAsync(Scope);
                    var recovery = recovered.ServiceProvider;
                    var store = recovery.GetRequiredService<IWorkflowTestScopeStore>();
                    WorkflowTestScopeRecord? stored;
                    do
                    {
                        stored = await store.FindAsync(test.ScopeId, token);
                        if (stored?.InlineStart == WorkflowTestRunInlineState.CompletedWithoutRecord) break;
                        await Task.Delay(40, token);
                    } while (true);
                    Assert.Null(stored.IsolatedActor);
                    Assert.Equal(WorkflowDirectTestRunObservation.CompletedWithoutRecord, await recovery
                        .GetRequiredService<IWorkflowDirectTestRunDispatcher>().ObserveAsync(stored, source, token));
                }
            }

            async Task VerifyAttachedTestsAsync()
            {
                const string logicalDefinition = "test-child-published-alias";
                var original = WithInputContract(ExecutableOf("test-child-original", "test-child-canonical", Sequence("root",
                    SetOutput("answer", "selection", Request("value", "message")))),
                    new WorkflowExecutableInputContract(WorkflowExecutableInputContract.CurrentVersion,
                        [new("message", new TypeReference("String"), isRequired: false, JsonSerializer.SerializeToElement("original-default"))]));
                var replacement = WithInputContract(ExecutableOf("test-child-replacement", original.Identity.DefinitionId, Sequence("root",
                    SetOutput("answer", "selection", Literal("value", "replacement")))));
                var longChild = WithInputContract(ExecutableOf("test-child-waiting", "test-child-waiting-definition", Sequence("root",
                    Node("wait", Types.Delay, [Literal("Duration", "00:00:45", "TimeSpan")]))));
                var immediate = AttachedParent("attach-immediate", original, logicalDefinition);
                var delayed = AttachedParent("attach-after-republish", original, logicalDefinition, waitFirst: true);
                var terminating = AttachedParent("attach-stop", longChild);
                var detached = AttachedParent("attach-refuse-detached", original, logicalDefinition, detached: true);
                var invalidInputs = AttachedParent("attach-refuse-input", original, logicalDefinition, dynamicInputs: true);
                foreach (var artifact in new[] { original, replacement, longChild, immediate, delayed, terminating, detached, invalidInputs })
                    await materials.SaveAsync(artifact, token);
                await PublishAsync(PublishedAs(original, logicalDefinition, "1"), "default");
                await PublishAsync(longChild, "default");

                var isolated = app.Services.GetRequiredService<KernelTestRuns>().Reads;
                var production = app.Services.GetRequiredService<KernelRuns>();
                await using var authoring = await scopes.CreateAsyncScopeAsync(Scope);
                var services = authoring.ServiceProvider;
                var scopeStore = services.GetRequiredService<IWorkflowTestScopeStore>();
                var pins = services.GetRequiredService<IRuntimeKernelExecutablePinStore>();

                var (first, firstActor) = await StartAsync(immediate);
                var firstChild = await FindChildAsync(first, firstActor, original, logicalDefinition);
                await ExpectOriginalCompletionAsync(firstActor, firstChild);

                var (held, heldActor) = await StartAsync(delayed);
                var waitControl = services.GetRequiredService<IWorkflowTestRunWaitControl>();
                WorkflowTestRunActiveWait? wait;
                while ((wait = (await waitControl.ReadAsync(held, heldActor.Id, token)).SingleOrDefault()) is null)
                    await Task.Delay(35, token);
                await PublishAsync(PublishedAs(replacement, logicalDefinition, "2"), "default", expectedRevision: 1);
                var digest = TestRunDeliveryReceipt.Digest(null);
                var delivery = new TestRunDeliveryReceipt(held.ScopeId, Guid.NewGuid().ToString("D"), wait.WaitId, digest, digest);
                Assert.Equal("Delivered", await waitControl.DeliverAsync(held, heldActor.Id, delivery, null, token));
                var republishedChild = await FindChildAsync(held, heldActor, original, logicalDefinition);
                await ExpectOriginalCompletionAsync(heldActor, republishedChild);

                var (stopped, stoppedActor) = await StartAsync(terminating);
                var runningChild = await FindChildAsync(stopped, stoppedActor, longChild);
                Assert.Equal(Contract.ActorStatus.Running, (await isolated.GetAsync(runningChild, token)).Run?.View.Header.Status);
                await scopeStore.CloseAsync(new(stopped.ScopeId, WorkflowTestScopeCloseReason.ExplicitTeardown, DateTimeOffset.UtcNow), token);
                await services.GetRequiredService<IWorkflowDirectTestRunDispatcher>().RequestStopAsync(stopped, stoppedActor.Id, token);
                while ((await isolated.GetAsync(runningChild, token)).Run?.View.Header.Status == Contract.ActorStatus.Running)
                    await Task.Delay(35, token);
                Assert.Equal(Contract.ActorStatus.Cancelled, (await isolated.GetAsync(runningChild, token)).Run?.View.Header.Status);
                Assert.Equal(stoppedActor.Id, (await scopeStore.FindAsync(stopped.ScopeId, token))?.IsolatedActor?.ActorReference);

                var (refused, _, refusal) = await SubmitEphemeralTestAsync(services, detached);
                Assert.Equal(WorkflowExecutionCommandDispatchStatus.Rejected, refusal.CommandDispatch.Status);
                Assert.Contains("Wait for completion", refusal.CommandDispatch.Reason);
                Assert.Null((await scopeStore.FindAsync(refused.ScopeId, token))?.IsolatedActor);

                var birthsBeforeInvalid = await DurableRowCountAsync(birthsOnly: true);
                var (_, _, invalid) = await SubmitEphemeralTestAsync(services, invalidInputs,
                    new Dictionary<string, object?> { ["childInputs"] = new Dictionary<string, int> { ["message"] = 42 } });
                Assert.Equal(WorkflowExecutionCommandDispatchStatus.AcceptedButFaulted, invalid.CommandDispatch.Status);
                var invalidRoot = new Contract.ActorRef(Assert.IsType<string>(invalid.WorkflowExecutionId));
                Assert.Equal("dispatch.test.invalid-input", (await isolated.GetAsync(invalidRoot, token)).Run?.Run.SubStatus);
                Assert.Equal(birthsBeforeInvalid + 1, await DurableRowCountAsync(birthsOnly: true));

                var provider = app.Services.GetRequiredService<KernelShellStorage>();
                var retirement = new KernelDirectTestRunRetirement(isolated.Tenant, await shell.ReadAsync(token), provider.OpenOperatorsAsync,
                    new FakeTimeProvider(DateTimeOffset.UtcNow.AddMinutes(31)), app.Services.GetRequiredService<ILogger<KernelDirectTestRunRetirement>>());
                while (!(await isolated.GetAsync(runningChild, token)).Missing)
                {
                    await retirement.SweepPageAsync(null, token);
                    await Task.Delay(80, token);
                }
                while ((await pins.ListPinnedExecutableArtifactIdsAsync(token)).Contains(longChild.Identity.ArtifactId))
                    await Task.Delay(80, token);

                async Task<(WorkflowTestScope Scope, Contract.ActorRef Root)> StartAsync(WorkflowExecutable executable)
                {
                    var (test, _, started) = await SubmitReadyEphemeralTestAsync(services, executable);
                    Assert.True(started.CommandDispatch.Status == WorkflowExecutionCommandDispatchStatus.Accepted, started.CommandDispatch.Reason);
                    Assert.False(started.TestRunCompletedWithoutRecord);
                    var actor = new Contract.ActorRef(Assert.IsType<string>(started.WorkflowExecutionId));
                    Assert.Equal(actor.Id, (await scopeStore.FindAsync(test.ScopeId, token))?.IsolatedActor?.ActorReference);
                    Assert.True((await production.GetAsync(actor, token)).Missing);
                    return (test, actor);
                }

                async Task<Contract.ActorRef> FindChildAsync(WorkflowTestScope test, Contract.ActorRef parent, WorkflowExecutable selected,
                    string? logicalDefinition = null)
                {
                    while (true)
                    {
                        var through = Assert.IsType<string>(await pins.ReadOpenTailAsync(Scope, token));
                        var page = await pins.ListOpenAsync(Scope, null, through, 32, token);
                        var found = new List<Contract.ActorRef>();
                        foreach (var pin in page.Items.Where(pin => pin.IsolatedTenant == isolated.Tenant.Tenant && pin.Executable == selected.Identity))
                        {
                            var actor = new Contract.ActorRef(pin.ActorReference);
                            if ((await isolated.GetAsync(actor, token)).Run is not { } run || run.View.Header.Parent != parent) continue;
                            Assert.Equal(test.ScopeId, run.Run.TestStart?.ScopeId);
                            Assert.Equal(parent.Id, run.Run.TestStart?.RootActor);
                            Assert.Equal(logicalDefinition ?? selected.Identity.DefinitionId, run.Run.Definition);
                            Assert.True((await production.GetAsync(actor, token)).Missing);
                            Assert.False(await KernelRuntimeFixture.HasClassicExecutionAsync(services, actor.Id, token));
                            found.Add(actor);
                        }
                        if (found.Count != 0) return Assert.Single(found);
                        await Task.Delay(35, token);
                    }
                }

                async Task ExpectOriginalCompletionAsync(Contract.ActorRef parent, Contract.ActorRef child)
                {
                    while ((await isolated.GetAsync(parent, token)).Run?.View.Header.Status == Contract.ActorStatus.Running)
                        await Task.Delay(35, token);
                    Assert.Equal(Contract.ActorStatus.Finished, (await isolated.GetAsync(parent, token)).Run?.View.Header.Status);
                    var ended = Assert.IsType<long>((await isolated.GetAsync(child, token)).Run?.View.Header.EndedAt);
                    var output = await isolated.ReadTerminalOutputAsync(child, ended, includeValues: true, token);
                    using var values = JsonDocument.Parse(Assert.IsType<byte[]>(output?.Values));
                    Assert.Equal("original-default", values.RootElement.GetProperty("selection").GetString());
                    using var sameTenant = await ReadChildAsync(child, Scope.Value);
                    Assert.Equal(HttpStatusCode.OK, sameTenant.StatusCode);
                    using var otherTenant = await ReadChildAsync(child, "other-tenant");
                    Assert.Equal(HttpStatusCode.NotFound, otherTenant.StatusCode);
                }

                async Task<HttpResponseMessage> ReadChildAsync(Contract.ActorRef child, string tenant)
                {
                    using var request = new HttpRequestMessage(HttpMethod.Get, $"/runtime/workflows/instances/{child.Id}");
                    request.Headers.Add("X-Fixture-Subject", "accepted");
                    request.Headers.Add("X-Fixture-Tenant", tenant);
                    request.Headers.Add("X-Fixture-Read", "yes");
                    request.Headers.Add("X-Fixture-Inspect", "yes");
                    return await http.SendAsync(request, token);
                }
            }

            async Task VerifyEphemeralMappingRefusalAsync(WorkflowExecutable executable)
            {
                var before = await DurableRowCountAsync();
                string scopeId;
                await using (var authoring = await scopes.CreateAsyncScopeAsync(Scope))
                {
                    var (test, source, receipt) = await SubmitEphemeralTestAsync(authoring.ServiceProvider, executable);
                    scopeId = test.ScopeId;
                    Assert.Equal(WorkflowExecutionCommandDispatchStatus.Rejected, receipt.CommandDispatch.Status);
                    Assert.Contains("Acme.NotInstalled", receipt.CommandDispatch.Reason);
                    Assert.Equal(source.SourceReferenceId, receipt.PinnedSource?.SourceReferenceId);

                    // Publishing closes the scope for a rejected dispatch. Do not carry its presentation into the new scope.
                    var store = authoring.ServiceProvider.GetRequiredService<IWorkflowTestScopeStore>();
                    var now = DateTimeOffset.UtcNow;
                    await store.CloseAsync(new(scopeId, WorkflowTestScopeCloseReason.ExplicitTeardown, now), token);
                    await store.CompleteAsync(scopeId, now, token);
                }

                await using var recovered = await scopes.CreateAsyncScopeAsync(Scope);
                var services = recovered.ServiceProvider;
                var durable = Assert.IsType<WorkflowTestScopeRecord>(await services.GetRequiredService<IWorkflowTestScopeStore>()
                    .FindAsync(scopeId, token));
                var persistedSource = Assert.IsType<WorkflowExecutableSourceReference>(await services
                    .GetRequiredService<IWorkflowExecutableSourceReferenceStore>().FindAsync(scopeId, token));
                Assert.Equal(WorkflowTestScopeState.Closed, durable.State);
                Assert.Null(durable.IsolatedActor);
                Assert.Equal(WorkflowTestRunInlineState.Refused, durable.InlineStart);
                Assert.Equal(WorkflowDirectTestRunObservation.Refused, await services.GetRequiredService<IWorkflowDirectTestRunDispatcher>()
                    .ObserveAsync(durable, persistedSource, token));
                Assert.Equal(before, await DurableRowCountAsync());
            }

            async Task VerifyEphemeralTestAsync(WorkflowExecutable executable, bool expectActor)
            {
                var isolated = app.Services.GetRequiredService<KernelTestRuns>().Reads;
                var production = app.Services.GetRequiredService<KernelRuns>();
                var before = await DurableRowCountAsync();
                await using var authoring = await scopes.CreateAsyncScopeAsync(Scope);
                var author = authoring.ServiceProvider;
                var scopeStore = author.GetRequiredService<IWorkflowTestScopeStore>();
                var (test, source, receipt) = await SubmitReadyEphemeralTestAsync(author, executable);
                Assert.True(receipt.CommandDispatch.Status == WorkflowExecutionCommandDispatchStatus.Accepted, receipt.CommandDispatch.Reason);
                Assert.Equal(source.SourceReferenceId, receipt.PinnedSource?.SourceReferenceId);
                var durable = Assert.IsType<WorkflowTestScopeRecord>(await scopeStore.FindAsync(test.ScopeId, token));
                if (!expectActor)
                {
                    Assert.True(receipt.TestRunCompletedWithoutRecord);
                    Assert.Null(durable.IsolatedActor);
                    Assert.Equal(WorkflowTestRunInlineState.CompletedWithoutRecord, durable.InlineStart);
                    Assert.Equal(before, await DurableRowCountAsync());
                    await using var recovered = await scopes.CreateAsyncScopeAsync(Scope);
                    var recoveredScope = await recovered.ServiceProvider.GetRequiredService<IWorkflowTestScopeStore>().FindAsync(test.ScopeId, token);
                    Assert.Equal(WorkflowDirectTestRunObservation.CompletedWithoutRecord,
                        await recovered.ServiceProvider.GetRequiredService<IWorkflowDirectTestRunDispatcher>()
                            .ObserveAsync(recoveredScope!, source, token));
                    return;
                }

                Assert.False(receipt.TestRunCompletedWithoutRecord);
                var actor = new Contract.ActorRef(receipt.WorkflowExecutionId);
                Assert.Equal(actor.Id, durable.IsolatedActor?.ActorReference);
                Assert.True((await production.GetAsync(actor, token)).Missing);
                Assert.False(await KernelRuntimeFixture.HasClassicExecutionAsync(author, actor.Id, token));
                var read = (await isolated.GetAsync(actor, token)).Run;
                Assert.NotNull(read);
                Assert.Equal(test.ScopeId, read.Value.Run.TestStart?.ScopeId);
                Assert.True(read.Value.Run.Ephemeral);
            }

            async Task VerifyEphemeralCancellationBeforeOfferAsync(WorkflowExecutable executable)
            {
                var before = await DurableRowCountAsync();
                WorkflowTestScope test;
                await using (var authoring = await scopes.CreateAsyncScopeAsync(Scope))
                {
                    var services = authoring.ServiceProvider;
                    (test, _, var request) = await PrepareEphemeralTestAsync(services, executable);
                    using var caller = CancellationTokenSource.CreateLinkedTokenSource(token);
                    scopeAdmission.Began = scope =>
                    {
                        Assert.Equal(test.ScopeId, scope.ScopeId);
                        caller.Cancel();
                    };
                    try
                    {
                        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => services.GetRequiredService<IWorkflowDirectTestRunDispatcher>()
                            .DispatchAsync(request, WorkflowExecutableReferenceScope.TestRun, cancellationToken: caller.Token).AsTask());
                        Assert.True(caller.IsCancellationRequested);
                    }
                    finally { scopeAdmission.Began = null; }
                }

                await using var recovered = await scopes.CreateAsyncScopeAsync(Scope);
                var recovery = recovered.ServiceProvider;
                var store = recovery.GetRequiredService<IWorkflowTestScopeStore>();
                var now = DateTimeOffset.UtcNow;
                await store.CloseAsync(new(test.ScopeId, WorkflowTestScopeCloseReason.ExplicitTeardown, now), token);
                await store.CompleteAsync(test.ScopeId, now, token);
                var durable = Assert.IsType<WorkflowTestScopeRecord>(await store.FindAsync(test.ScopeId, token));
                var source = Assert.IsType<WorkflowExecutableSourceReference>(await recovery
                    .GetRequiredService<IWorkflowExecutableSourceReferenceStore>().FindAsync(test.ScopeId, token));
                Assert.Equal(WorkflowTestScopeState.Closed, durable.State);
                Assert.Equal(WorkflowTestRunInlineState.Unavailable, durable.InlineStart);
                Assert.Null(durable.IsolatedActor);
                Assert.Equal(WorkflowDirectTestRunObservation.Unavailable, await recovery.GetRequiredService<IWorkflowDirectTestRunDispatcher>()
                    .ObserveAsync(durable, source, token));
                Assert.Equal(0, scripts.Calls);
                Assert.Equal(before, await DurableRowCountAsync());
            }

            async Task VerifyEphemeralCancellationAsync(WorkflowExecutable executable)
            {
                var before = await DurableRowCountAsync();
                WorkflowExecutionStartDispatchRequest request;
                WorkflowTestScope test;
                try
                {
                    await using (var authoring = await scopes.CreateAsyncScopeAsync(Scope))
                    {
                        var services = authoring.ServiceProvider;
                        (test, _, request) = await PrepareEphemeralTestAsync(services, executable);
                        using var caller = CancellationTokenSource.CreateLinkedTokenSource(token);
                        var start = services.GetRequiredService<IWorkflowDirectTestRunDispatcher>()
                            .DispatchAsync(request, WorkflowExecutableReferenceScope.TestRun, cancellationToken: caller.Token).AsTask();
                        await scripts.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5), token);
                        Assert.False(start.IsCompleted);
                        caller.Cancel();
                        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => start);
                    }

                    await using var cleanup = await scopes.CreateAsyncScopeAsync(Scope);
                    var durable = cleanup.ServiceProvider.GetRequiredService<IWorkflowTestScopeStore>();
                    var duplicate = await cleanup.ServiceProvider.GetRequiredService<IWorkflowDirectTestRunDispatcher>()
                        .DispatchAsync(request, WorkflowExecutableReferenceScope.TestRun, cancellationToken: token);
                    Assert.Equal(WorkflowExecutionCommandDispatchStatus.Deferred, duplicate.CommandDispatch.Status);
                    Assert.Equal("InlineStartOutcomeUnknown", duplicate.CommandDispatch.Reason);
                    Assert.Equal(WorkflowTestRunInlineState.Pending, (await durable.FindAsync(test.ScopeId, token))?.InlineStart);

                    // The Publishing error path may close a cancelled request's scope before the owner finishes it.
                    var now = DateTimeOffset.UtcNow;
                    await durable.CloseAsync(new(test.ScopeId, WorkflowTestScopeCloseReason.ExplicitTeardown, now), token);
                    await durable.CompleteAsync(test.ScopeId, now, token);
                }
                finally { scripts.Released.TrySetResult(); }

                await using var recovered = await scopes.CreateAsyncScopeAsync(Scope);
                var recoveredServices = recovered.ServiceProvider;
                var scopeStore = recoveredServices.GetRequiredService<IWorkflowTestScopeStore>();
                using var settle = CancellationTokenSource.CreateLinkedTokenSource(token);
                settle.CancelAfter(TimeSpan.FromSeconds(8));
                WorkflowTestScopeRecord restored;
                do
                {
                    restored = Assert.IsType<WorkflowTestScopeRecord>(await scopeStore.FindAsync(test.ScopeId, settle.Token));
                    if (restored.InlineStart == WorkflowTestRunInlineState.CompletedWithoutRecord) break;
                    await Task.Delay(40, settle.Token);
                } while (true);
                Assert.Equal(WorkflowTestScopeState.Closed, restored.State);
                Assert.Null(restored.IsolatedActor);
                var source = Assert.IsType<WorkflowExecutableSourceReference>(await recoveredServices
                    .GetRequiredService<IWorkflowExecutableSourceReferenceStore>().FindAsync(test.ScopeId, token));
                Assert.Equal(WorkflowDirectTestRunObservation.CompletedWithoutRecord, await recoveredServices
                    .GetRequiredService<IWorkflowDirectTestRunDispatcher>().ObserveAsync(restored, source, token));
                Assert.Equal(1, scripts.Calls);
                Assert.Equal(before, await DurableRowCountAsync());
            }

            async Task VerifyInterruptedStopRejoinsSettlementsAsync(WorkflowExecutable executable)
            {
                var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                Task<WorkflowExecutionStartDispatchResult> started;
                Task rejoined;
                await using var authoring = await scopes.CreateAsyncScopeAsync(Scope);
                var services = authoring.ServiceProvider;
                var (test, _, request) = await PrepareEphemeralTestAsync(services, executable);
                scopeAdmission.Settling = (scope, outcome, budget) =>
                {
                    Assert.Equal(test.ScopeId, scope.ScopeId);
                    Assert.Equal(WorkflowTestRunInlineState.CompletedWithoutRecord, outcome);
                    entered.TrySetResult();
                    return release.Task.WaitAsync(budget);
                };
                try
                {
                    started = services.GetRequiredService<IWorkflowDirectTestRunDispatcher>()
                        .DispatchAsync(request, WorkflowExecutableReferenceScope.TestRun, cancellationToken: token).AsTask();
                    await entered.Task.WaitAsync(TimeSpan.FromSeconds(5), token);
                    using var interrupted = new CancellationTokenSource(TimeSpan.FromSeconds(1));
                    await Assert.ThrowsAnyAsync<OperationCanceledException>(() => shell.StopAsync(interrupted.Token));
                    rejoined = shell.StopAsync(token);
                    await Assert.ThrowsAsync<TimeoutException>(() => rejoined.WaitAsync(TimeSpan.FromMilliseconds(100), token));
                }
                finally
                {
                    scopeAdmission.Settling = null;
                    release.TrySetResult();
                }

                await rejoined;
                Assert.True((await started).TestRunCompletedWithoutRecord);
                await using var recovered = await scopes.CreateAsyncScopeAsync(Scope);
                var durable = await recovered.ServiceProvider.GetRequiredService<IWorkflowTestScopeStore>().FindAsync(test.ScopeId, token);
                Assert.Equal(WorkflowTestRunInlineState.CompletedWithoutRecord, durable?.InlineStart);
                Assert.Null(durable?.IsolatedActor);
            }

            async Task<(WorkflowTestScope Test, WorkflowExecutableSourceReference Source, WorkflowExecutionStartDispatchResult Receipt)>
                SubmitEphemeralTestAsync(IServiceProvider author, WorkflowExecutable executable, IReadOnlyDictionary<string, object?>? inputs = null)
            {
                var (test, source, start) = await PrepareEphemeralTestAsync(author, executable, inputs);
                var dispatcher = author.GetRequiredService<IWorkflowDirectTestRunDispatcher>();
                return (test, source, await dispatcher.DispatchAsync(start, WorkflowExecutableReferenceScope.TestRun, cancellationToken: token));
            }

            async Task<(WorkflowTestScope Test, WorkflowExecutableSourceReference Source, WorkflowExecutionStartDispatchResult Receipt)>
                SubmitReadyEphemeralTestAsync(IServiceProvider author, WorkflowExecutable executable)
            {
                var started = System.Diagnostics.Stopwatch.GetTimestamp();
                var result = await SubmitEphemeralTestAsync(author, executable);
                while (result.Receipt.CommandDispatch.Metadata.GetValueOrDefault("elsa.kernel.start.persistence-outcome") == "Unavailable" &&
                    System.Diagnostics.Stopwatch.GetElapsedTime(started) < TimeSpan.FromSeconds(8))
                {
                    // An owner may still be acquiring partitions. A definitive shed response did not enter the queue.
                    var now = DateTimeOffset.UtcNow;
                    var store = author.GetRequiredService<IWorkflowTestScopeStore>();
                    await store.CloseAsync(new(result.Test.ScopeId, WorkflowTestScopeCloseReason.ExplicitTeardown, now), token);
                    await store.CompleteAsync(result.Test.ScopeId, now, token);
                    await Task.Delay(100, token);
                    result = await SubmitEphemeralTestAsync(author, executable);
                }
                return result;
            }

            async Task<(WorkflowTestScope Test, WorkflowExecutableSourceReference Source, WorkflowExecutionStartDispatchRequest Request)>
                PrepareEphemeralTestAsync(IServiceProvider author, WorkflowExecutable executable, IReadOnlyDictionary<string, object?>? inputs = null,
                    JsonElement? httpStimulus = null)
            {
                var now = DateTimeOffset.UtcNow;
                var selected = new WorkflowTestScope(Guid.NewGuid().ToString("N"), now.AddMinutes(30), Scope.Value, new(Scope.Value));
                await author.GetRequiredService<IWorkflowTestScopeStore>().CreateAsync(selected, now, token);
                var id = executable.Identity;
                var reference = new WorkflowExecutableSourceReference(selected.ScopeId, id.ArtifactId, "workflow-draft-snapshot", "draft:witness",
                    id.ArtifactVersion, id.DefinitionId, id.DefinitionVersionId, id.ArtifactVersion, now, null,
                    WorkflowExecutableReferenceScope.TestRun, ExpiresAt: selected.ExpiresAt, TenantId: selected.TenantId);
                await author.GetRequiredService<IWorkflowExecutableSourceReferenceStore>().SaveAsync(reference, token);
                var start = new WorkflowExecutionStartDispatchRequest(id.ArtifactId, "workflow-designer-test-run",
                    workflowExecutionId: httpStimulus is null ? null : "test-target-" + selected.ScopeId,
                    idempotencyKey: httpStimulus is null ? null : selected.ScopeId, metadata: null, variables: null, inputs: inputs,
                    stimulusInput: httpStimulus, triggerNodeId: httpStimulus is null ? null : "http", runKind: WorkflowRunKind.TestRun,
                    sourceSelection: new(sourceReferenceId: reference.SourceReferenceId),
                    provenanceRequirement: WorkflowExecutableProvenanceRequirement.RequireLiveReference,
                    parentWorkflowExecutionId: null, correlationId: null, tenantId: Scope.Value, partition: selected.Partition,
                    authority: WorkflowExecutionAuthoritySnapshot.CreateRoot("workflow-designer-test-run",
                        new Dictionary<string, string> { ["elsa.identity.subject-id"] = "accepted", ["elsa.identity.subject-kind"] = "persisted-user" }),
                    startAuthority: null, dispatchNestingDepth: 0, testScope: selected,
                    triggerMetadata: httpStimulus is null ? null : new Dictionary<string, string> { ["http:responseMode"] = "Sync" });
                return (selected, reference, start);
            }

            async Task VerifyDirectTestAsync(WorkflowExecutable executable, string sourceKind, string version, bool closeBeforePin,
                bool stop = false, bool expire = false, bool interruptAfterPin = false)
            {
                var privateRuns = app.Services.GetRequiredService<KernelTestRuns>().Reads;
                Assert.Throws<InvalidOperationException>(() => EmbeddedTenant.Bind(privateRuns.Tenant.Tenant));
                var real = app.Services.GetRequiredService<KernelRuns>();
                Assert.NotEqual(real.Tenant.Tenant, privateRuns.Tenant.Tenant);

                await using var authoring = await scopes.CreateAsyncScopeAsync(Scope);
                var author = authoring.ServiceProvider;
                var now = DateTimeOffset.UtcNow;
                var test = new WorkflowTestScope(Guid.NewGuid().ToString("N"), now.AddMinutes(30), Scope.Value, new(Scope.Value));
                var scopeStore = author.GetRequiredService<IWorkflowTestScopeStore>();
                await scopeStore.CreateAsync(test, now, token);
                var id = executable.Identity;
                var source = new WorkflowExecutableSourceReference(test.ScopeId, id.ArtifactId, sourceKind, version, id.ArtifactVersion,
                    id.DefinitionId, version, id.ArtifactVersion, now, null, WorkflowExecutableReferenceScope.TestRun,
                    ExpiresAt: test.ExpiresAt, TenantId: test.TenantId);
                await author.GetRequiredService<IWorkflowExecutableSourceReferenceStore>().SaveAsync(source, token);
                pinBoundary.BeforeTestAdmission = closeBeforePin ? async (_, cancellation) =>
                {
                    await using var competing = await scopes.CreateAsyncScopeAsync(Scope);
                    await competing.ServiceProvider.GetRequiredService<IWorkflowTestScopeStore>().CloseAsync(
                        new(test.ScopeId, WorkflowTestScopeCloseReason.ExplicitTeardown, DateTimeOffset.UtcNow), cancellation);
                } : null;

                var start = new WorkflowExecutionStartDispatchRequest(id.ArtifactId, "workflow-designer-test-run",
                    workflowExecutionId: null, idempotencyKey: null, metadata: null, variables: null,
                    inputs: new Dictionary<string, object?> { ["message"] = "direct-authoring-result" },
                    stimulusInput: null, triggerNodeId: null, runKind: WorkflowRunKind.TestRun,
                    sourceSelection: new(sourceReferenceId: source.SourceReferenceId),
                    provenanceRequirement: WorkflowExecutableProvenanceRequirement.RequireLiveReference,
                    parentWorkflowExecutionId: null, correlationId: null, tenantId: Scope.Value, partition: test.Partition,
                    authority: WorkflowExecutionAuthoritySnapshot.CreateRoot("workflow-designer-test-run",
                        new Dictionary<string, string> { ["elsa.identity.subject-id"] = "accepted", ["elsa.identity.subject-kind"] = "persisted-user" }),
                    startAuthority: null, dispatchNestingDepth: 0, testScope: test);
                var dispatcher = author.GetRequiredService<IWorkflowDirectTestRunDispatcher>();
                var interrupted = new TaskCompletionSource<RuntimeKernelExecutablePin>();
                if (interruptAfterPin)
                    pinBoundary.AfterTestAdmission = async (pin, cancellation) =>
                    {
                        interrupted.SetResult(pin);
                        var oldActor = new Contract.ActorRef(pin.ActorReference);
                        Assert.Equal(RootStartProof.Unresolved, await shell.ConfirmPreparedTestAsync(oldActor, pin.Issuance, cancellation));
                        await using var competing = await scopes.CreateAsyncScopeAsync(Scope);
                        var duplicate = await competing.ServiceProvider.GetRequiredService<IWorkflowDirectTestRunDispatcher>()
                            .DispatchAsync(start, WorkflowExecutableReferenceScope.TestRun, cancellationToken: cancellation);
                        Assert.Equal(WorkflowExecutionCommandDispatchStatus.Rejected, duplicate.CommandDispatch.Status);
                        Assert.True((await privateRuns.GetAsync(oldActor, cancellation)).Missing);
                        await VerifyExecutableRetentionAsync(http, executable.Identity.ArtifactId, source.SourceReferenceId, count: 0,
                            HttpStatusCode.OK, cancellation);
                        return false;
                    };
                var result = await dispatcher.DispatchAsync(start, WorkflowExecutableReferenceScope.TestRun, cancellationToken: token);
                if (interruptAfterPin)
                {
                    pinBoundary.AfterTestAdmission = null;
                    Assert.Equal(WorkflowExecutionCommandDispatchStatus.Rejected, result.CommandDispatch.Status);
                    var abandoned = await interrupted.Task.WaitAsync(token);
                    var oldActor = new Contract.ActorRef(abandoned.ActorReference);
                    Assert.Equal(RootStartProof.PreparationDisarmed, await shell.ConfirmPreparedTestAsync(oldActor, abandoned.Issuance, token));
                    Assert.Equal(new WorkflowTestRunActorBinding(abandoned.ActorReference, abandoned.Issuance),
                        (await scopeStore.FindAsync(test.ScopeId, token))!.IsolatedActor);

                    result = await dispatcher.DispatchAsync(start, WorkflowExecutableReferenceScope.TestRun, cancellationToken: token);
                    Assert.NotEqual(oldActor.Id, result.WorkflowExecutionId);
                    Assert.Equal(result.WorkflowExecutionId, (await scopeStore.FindAsync(test.ScopeId, token))!.IsolatedActor?.ActorReference);
                    var replay = await dispatcher.DispatchAsync(start, WorkflowExecutableReferenceScope.TestRun, cancellationToken: token);
                    Assert.Equal(WorkflowExecutionCommandDispatchStatus.Duplicate, replay.CommandDispatch.Status);
                    Assert.Equal(result.WorkflowExecutionId, replay.WorkflowExecutionId);
                    Assert.True((await privateRuns.GetAsync(oldActor, token)).Missing);
                }
                if (closeBeforePin)
                {
                    Assert.Equal(WorkflowExecutionCommandDispatchStatus.Rejected, result.CommandDispatch.Status);
                    return;
                }
                Assert.Equal(WorkflowExecutionCommandDispatchStatus.Accepted, result.CommandDispatch.Status);
                Assert.Equal(source.SourceReferenceId, result.PinnedSource?.SourceReferenceId);
                var actor = new Contract.ActorRef(result.WorkflowExecutionId);
                isolatedActors.Add(actor);
                if (stop || expire)
                {
                    while ((await privateRuns.TailAsync(actor, cancellationToken: token)).JournalHeadRevision is not > 0)
                        await Task.Delay(40, token);
                    Assert.Equal(Contract.ActorStatus.Running, (await privateRuns.GetAsync(actor, token)).Run?.View.Header.Status);
                    if (expire) return;
                    // An isolated Test Run stops through its own scope; the production Cancel route does not reach it.
                    using var productionCancel = await CancelAsync(actor.Id, manage: true);
                    Assert.Equal(HttpStatusCode.NotFound, productionCancel.StatusCode);
                    Assert.Equal(Contract.ActorStatus.Running, (await privateRuns.GetAsync(actor, token)).Run?.View.Header.Status);
                    await Assert.ThrowsAsync<Core.Exceptions.TestScopeAdmissionException>(() =>
                        dispatcher.RequestStopAsync(test, actor.Id, token).AsTask());
                    await scopeStore.CloseAsync(new(test.ScopeId, WorkflowTestScopeCloseReason.ExplicitTeardown, DateTimeOffset.UtcNow), token);
                    await dispatcher.RequestStopAsync(test, actor.Id, token);
                    Assert.True(await dispatcher.IsStoppedAsync(test, actor.Id, token));
                    Assert.Equal(Contract.ActorStatus.Cancelled, (await privateRuns.GetAsync(actor, token)).Run?.View.Header.Status);
                    Assert.True((await real.GetAsync(actor, token)).Missing);
                    Assert.False(await KernelRuntimeFixture.HasClassicExecutionAsync(author, actor.Id, token));
                    return;
                }
                Contract.ActorView? view;
                do
                {
                    await Task.Delay(50, token);
                    view = (await privateRuns.GetAsync(actor, token)).Run?.View;
                } while (view is null || view.Header.Status == Contract.ActorStatus.Running);
                Assert.Equal(Contract.ActorStatus.Finished, view.Header.Status);
                Assert.True((await real.GetAsync(actor, token)).Missing);
                Assert.False(await KernelRuntimeFixture.HasClassicExecutionAsync(author, actor.Id, token));
                using var inspect = new HttpRequestMessage(HttpMethod.Get, $"/runtime/workflows/instances/{actor.Id}");
                inspect.Headers.Add("X-Fixture-Subject", "accepted");
                inspect.Headers.Add("X-Fixture-Tenant", Scope.Value);
                inspect.Headers.Add("X-Fixture-Inspect", "yes");
                inspect.Headers.Add("X-Fixture-Read", "yes");
                inspect.Headers.Add("X-Fixture-Inspect-Values", "yes");
                using var response = await http.SendAsync(inspect, token);
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                using var details = JsonDocument.Parse(await response.Content.ReadAsStringAsync(token));
                Assert.Equal(nameof(WorkflowRunKind.TestRun), details.RootElement.GetProperty("instance").GetProperty("runKind").GetString());
                Assert.Equal("direct-authoring-result", details.RootElement.GetProperty("outputs").GetProperty("message").GetProperty("value").GetString());
                await VerifyExecutableRetentionAsync(http, executable.Identity.ArtifactId, source.SourceReferenceId, count: 1, HttpStatusCode.OK, token);
                using var foreign = new HttpRequestMessage(HttpMethod.Get, $"/runtime/workflows/instances/{actor.Id}");
                foreign.Headers.Add("X-Fixture-Subject", "accepted");
                foreign.Headers.Add("X-Fixture-Tenant", "another-tenant");
                foreign.Headers.Add("X-Fixture-Inspect", "yes");
                foreign.Headers.Add("X-Fixture-Read", "yes");
                using var hidden = await http.SendAsync(foreign, token);
                Assert.Equal(HttpStatusCode.NotFound, hidden.StatusCode);
                using var production = new HttpRequestMessage(HttpMethod.Get, "/runtime/workflows/instances/page");
                production.Headers.Add("X-Fixture-Subject", "accepted");
                production.Headers.Add("X-Fixture-Tenant", Scope.Value);
                production.Headers.Add("X-Fixture-Inspect", "yes");
                production.Headers.Add("X-Fixture-Read", "yes");
                using var listed = await http.SendAsync(production, token);
                Assert.Equal(HttpStatusCode.OK, listed.StatusCode);
                using var list = JsonDocument.Parse(await listed.Content.ReadAsStringAsync(token));
                Assert.Empty(list.RootElement.GetProperty("items").EnumerateArray());
            }

            async Task VerifyExpiryAsync()
            {
                var privateRuns = app.Services.GetRequiredService<KernelTestRuns>().Reads;
                var storage = app.Services.GetRequiredService<KernelShellStorage>();
                var logger = app.Services.GetRequiredService<ILogger<KernelDirectTestRunRetirement>>();
                var clock = new FakeTimeProvider(DateTimeOffset.UtcNow.AddMinutes(31));
                var cleanup = new KernelDirectTestRunRetirement(privateRuns.Tenant, await shell.ReadAsync(token),
                    storage.OpenOperatorsAsync, clock, logger);
                while (!(await Task.WhenAll(isolatedActors.Select(async actor =>
                    (await privateRuns.GetAsync(actor, token)).Missing))).All(missing => missing))
                {
                    await cleanup.SweepPageAsync(null, token);
                    await Task.Delay(80, token);
                }

                var pins = stores.GetRequiredService<IRuntimeKernelExecutablePinStore>();
                while ((await pins.ListPinnedExecutableArtifactIdsAsync(token)).Count > 0)
                    await Task.Delay(80, token);
            }
        }
        catch
        {
            timing?.CaptureFailure(token);
            throw;
        }
        finally
        {
            if (timing is { HasFailed: false }) timing.Mark("shell-stop");
            await shell.StopAsync(CancellationToken.None);
        }

        async Task PublishAsync(WorkflowExecutable executable, string slot, long expectedRevision = 0)
        {
            var id = executable.Identity;
            var now = DateTimeOffset.UtcNow;
            var source = new WorkflowExecutableSourceReference("candidate", id.ArtifactId, "definition", id.DefinitionId, id.ArtifactVersion,
                id.DefinitionId, id.DefinitionVersionId, id.ArtifactVersion, now, now, WorkflowExecutableReferenceScope.Published);
            var coordinator = stores.GetRequiredService<IWorkflowActivationCoordinator>();
            var activation = "publish-" + id.DefinitionId + (expectedRevision == 0 ? "" : "-" + id.ArtifactVersion);
            var result = await coordinator.ActivateAsync(new(executable, source, slot, activation,
                WorkflowActivationSource.Publishing, expectedRevision), token);
            Assert.True(result.Succeeded, result.Diagnostic);
        }
    }

    private static ExecutableNode[] RecoveryNodes(string path) =>
    [
        Node("wait", Types.HttpEndpoint,
            [Literal("Path", path, "String"), Literal("SupportedMethods", new[] { "POST" }), Literal("CanStartWorkflow", false, "Boolean")]),
        SetOutput("output", "result", Expression("value", "JavaScript", "'recovered'", "String")),
        Node("reply", Types.WriteHttpResponse, [Literal("Body", "recovered", "String")])
    ];

    private sealed class FixtureExpressions : IPortableExpressionEvaluator
    {
        public volatile bool IsAvailable;

        public ValueTask<JsonElement> EvaluateAsync(ExpressionEvaluationRequest request) => IsAvailable
            ? ValueTask.FromResult(JsonSerializer.SerializeToElement("recovered"))
            : throw new Kernel.Native.NativeExpressionsUnavailableException("The fixture evaluator is unavailable.");
    }

    private sealed class BlockingScript : IJavaScriptScriptEvaluator
    {
        public const string AfterReplySource = "return 2;";
        private int _calls;
        public int Calls => Volatile.Read(ref _calls);
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Released { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public (TaskCompletionSource Entered, TaskCompletionSource Released) AfterReply { get; } =
            (new(TaskCreationOptions.RunContinuationsAsynchronously), new(TaskCreationOptions.RunContinuationsAsynchronously));

        public async ValueTask<JavaScriptScriptEvaluationResult> EvaluateAsync(JavaScriptScriptEvaluationRequest request)
        {
            Interlocked.Increment(ref _calls);
            var (entered, released) = request.Source == AfterReplySource ? AfterReply : (Entered, Released);
            entered.TrySetResult();
            await released.Task.WaitAsync(request.CancellationToken);
            return new JavaScriptScriptEvaluationResult(JsonSerializer.SerializeToElement(1));
        }
    }

    private static WorkflowExecutable Ephemeral(WorkflowExecutable executable) => new(executable.Identity, executable.RootActivity,
        executable.ResumeTargets, executable.CreatedAt, executable.CompatibilityMetadata, executable.InputContract, executable.Dependencies,
        executable.RuntimeRequirements, executable.StorageDriverRequirements, executable.IncidentStrategy,
        persistenceMode: PersistenceMode.Ephemeral, workflowVariables: executable.WorkflowVariables);

    private static WorkflowExecutable HeldExecutable(string id, params ExecutableNode[] afterEndpoint) => Ephemeral(ExecutableOf(id, id,
        Sequence("root", [Node("http", Types.HttpEndpoint,
            [Literal("Path", "held/entry", "String"), Literal("SupportedMethods", new[] { "POST" }),
             Literal("CanStartWorkflow", true, "Boolean"), Literal("ResponseMode", "Sync", "String")],
            metadata: new Dictionary<string, string>
            {
                [Elsa.Workflows.Runtime.Core.Constants.TriggerNodeMetadata.ExecutionTypeKey] =
                    Elsa.Workflows.Runtime.Core.Constants.TriggerNodeMetadata.TriggerExecutionType
            }), .. afterEndpoint])));

    private static ExecutableNode HeldResponse() => Node("response", Types.WriteHttpResponse,
        [Literal("StatusCode", 201, "Int32"), Literal("ContentType", "text/plain", "String"), Literal("Body", "held-ephemeral-owner", "String")]);

    private static WorkflowExecutable WithInputContract(WorkflowExecutable executable, WorkflowExecutableInputContract? contract = null) =>
        new(executable.Identity, executable.RootActivity, executable.ResumeTargets, executable.CreatedAt,
            executable.CompatibilityMetadata, contract ?? new(WorkflowExecutableInputContract.CurrentVersion, []), executable.Dependencies,
            executable.RuntimeRequirements, executable.StorageDriverRequirements, executable.IncidentStrategy, workflowVariables: executable.WorkflowVariables);

    private static WorkflowExecutable AttachedParent(string id, WorkflowExecutable child, string? logicalDefinition = null,
        bool waitFirst = false, bool detached = false, bool dynamicInputs = false)
    {
        const string dispatch = "dispatch";
        var identity = child.Identity;
        var definition = logicalDefinition ?? identity.DefinitionId;
        var publication = new WorkflowExecutableSourceProvenance("activation-ref:publish-" + definition, "definition", definition, "1",
            definition, definition + "-v1", "1", "publish-" + definition, WorkflowActivationSlotIdentity.Create(definition, "default"));
        List<RuntimeInputBinding> inputs = [Literal("WorkflowDefinitionId", definition, "String"), Literal("WaitForCompletion", !detached, "Boolean")];
        if (dynamicInputs) inputs.Add(Request("Inputs", "childInputs"));
        var start = Node(dispatch, Types.Dispatch, inputs.ToArray(),
            metadata: new Dictionary<string, string>
            {
                ["Elsa.DispatchWorkflow.PinnedTarget"] = JsonSerializer.Serialize(new { executable = identity, source = publication },
                    new JsonSerializerOptions(JsonSerializerDefaults.Web))
            });
        var root = waitFirst ? Sequence("root", Node("gate", Types.Event,
            [Literal("EventName", "continue", "String"), Literal("CanStartWorkflow", false, "Boolean")]), start) : Sequence("root", start);
        var executable = ExecutableOf(id, id, root);
        return new(executable.Identity, root, executable.ResumeTargets, executable.CreatedAt, executable.CompatibilityMetadata,
            executable.InputContract, [new(identity.ArtifactId, identity.ArtifactHash, [dispatch])], executable.RuntimeRequirements,
            executable.StorageDriverRequirements, executable.IncidentStrategy, persistenceMode: PersistenceMode.Ephemeral);
    }

    private static WorkflowExecutable PublishedAs(WorkflowExecutable canonical, string definition, string version) =>
        new(canonical.Identity with { DefinitionId = definition, DefinitionVersionId = definition + "-v" + version, ArtifactVersion = version },
            canonical.RootActivity, canonical.ResumeTargets, canonical.CreatedAt, canonical.CompatibilityMetadata,
            canonical.InputContract, canonical.Dependencies, canonical.RuntimeRequirements, canonical.StorageDriverRequirements, canonical.IncidentStrategy,
            workflowVariables: canonical.WorkflowVariables);

    internal sealed class FixtureAuthentication(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var claims = new List<Claim>
            {
                new(IdentityClaimTypes.UserId, Request.Headers["X-Fixture-Subject"].ToString()),
                new(ClaimTypes.NameIdentifier, Request.Headers["X-Fixture-Subject"].ToString()),
                new(IdentityClaimTypes.Permission, "workflows/runtime:execute"),
                new(IdentityClaimTypes.Normalized, "v1")
            };
            if (Request.Headers.ContainsKey("X-Fixture-Manage")) claims.Add(new(IdentityClaimTypes.Permission, "workflows/runtime:manage"));
            if (Request.Headers.ContainsKey("X-Fixture-Read"))
                claims.Add(new(IdentityClaimTypes.Permission, WorkflowRuntimePermissions.WorkflowRuntimeRead));
            if (Request.Headers.ContainsKey("X-Fixture-Publishing-Read"))
                claims.Add(new(IdentityClaimTypes.Permission, WorkflowRuntimePermissions.WorkflowPublishingRead));
            if (Request.Headers.ContainsKey("X-Fixture-Inspect"))
                claims.Add(new(IdentityClaimTypes.Permission, HttpContextActivityExecutionInspectionAuthorizationContext.StructurePermission));
            if (Request.Headers.ContainsKey("X-Fixture-Inspect-Values") || Request.Headers.ContainsKey("X-Fixture-Resolve-Payload"))
                claims.Add(new(IdentityClaimTypes.Permission, HttpContextActivityExecutionInspectionAuthorizationContext.SensitiveValuesPermission));
            if (Request.Headers.ContainsKey("X-Fixture-Resolve-Payload"))
                claims.Add(new(IdentityClaimTypes.Permission, HttpContextActivityExecutionInspectionAuthorizationContext.ResolveValuePayloadsPermission));
            if (Request.Headers.TryGetValue("X-Fixture-Tenant", out var tenant)) claims.Add(new(IdentityClaimTypes.TenantId, tenant.ToString()));
            if (Request.Headers.TryGetValue("X-Fixture-Tenant-Alias", out var alias)) claims.Add(new("tenant_id", alias.ToString()));
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(new ClaimsIdentity(claims, Scheme.Name)), Scheme.Name)));
        }
    }

    /// <summary>Answers Terminate requests with a scripted reply while one is set; every other request reaches the foundation.</summary>
    private sealed class ScriptedTerminates
    {
        private Func<CancellationToken, ValueTask<Contract.Reply>>? _reply;
        private int _requests;

        public int Requests => Volatile.Read(ref _requests);

        public void Answer(Func<CancellationToken, ValueTask<Contract.Reply>>? reply) => Volatile.Write(ref _reply, reply);

        public Contract.IIngress Wrap(Contract.IIngress inner) => new Ingress(this, inner);

        private sealed class Ingress(ScriptedTerminates script, Contract.IIngress inner) : Contract.IIngress
        {
            public ValueTask<Contract.Admission> SendAsync(Contract.BoundScope scope, Contract.Target target, string id, string kind,
                string? payload = null, Contract.AddOptions? options = null, CancellationToken cancellationToken = default) =>
                inner.SendAsync(scope, target, id, kind, payload, options, cancellationToken);

            public ValueTask<Contract.Reply> RequestAsync(Contract.BoundScope scope, Contract.Target target, string id, string kind,
                string? payload, Contract.AddOptions? add, Contract.RequestOptions request, CancellationToken cancellationToken = default)
            {
                if (kind != Contract.Kinds.Terminate || Volatile.Read(ref script._reply) is not { } reply)
                    return inner.RequestAsync(scope, target, id, kind, payload, add, request, cancellationToken);
                Interlocked.Increment(ref script._requests);
                return reply(cancellationToken);
            }

            public ValueTask SetStartAsync(Contract.BoundScope scope, string key, string wait, Contract.StartSpec? spec,
                CancellationToken cancellationToken = default) => inner.SetStartAsync(scope, key, wait, spec, cancellationToken);
        }
    }

    private sealed class FixtureRunPolicy : IPermissionResourceHandler
    {
        public ValueTask<PermissionEvaluationResult?> EvaluateAsync(PermissionEvaluationContext context, CancellationToken cancellationToken = default)
        {
            if (context.Permission != WorkflowRuntimePermissions.WorkflowRuntimeManage)
                return ValueTask.FromResult<PermissionEvaluationResult?>(null);
            var deny = (context.Resource, context.Principal.FindFirstValue(IdentityClaimTypes.UserId)) is
                (WorkflowExecutionState { Status: WorkflowExecutionStatus.Cancelled }, "deny-terminal-purge") or
                (WorkflowExecutionState { Status: WorkflowExecutionStatus.Faulted }, "deny-park-recover") or
                (WorkflowExecutionState { Status: WorkflowExecutionStatus.Running or WorkflowExecutionStatus.Suspended }, "deny-cancel");
            return ValueTask.FromResult<PermissionEvaluationResult?>(deny ? PermissionEvaluationResult.Denied() : null);
        }
    }

    internal sealed class FixturePolicy(WorkflowRunKind expected = WorkflowRunKind.PublishedRun) : IWorkflowExecutableStartPolicy
    {
        public ValueTask<WorkflowExecutableStartDecision> EvaluateAsync(WorkflowExecutableStartPolicyContext context, CancellationToken cancellationToken)
        {
            Assert.Equal(expected, context.RunKind);
            Assert.Equal(WorkflowExecutableStartAuthorityKind.LiveReference, context.AuthorityKind);
            Assert.Equal(Scope.Value, context.Partition?.Value);
            var subject = context.Authority.Metadata["elsa.identity.subject-id"];
            return ValueTask.FromResult(subject == "deny" ? WorkflowExecutableStartDecision.Deny("denied", "Denied by fixture") :
                WorkflowExecutableStartDecision.Allow());
        }
    }

    private sealed class FixtureTestScopeAdmission
    {
        public Action<WorkflowTestScope>? Began { get; set; }
        public Func<WorkflowTestScope, Guid, CancellationToken, Task>? BeganHeld { get; set; }
        public Func<WorkflowTestScope, WorkflowTestRunInlineState, CancellationToken, Task>? Settling { get; set; }
    }

    private sealed class ObservedTestScopeAdmission(IWorkflowTestScopeAdmissionStore physical, FixtureTestScopeAdmission fixture)
        : IWorkflowTestScopeAdmissionStore
    {
        public ValueTask AssertOpenAsync(WorkflowTestScope scope, DateTimeOffset observedAt, CancellationToken cancellationToken) =>
            physical.AssertOpenAsync(scope, observedAt, cancellationToken);

        public ValueTask AdmitIsolatedActorAsync(WorkflowTestScope scope, string actorReference, Func<DateTimeOffset> readClock,
            CancellationToken cancellationToken) => physical.AdmitIsolatedActorAsync(scope, actorReference, readClock, cancellationToken);

        public async ValueTask<bool> BeginInlineStartAsync(WorkflowTestScope scope, Func<DateTimeOffset> readClock,
            CancellationToken cancellationToken)
        {
            var began = await physical.BeginInlineStartAsync(scope, readClock, cancellationToken);
            if (began) fixture.Began?.Invoke(scope);
            return began;
        }

        public async ValueTask<bool> SettleInlineStartAsync(WorkflowTestScope scope, WorkflowTestRunInlineState outcome,
            CancellationToken cancellationToken)
        {
            if (fixture.Settling is { } settling) await settling(scope, outcome, cancellationToken);
            return await physical.SettleInlineStartAsync(scope, outcome, cancellationToken);
        }

        public async ValueTask<bool> BeginHeldInlineStartAsync(WorkflowTestScope scope, Guid attemptId, Func<DateTimeOffset> readClock,
            CancellationToken cancellationToken)
        {
            var began = await physical.BeginHeldInlineStartAsync(scope, attemptId, readClock, cancellationToken);
            if (began && fixture.BeganHeld is { } after) await after(scope, attemptId, cancellationToken);
            return began;
        }

        public async ValueTask<bool> SettleHeldInlineStartAsync(WorkflowTestScope scope, Guid attemptId, WorkflowTestRunInlineState? outcome,
            CancellationToken cancellationToken)
        {
            if (outcome is { } definite && fixture.Settling is { } settling) await settling(scope, definite, cancellationToken);
            return await physical.SettleHeldInlineStartAsync(scope, attemptId, outcome, cancellationToken);
        }
    }

    private sealed class PinBoundary
    {
        public Func<WorkflowExecutableSourceReference, CancellationToken, ValueTask>? BeforeAdmission { get; set; }
        public Func<WorkflowExecutableSourceReference, CancellationToken, ValueTask>? BeforeTestAdmission { get; set; }
        public Func<RuntimeKernelExecutablePin, CancellationToken, ValueTask<bool>>? AfterTestAdmission { get; set; }
        public bool Retracted { get; set; }
    }

    private sealed class FixturePins(IRuntimeKernelExecutablePinStore inner, PinBoundary boundary) : IRuntimeKernelExecutablePinStore
    {
        public async ValueTask<bool> TryPinPublishedAsync(RuntimeKernelExecutablePin pin, WorkflowActivationSlot slot,
            WorkflowExecutableSourceReference source, CancellationToken token)
        {
            if (boundary.BeforeAdmission is { } before) await before(source, token);
            return await inner.TryPinPublishedAsync(pin, slot, source, token);
        }

        public ValueTask<bool> TryPinAsync(IReadOnlyCollection<RuntimeKernelExecutablePin> pins, CancellationToken token) => inner.TryPinAsync(pins, token);
        public async ValueTask<bool> TryPinTestRunAsync(RuntimeKernelExecutablePin pin, WorkflowTestScope scope,
            WorkflowExecutableSourceReference source, WorkflowTestRunActorBinding? observedBinding, CancellationToken token)
        {
            if (boundary.BeforeTestAdmission is { } before) await before(source, token);
            if (!await inner.TryPinTestRunAsync(pin, scope, source, observedBinding, token)) return false;
            return boundary.AfterTestAdmission is not { } after || await after(pin, token);
        }
        public ValueTask<bool> TryPinAttachedTestRunAsync(RuntimeKernelExecutablePin pin, WorkflowTestScope scope,
            WorkflowExecutableSourceReference source, WorkflowTestRunActorBinding root, CancellationToken token) =>
            inner.TryPinAttachedTestRunAsync(pin, scope, source, root, token);
        public ValueTask<string?> ReadOpenTailAsync(PersistenceScope scope, CancellationToken token) => inner.ReadOpenTailAsync(scope, token);
        public ValueTask<RuntimeKernelExecutablePinPage> ListOpenAsync(PersistenceScope scope, string? after, string through, int limit,
            CancellationToken token) => inner.ListOpenAsync(scope, after, through, limit, token);
        public ValueTask<bool> TryReleaseAsync(RuntimeKernelExecutablePin pin,
            Func<RuntimeKernelExecutablePin, CancellationToken, ValueTask<RuntimeKernelExecutablePinProof>> confirmAsync,
            CancellationToken token) => inner.TryReleaseAsync(pin, confirmAsync, token);
        public ValueTask<IReadOnlyCollection<string>> ListPinnedExecutableArtifactIdsAsync(CancellationToken token) =>
            inner.ListPinnedExecutableArtifactIdsAsync(token);
    }

    internal sealed class FixtureTypes : IWellKnownTypeRegistry
    {
        public void RegisterType(Type type, string alias) => throw new NotSupportedException();
        public bool TryGetAlias(Type type, out string alias) { alias = "String"; return type == typeof(string); }
        public bool TryGetType(string alias, out Type type) { type = typeof(string); return alias == "String"; }
        public IEnumerable<Type> ListTypes() => [typeof(string)];
        public string GetAliasOrDefault(Type type) => type == typeof(string) ? "String" : type.FullName!;
        public Type GetTypeOrDefault(string alias) => alias == "String" ? typeof(string) : typeof(object);
        public bool TryGetTypeOrDefault(string alias, out Type type) => TryGetType(alias, out type);
    }
}
