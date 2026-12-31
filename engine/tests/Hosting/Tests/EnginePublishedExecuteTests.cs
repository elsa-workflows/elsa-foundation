using Elsa.Actors.Hosting;
using Elsa.Workflows.Engine.Serving;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using CShells;
using Elsa.Activities;
using Elsa.Activities.DispatchWorkflow.Design;
using Elsa.Workflows.Engine.Hosting;
using Elsa.Workflows.Runtime.Hosting;
using Elsa.Api.AspNetCore;
using Elsa.Expressions;
using Elsa.Expressions.Core.Contracts;
using Elsa.Expressions.Core.Models;
using Elsa.Expressions.JavaScript.Core.Contracts;
using Elsa.Foundation.Identity.Authorization;
using Elsa.Foundation.Identity.Core.Authorization;
using Elsa.Foundation.Identity.Core.Security;
using Elsa.Foundation.Identity.Extensions;
using Elsa.Primitives.Models;
using Elsa.Serialization.Core;
using Elsa.Workflows.Runtime.Api;
using Elsa.Workflows.Runtime.Api.Authorization;
using Elsa.Workflows.Runtime.Api.Handlers;
using Elsa.Workflows.Runtime.Api.Models;
using Elsa.Workflows.Runtime.Api.Services;
using Elsa.Workflows.Runtime.Api.Runs;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Persistence.Core.Extensions;
using Elsa.Persistence.Core.Models;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Extensions;
using Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore;
using Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.DependencyInjection;
using Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Tests;
using Elsa.Workflows.Engine.Actors;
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
using static Elsa.Workflows.Engine.Hosting.Testing.Compiled;
using ActorCore = Elsa.Actors.Core;
using Contract = Elsa.Workflows.Engine.Core;

namespace Elsa.Workflows.Engine.Hosting.Tests;

public sealed partial class EnginePublishedExecuteTests(ITestOutputHelper output)
{
    private const string RateLimitedSubject = "rate-limited-inline";
    private static readonly PersistenceScope Scope = new(PersistenceScope.DefaultValue);
    private const string WorkflowDraftSource = "workflow-draft-snapshot";

    private enum StandardExecuteCoverage { Combined, Admission, Recovery }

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

    [Fact]
    public Task Sqlite_ephemeral_test_runs_always_leave_a_record() => RunAsync(false, directTests: true, ephemeralTests: true);

    [Fact]
    public Task Sqlite_ephemeral_test_runs_attach_the_exact_compiled_child() =>
        RunAsync(false, directTests: true, ephemeralTests: true, attachedTests: true);

    [Fact]
    public Task Sqlite_held_ephemeral_http_keeps_exact_owner_completion() =>
        RunAsync(false, directTests: true, ephemeralTests: true, heldEphemeralTests: true);

    [Trait("Database", "Server")]
    [SkippableFact]
    public Task PostgreSql_held_ephemeral_http_keeps_exact_owner_completion()
    {
        ServerTestDatabase.RequireServer();
        return RunAsync(true, directTests: true, ephemeralTests: true, heldEphemeralTests: true);
    }

    [Trait("Database", "Server")]
    [SkippableFact]
    public Task PostgreSql_ephemeral_test_runs_attach_the_exact_compiled_child()
    {
        ServerTestDatabase.RequireServer();
        return RunAsync(true, directTests: true, ephemeralTests: true, attachedTests: true);
    }

    [Trait("Database", "Server")]
    [SkippableFact]
    public Task PostgreSql_standard_execute_admits_published_native_and_flowchart()
    {
        ServerTestDatabase.RequireServer();
        return RunAsync(true);
    }

    [Trait("Database", "Server")]
    [SkippableFact]
    public Task PostgreSql_direct_test_runs_use_an_isolated_prepared_root()
    {
        ServerTestDatabase.RequireServer();
        return RunAsync(true, directTests: true);
    }

    [Trait("Database", "Server")]
    [SkippableFact]
    public Task PostgreSql_ephemeral_test_runs_always_leave_a_record()
    {
        ServerTestDatabase.RequireServer();
        return RunAsync(true, directTests: true, ephemeralTests: true);
    }

    [Fact]
    public Task Sqlite_shipped_ephemeral_execute_reports_volatile_completion_and_committed_promotion() => RunAsync(false, inline: true);

    [Trait("Database", "Server")]
    [SkippableFact]
    public Task PostgreSql_shipped_ephemeral_execute_reports_volatile_completion_and_committed_promotion()
    {
        ServerTestDatabase.RequireServer();
        return RunAsync(true, inline: true);
    }

    private static async Task RunAsync(bool server, bool directTests = false, bool inline = false, bool ephemeralTests = false,
        bool attachedTests = false, bool heldEphemeralTests = false, bool reducedHistoryOnly = false,
        ExecuteTiming? timing = null, StandardExecuteCoverage coverage = StandardExecuteCoverage.Combined)
    {
        var budget = TimeSpan.FromSeconds(60);
        using var deadline = new CancellationTokenSource(budget);
        timing?.Start(budget);
        try
        {
            await using var stores = await EngineTestStores.CreateAsync(server, deadline.Token);
            await RunAsync(stores.Provider, Path.GetDirectoryName(stores.FoundationPath), stores.Foundation, stores.Runtime, directTests, inline,
                ephemeralTests, attachedTests, heldEphemeralTests, reducedHistoryOnly, deadline.Token, timing, coverage);
        }
        catch
        {
            timing?.CaptureFailure(deadline.Token);
            timing?.WriteFailure();
            throw;
        }
    }

    private static async Task RunAsync(string provider, string? directory, string? foundation, string runtime, bool directTests, bool inline,
        bool ephemeralTests, bool attachedTests, bool heldEphemeralTests, bool reducedHistoryOnly,
        CancellationToken token, ExecuteTiming? timing, StandardExecuteCoverage coverage)
    {
        var canonical = ExecutableOf("execute-native", "canonical-publication", Sequence("sequence",
            SetOutput("input", "message", Request("input", "message")), SetOutput("variable", "seed", VariableRead("input", "seed-key"))),
            Variable("seed-key", "seed", "authored-variable"));
        var contract = new WorkflowExecutableInputContract(WorkflowExecutableInputContract.CurrentVersion,
            [new("message", new TypeReference("String"), isRequired: false, JsonSerializer.SerializeToElement("authored-input"))]);
        canonical = new(canonical.Identity, canonical.RootActivity, canonical.CreatedAt,
            canonical.CompatibilityMetadata, canonical.IncidentStrategy, contract, canonical.Dependencies, canonical.RuntimeRequirements,
            canonical.StorageDriverRequirements, workflowVariables: canonical.WorkflowVariables);
        var alias = PublishedAs(canonical, "native-blue", "2");
        var sibling = PublishedAs(canonical, "native-sibling", "3");
        var flowchart = ExecutableOf("execute-flowchart", "flowchart", Node("flow", Types.Flowchart,
            structure: Structure("elsa.flowchart.structure", new { startNodeId = "output", connections = Array.Empty<object>() }),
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
        var failsAtStart = ExecutableOf("execute-fails-at-start", "fails-at-start", Sequence("sequence",
            SetOutput("first-output", "message", Expression("value", "JavaScript", "'recovered'", "String"))));
        // Its item always faults, so the run goes on until somebody retries the item or cancels the run. It holds every
        // label that a model can set.
        var retryable = ExecutableOf("execute-retryable", "retryable", Sequence("sequence",
            Intrinsic("correlate", WorkflowIntrinsicKind.SetCorrelationId, null, Literal(WorkflowIntrinsicInputKeys.Value, "retryable-order", "String")),
            Intrinsic("name", WorkflowIntrinsicKind.SetInstanceName, null, Literal(WorkflowIntrinsicInputKeys.Value, "Retryable order", "String")),
            Node("items", "Tests.RetryableItems", descriptorType: ActivityRegistry.CatalogConsumer,
                slots: [Slot("Items", Node("item", "Elsa.Fault", [Literal("Code", "item.failed", "String"), Literal("Message", "Repair this item.", "String")]))])));
        var pure = Ephemeral(ExecutableOf("inline-native", "inline-native", Sequence("sequence", SetOutput("inline-output", "message", Literal("value", "no durable run")))));
        var slow = Ephemeral(ExecutableOf("inline-flowchart", "inline-flowchart", Node("flow", Types.Flowchart,
            structure: Structure("elsa.flowchart.structure", new
            {
                startNodeId = "delay",
                connections = new[] { new { source = new { nodeId = "delay", port = "Done" }, target = new { nodeId = "output" } } }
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
        builder.Services.AddAuthentication("EngineExecuteFixture").AddScheme<AuthenticationSchemeOptions, FixtureAuthentication>("EngineExecuteFixture", _ => { });
        builder.Services.AddFoundationIdentityAbstractions(options => options.NormalizedAuthenticationTypes = new HashSet<string>(StringComparer.Ordinal)
            { "EngineExecuteFixture" });
        var audit = new CapturedAudit();
        builder.Services.AddSingleton<IAuditEventSink>(audit);
        builder.Services.AddPermissionContributor<PublishingPermissions>();
        builder.Services.ReplaceCurrentSubjectPermissionAuthorizer<FixtureReadAuthorizer>();
        builder.Services.AddAuthorization();
        builder.Services.AddSingleton<IWorkflowExecutableStartPolicy>(new FixturePolicy(directTests ? WorkflowRunKind.TestRun : WorkflowRunKind.PublishedRun));
        builder.Services.AddSingleton<IPermissionResourceHandler, FixtureRunPolicy>();
        builder.Services.AddSingleton<IWellKnownTypeRegistry, FixtureTypes>();
        builder.Services.AddSingleton(new ShellSettings(new ShellId("default")));
        var expressions = new FixtureExpressions();
        new ExpressionsFeature().ConfigureServices(builder.Services);
        builder.Services.AddSingleton<IPortableExpressionHandler>(expressions);
        var scripts = new BlockingScript();
        if (inline || ephemeralTests) builder.Services.AddSingleton<IJavaScriptScriptEvaluator>(scripts);
        builder.Services.AddSingleton(new WorkflowHttpEndpointSettings("/fixture/workflows", TimeSpan.FromSeconds(3), 4096,
            (context, _, _) => { context.Response.StatusCode = 504; return ValueTask.CompletedTask; }));
        EngineRuntimeFixture.Add(builder.Services, provider, runtime);
        var pinBoundary = new PinBoundary();
        var pinDescriptor = builder.Services.Last(item => item.ServiceType == typeof(IRuntimeExecutablePinStore));
        builder.Services.Remove(pinDescriptor);
        builder.Services.AddScoped<IRuntimeExecutablePinStore>(services => new FixturePins(
            (IRuntimeExecutablePinStore)ActivatorUtilities.CreateInstance(services, pinDescriptor.ImplementationType!), pinBoundary));
        var retainedApi = new WorkflowsRuntimeApiFeature();
        retainedApi.ConfigureServices(builder.Services);
        var engine = new WorkflowsEngineFeature();
        engine.ConfigureServices(builder.Services);
        var verifiesRecovery = !ephemeralTests && !attachedTests && !directTests && !inline;
        var usesHttp = heldEphemeralTests || verifiesRecovery;
        Compiled.InstallActivities(builder.Services);
        SelectiveItemRetryTests.AddRetryableItems(builder.Services);
        var httpActivities = new Elsa.Activities.Http.ActivitiesHttpFeature();
        if (usesHttp)
        {
            new Elsa.Http.HttpFeature().ConfigureServices(builder.Services);
            httpActivities.ConfigureServices(builder.Services);
        }
        var engineHosting = new WorkflowsRuntimeHostingFeature
        {
            Provider = provider,
            SqlitePath = directory is null ? null : Path.GetRelativePath(Directory.GetCurrentDirectory(), Path.Combine(directory, "foundation.db")),
            ConnectionString = foundation
        };
        engineHosting.ConfigureServices(builder.Services);
        engine.PostConfigureServices(builder.Services);
        retainedApi.PostConfigureServices(builder.Services);
        if (usesHttp) httpActivities.PostConfigureServices(builder.Services);
        // #6752: Cancel's Terminate replies can be scripted, so its unconfirmed (503) answers are driven through the endpoint.
        var operatorDescriptor = builder.Services.Last(item => item.ServiceType == typeof(EngineOperatorIngress));
        var operators = (EngineOperatorIngress)operatorDescriptor.ImplementationInstance!;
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
                var runtimeShell = services.GetRequiredService<EngineShellRuntime>();
                var dispatch = new EnginePublishedRunDispatcher(services.GetRequiredService<IServiceScopeFactory>(),
                    services.GetRequiredService<EngineServing>(), Scope, runtimeShell.StartPublishedAsync,
                    (_, _, _, _) => ValueTask.FromResult(new InlineStartOutcome(InlineStartDisposition.Unavailable)
                    {
                        RefusalReason = ActorCore.RefusalReason.RateLimited, RetryAfter = TimeSpan.FromMilliseconds(1250)
                    }));
                return new WorkflowExecutionStartService(dispatch, services.GetRequiredService<IWorkflowExecutableStore>(), context,
                    services.GetRequiredService<NormalizedPrincipalValidator>());
            });
        }

        var scopeAdmission = new FixtureTestScopeAdmission();
        if (ephemeralTests)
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
        engineHosting.MapEndpoints(app, app.Environment);
        if (usesHttp) httpActivities.MapEndpoints(app, app.Environment);
        var scopes = app.Services.GetRequiredService<IServiceScopeFactory>();
        await using var publication = await scopes.CreateAsyncScopeAsync(Scope);
        var stores = publication.ServiceProvider;
        timing?.Mark("runtime-migration");
        await stores.GetRequiredService<RuntimeDbContext>().Database.MigrateAsync(token);
        timing?.Mark("workflow-publication");
        var materials = stores.GetRequiredService<IWorkflowExecutableStore>();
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
            await materials.SaveAsync(failsAtStart, token);
            await PublishAsync(failsAtStart, "default");
            await materials.SaveAsync(retryable, token);
            await PublishAsync(retryable, "default");
        }
        await materials.SaveAsync(pure, token);
        await PublishAsync(pure, "default");
        if (ephemeralTests)
        {
            await materials.SaveAsync(slow, token);
            await materials.SaveAsync(refusedInlineTest, token);
            await materials.SaveAsync(uncertain, token);
        }
        if (inline)
        {
            foreach (var candidate in new[] { slow, retractedInline, initialFault, uncertain })
            {
                await materials.SaveAsync(candidate, token);
                await PublishAsync(candidate, "default");
            }
        }
        var shell = app.Services.GetRequiredService<EngineShellRuntime>();
        timing?.Mark("shell-start");
        await shell.StartAsync(token);
        try
        {
            timing?.Mark("app-start");
            await app.StartAsync(token);
            var address = Assert.Single(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses);
            using var http = new HttpClient { BaseAddress = new(address) };
            var isolatedActors = new List<ActorCore.ActorRef>();
            if (heldEphemeralTests)
            {
                await VerifyHeldEphemeralTestsAsync();
                await VerifyAttachedTestsAsync();
                return;
            }
            if (attachedTests)
            {
                await VerifyAttachedTestsAsync();
                return;
            }
            if (ephemeralTests)
            {
                await VerifyEphemeralMappingRefusalAsync(refusedInlineTest);
                await VerifyEphemeralTestAsync(pure);
                // An activity result needs an inspectable root, whatever mode the host or the executable asks for.
                await VerifyEphemeralTestAsync(pure, IPublishedActivityTestRunReader.SourceKind);
                await VerifyEphemeralTestAsync(pure, IPublishedActivityTestRunReader.DraftSourceKind);
                await VerifyEphemeralCancellationBeforeOfferAsync(uncertain);
                await VerifyEphemeralCancellationAsync(uncertain);
                await VerifyEphemeralTestAsync(slow);
                await VerifyInterruptedStopRejoinsSettlementsAsync(pure);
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
                await VerifyFullRecoveryAsync(EmbeddedActorTenant.Bind(Scope.Value), await shell.ReadAsync(token));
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
            var bound = EmbeddedActorTenant.Bind(Scope.Value);
            var reads = await shell.ReadAsync(token);
            Assert.Empty((await reads.ListAsync(bound, new(), cancellationToken: token)).Items);
            await using var pinScope = await scopes.CreateAsyncScopeAsync(Scope);
            var runtimeTables = pinScope.ServiceProvider.GetRequiredService<RuntimeDbContext>();
            Assert.False(await runtimeTables.EngineExecutablePins.AnyAsync(token));

            timing?.Mark("native-execution");
            using var native = await ExecuteAsync(alias.Identity.ArtifactId, new { sourceReferenceId = target });
            var completed = await VerifyAsync(native, alias, canonical.Identity, "blue", "authored-input", "authored-variable");
            // A published root is born with its definition and executable labels, and its birth row records the executable.
            var born = Assert.IsType<ActorCore.ActorView>(await reads.GetAsync(bound, new(completed), token)).Header.Labels;
            Assert.Equal(canonical.Identity.ArtifactId, born["executable"]);
            Assert.Equal(alias.Identity.DefinitionId, born["definition"]);
            Assert.Equal(canonical.Identity.ArtifactId, await BirthExecutableAsync(completed));
            timing?.Mark("flowchart-execution");
            using var flow = await ExecuteAsync(flowchart.Identity.ArtifactId, new { inputs = new { message = "flowchart-input" } }, tenant: "default");
            var completedFlow = await VerifyAsync(flow, flowchart, flowchart.Identity, "default", "flowchart-input");
            // The activations' open protection rows cover both published starts (#6350): neither writes a pin, and the
            // rows keep both executables rooted.
            Assert.False(await runtimeTables.EngineExecutablePins.AnyAsync(token));
            Assert.True(await runtimeTables.IsHeldAsync(canonical.Identity.ArtifactId, token));
            Assert.True(await runtimeTables.IsHeldAsync(flowchart.Identity.ArtifactId, token));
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
                Assert.Equal(HttpStatusCode.ServiceUnavailable, busy.StatusCode);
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
            Assert.Equal(ActorCore.ActorStatus.Cancelled, (await reads.GetAsync(bound, new(reauthorized), token))?.Header.Status);
            await VerifyDeletedAsync(reauthorized);
            timing?.Mark("cancellation");
            await VerifyCancellationAsync(completedFlow);
            if (coverage != StandardExecuteCoverage.Admission) await VerifyFullRecoveryAsync(bound, reads);
            if (provider != "Sqlite") await VerifyReducedHistoryProjectionsAsync();

            async Task VerifyFullRecoveryAsync(ActorCore.BoundScope owner, ActorCore.IActorReads recoveryReads)
            {
                var nativeParkSelection = await VerifyRecoveryAsync(recoverable, nativeRoute, owner, recoveryReads);
                await VerifyRecoveryAsync(recoverableFlowchart, flowchartRoute, owner, recoveryReads, nativeParkSelection);
                await VerifyFailedStartRecoveryAsync(owner, recoveryReads);
                await VerifyRunAwaitingRetryAsync();
            }

            // #7620: a run that failed at its start has no state, so its start can only be delivered again.
            async Task VerifyFailedStartRecoveryAsync(ActorCore.BoundScope owner, ActorCore.IActorReads recoveryReads)
            {
                expressions.IsAvailable = false;
                using var start = await ExecuteAsync(failsAtStart.Identity.ArtifactId, new { });
                var actor = new ActorCore.ActorRef(Assert.IsType<string>(
                    (await start.Content.ReadFromJsonAsync<WorkflowExecutionStartDispatchView>(token))?.WorkflowExecutionId));
                var projected = new ProjectedRun(recoveryReads, owner, actor, failsAtStart.Identity.DefinitionId, ActorCore.History.Full);
                var park = await projected.ReadAsync(ActorCore.ActorStatus.Faulted, parked: true, token);
                expressions.IsAvailable = true;

                using var parked = await RequestRecoveryAsync(actor, HttpMethod.Get);
                var offered = await parked.Content.ReadFromJsonAsync<JsonElement>(token);
                Assert.True(offered.GetProperty("canRetry").GetBoolean());
                Assert.False(offered.TryGetProperty("canResume", out _));
                using var resumed = await RequestRecoveryAsync(actor, HttpMethod.Post, selection: park.Selection);
                Assert.Equal(HttpStatusCode.Conflict, resumed.StatusCode);
                using var retried = await RequestRecoveryAsync(actor, HttpMethod.Post, selection: park.Selection, retry: true);
                Assert.Equal(HttpStatusCode.Accepted, retried.StatusCode);
                await projected.ReadAsync(ActorCore.ActorStatus.Finished, parked: false, token);
            }

            async Task VerifyRunAwaitingRetryAsync()
            {
                using var start = await ExecuteAsync(retryable.Identity.ArtifactId, new { });
                var run = Assert.IsType<string>((await start.Content.ReadFromJsonAsync<WorkflowExecutionStartDispatchView>(token))?.WorkflowExecutionId);
                while (!(await ListRunIdsAsync("Running", needsAttention: true)).Contains(run)) await Task.Delay(40, token);
                await VerifyRetryAsync(run);
                await VerifyRetryOfSeveralRunsAsync(run);

                using var cancelled = await CancelAsync(run, manage: true);
                Assert.Equal(HttpStatusCode.OK, cancelled.StatusCode);
                Assert.DoesNotContain(run, await ListRunIdsAsync(null, needsAttention: true));
            }

            // The item fails again, so the run has a second attempt with an incident of its own.
            async Task VerifyRetryAsync(string run)
            {
                const string reason = "Repaired the item.";
                var failed = Assert.Single(await WaitingItemsAsync());
                var source = failed.GetProperty("activityExecutionId").GetString()!;
                var retry = new { token = failed.GetProperty("token").GetString(), operationId = "retry-1", reason };
                foreach (var _ in new[] { "retry", "the same retry sent twice" })
                {
                    using var retried = await SendAsync(HttpMethod.Post, "/recovery", retry);
                    Assert.Equal(HttpStatusCode.Accepted, retried.StatusCode);
                }
                JsonElement[] waiting;
                do waiting = await WaitingItemsAsync();
                while (waiting.Length == 0 || waiting[0].GetProperty("activityExecutionId").GetString() == source);
                var successor = waiting[0].GetProperty("activityExecutionId").GetString()!;

                var first = await ReadStepAsync(source, values: true);
                var resolved = Assert.Single(first.GetProperty("incidents").EnumerateArray());
                Assert.Equal(("Resolved", "OperatorRetry"), (resolved.GetProperty("status").GetString(),
                    resolved.GetProperty("resolutionOutcome").GetProperty("actionKind").GetString()));
                Assert.False(first.TryGetProperty("retry", out _));
                var second = await ReadStepAsync(successor, values: true);
                Assert.Equal("Open", Assert.Single(second.GetProperty("incidents").EnumerateArray()).GetProperty("status").GetString());
                Assert.Equal((2, source, reason), (second.GetProperty("retry").GetProperty("attempt").GetInt32(),
                    second.GetProperty("retry").GetProperty("activityExecutionId").GetString(), second.GetProperty("retry").GetProperty("reason").GetString()));
                Assert.DoesNotContain(reason, (await ReadStepAsync(successor, values: false)).GetRawText(), StringComparison.Ordinal);

                using var list = await SendAsync(HttpMethod.Get, "/activity-executions", values: true);
                var listed = await list.Content.ReadAsStringAsync(token);
                Assert.Contains("\"attempt\":2", listed, StringComparison.Ordinal);
                Assert.DoesNotContain(reason, listed, StringComparison.Ordinal);
                using var playback = await SendAsync(HttpMethod.Get, "/history/occurrences", subject: FixtureReadAuthorizer.Subject);
                Assert.Equal("complete", (await playback.Content.ReadFromJsonAsync<RuntimeHistoryOccurrencePageView>(token))?.State);

                var recorded = Assert.Single(audit.Items, item => item.Target == run && item.Category == AuditEventCategory.WorkflowOperation);
                Assert.Equal(("workflow-run.retry-activity", AuditEventOutcome.Success, "accepted"), (recorded.Action, recorded.Outcome, recorded.Actor));
                Assert.Equal((source, "retry-1"), (recorded.Detail["ActivityExecutionId"], recorded.Detail["OperationId"]));
                Assert.DoesNotContain(reason, recorded.Detail.Values);

                async Task<JsonElement[]> WaitingItemsAsync()
                {
                    using var response = await SendAsync(HttpMethod.Get, "/recovery");
                    var recovery = await response.Content.ReadFromJsonAsync<JsonElement>(token);
                    return recovery.TryGetProperty("activityRetries", out var items) ? [.. items.EnumerateArray()] : [];
                }

                async Task<JsonElement> ReadStepAsync(string step, bool values)
                {
                    using var response = await SendAsync(HttpMethod.Get, "/activity-executions/" + step, values: values);
                    Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                    return await response.Content.ReadFromJsonAsync<JsonElement>(token);
                }

                async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, object? body = null, bool values = false,
                    string subject = "accepted")
                {
                    using var request = new HttpRequestMessage(method, $"/runtime/workflows/instances/{run}{path}");
                    if (body is not null) request.Content = JsonContent.Create(body);
                    request.Headers.Add("X-Fixture-Subject", subject);
                    request.Headers.Add("X-Fixture-Tenant", Scope.Value);
                    foreach (var grant in new[] { "Manage", "Read", "Inspect" }) request.Headers.Add("X-Fixture-" + grant, "yes");
                    if (values) request.Headers.Add("X-Fixture-Inspect-Values", "yes");
                    return await http.SendAsync(request, token);
                }
            }

            async Task VerifyRetryOfSeveralRunsAsync(string run)
            {
                var before = await WaitingItemAsync();
                Assert.Equal([new(run, "Requested"), new("missing-run", "NotFound")], await RetryRunsAsync("all-1"));
                string? after;
                do after = await WaitingItemAsync();
                while (after is null || after == before);

                // The item failed again. Repeating the request doesn't retry it once more; a new request does.
                Assert.Equal(new(run, "Requested"), (await RetryRunsAsync("all-1"))[0]);
                var recorded = Assert.Single(audit.Items, item => item.Target == run && item.Detail.GetValueOrDefault("OperationId") == "all-1");
                Assert.Equal(before, recorded.Detail["ActivityExecutionId"]);
                Assert.Equal(after, await WaitingItemAsync());
                using var tooMany = await SendAsync(HttpMethod.Post, "retry", new { workflowExecutionIds = Enumerable.Range(0, 101).Select(i => "run-" + i), operationId = "all-2", reason = "Repaired." });
                Assert.Equal(HttpStatusCode.BadRequest, tooMany.StatusCode);

                async Task<EngineRunsRetry.RunView[]> RetryRunsAsync(string operationId)
                {
                    using var response = await SendAsync(HttpMethod.Post, "retry", new { workflowExecutionIds = new[] { run, "missing-run" }, operationId, reason = "Repaired." });
                    Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                    return (await response.Content.ReadFromJsonAsync<EngineRunsRetry.RunView[]>(token))!;
                }

                async Task<string?> WaitingItemAsync()
                {
                    using var response = await SendAsync(HttpMethod.Get, run + "/recovery");
                    var recovery = await response.Content.ReadFromJsonAsync<JsonElement>(token);
                    return recovery.TryGetProperty("activityRetries", out var items) ? items[0].GetProperty("activityExecutionId").GetString() : null;
                }

                async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, object? body = null)
                {
                    using var request = new HttpRequestMessage(method, "/runtime/workflows/instances/" + path);
                    if (body is not null) request.Content = JsonContent.Create(body);
                    request.Headers.Add("X-Fixture-Subject", "accepted");
                    request.Headers.Add("X-Fixture-Tenant", Scope.Value);
                    request.Headers.Add("X-Fixture-Manage", "yes");
                    return await http.SendAsync(request, token);
                }
            }

            async Task VerifyReducedHistoryProjectionsAsync()
            {
                var bound = EmbeddedActorTenant.Bind(Scope.Value);
                var reads = await shell.ReadAsync(token);
                var serving = app.Services.GetRequiredService<EngineServing>();
                var slot = WorkflowActivationSlotIdentity.Create(recoverable.Identity.DefinitionId, "default");
                var workflow = (serving.Find(slot) ?? throw new InvalidOperationException("The recovery workflow is not served.")).Workflow;
                var ingress = await shell.IngressAsync(token);
                foreach (var history in new[] { ActorCore.History.State, ActorCore.History.Minimal })
                {
                    expressions.IsAvailable = false;
                    var start = Elsa.Workflows.Engine.Model.WorkflowActors.WorkflowActor.Start(Elsa.Workflows.Engine.Model.NativeExecutionModel.Start(workflow) with { History = history });
                    var admission = await ingress.SendAsync(bound, new ActorCore.Target.Start(start), Guid.NewGuid().ToString("N"),
                        ActorCore.Kinds.Start, cancellationToken: token);
                    Assert.Equal(ActorCore.AdmissionOutcome.Accepted, admission.Outcome);
                    var actor = Assert.IsType<ActorCore.ActorRef>(admission.Actor);
                    var projected = new ProjectedRun(reads, bound, actor, recoverable.Identity.DefinitionId, history);
                    await projected.ReadAsync(ActorCore.ActorStatus.Running, parked: false, token);

                    using var fault = await http.PostAsync("/fixture/workflows/" + nativeRoute, null, token);
                    var park = await projected.ReadAsync(ActorCore.ActorStatus.Faulted, parked: true, token);
                    expressions.IsAvailable = true;
                    using var recovery = await RequestRecoveryAsync(actor, HttpMethod.Post, selection: park.Selection);
                    Assert.Equal(HttpStatusCode.Accepted, recovery.StatusCode);
                    await projected.ReadAsync(ActorCore.ActorStatus.Running, parked: false, token);

                    using var completed = await http.PostAsync("/fixture/workflows/" + nativeRoute, null, token);
                    Assert.Equal(HttpStatusCode.OK, completed.StatusCode);
                    await projected.ReadAsync(ActorCore.ActorStatus.Finished, parked: false, token);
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
                var envelope = EngineStartIdempotency.OperationId(Scope.Value, flowchart.Identity.ArtifactId, key);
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
                var scope = EmbeddedActorTenant.Bind(Scope.Value);
                var read = await shell.ReadAsync(token);
                var runtimeTables = stores.GetRequiredService<RuntimeDbContext>();
                var pinRead = stores.GetRequiredService<IRuntimeExecutablePinStore>();
                var initial = await DurableRowCountAsync();
                var pinTail = await pinRead.ReadOpenTailAsync(Scope, token);

                using var wrongTenant = await ExecuteAsync(pure.Identity.ArtifactId, new { }, tenant: "different-tenant");
                Assert.Equal(HttpStatusCode.NotFound, wrongTenant.StatusCode);
                var volatileResult = await InlineAsync(pure, HttpStatusCode.OK, "Volatile");
                Assert.Equal("Finished", volatileResult.ActorStatus);
                Assert.Equal(nameof(WorkflowExecutionCommandDispatchStatus.Accepted), volatileResult.CommandDispatchStatus);
                Assert.Null(volatileResult.WorkflowExecutionId);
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
                Assert.False(await runtimeTables.EngineExecutablePins.AnyAsync(token));

                var promoted = await InlineAsync(slow, HttpStatusCode.OK, "Committed");
                Assert.Equal("Running", promoted.ActorStatus);
                var actor = new ActorCore.ActorRef(Assert.IsType<string>(promoted.WorkflowExecutionId));
                var row = Assert.IsType<ActorCore.ActorView>(await read.GetAsync(scope, actor, token));
                Assert.Equal(promoted.SourceReferenceId, Elsa.Workflows.Engine.Model.WorkflowActors.WorkflowActor.DescribeRun(row.Header)?.PublishedStart?.SourceReferenceId);
                using (var response = await ReadRunAsync(actor.Id))
                {
                    Assert.True(response.StatusCode == HttpStatusCode.OK, $"Committed run read returned {response.StatusCode}: {await response.Content.ReadAsStringAsync(token)}");
                    var details = Assert.IsType<WorkflowInstanceDetailsView>(await response.Content.ReadFromJsonAsync<WorkflowInstanceDetailsView>(token));
                    Assert.Equal(nameof(PersistenceMode.Ephemeral), details.PersistenceMode);
                    Assert.Equal("boundary-level", details.InspectionGranularity);
                }
                // The activation's open protection row covers the promoted start (#6350): no pin, and the material stays rooted.
                Assert.False(await runtimeTables.IsPinnedAsync(slow.Identity.ArtifactId, token));
                Assert.True(await runtimeTables.IsHeldAsync(slow.Identity.ArtifactId, token));
                while ((row = (await read.GetAsync(scope, actor, token))!).Header.Status == ActorCore.ActorStatus.Running)
                    await Task.Delay(25, token);
                Assert.Equal(ActorCore.ActorStatus.Finished, row.Header.Status);
                var data = await Assert.IsAssignableFrom<Contract.IActorTerminalOutputReads>(read).ReadTerminalOutputAsync(scope, actor,
                    row.Header.EndedAt!.Value, includeValues: true, cancellationToken: token);
                using var output = JsonDocument.Parse(Assert.IsType<byte[]>(data?.Values));
                Assert.Equal("flowchart finished", output.RootElement.GetProperty("message").GetString());

                var parked = await InlineAsync(initialFault, HttpStatusCode.OK, "Committed");
                Assert.Equal("Faulted", parked.ActorStatus);
                Assert.Equal(nameof(WorkflowExecutionCommandDispatchStatus.AcceptedButFaulted), parked.CommandDispatchStatus);
                var parkedActor = new ActorCore.ActorRef(Assert.IsType<string>(parked.WorkflowExecutionId));
                Assert.True(await read.GetAsync(scope, parkedActor, token) is { Header: { Status: ActorCore.ActorStatus.Faulted, EndedAt: null } });
                Assert.False(await runtimeTables.IsPinnedAsync(initialFault.Identity.ArtifactId, token));
                Assert.True(await runtimeTables.IsHeldAsync(initialFault.Identity.ArtifactId, token));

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

            async Task SeedRecordedValueAsync(ActorCore.ActorRef actor, ActorCore.BoundScope owner)
            {
                await using System.Data.Common.DbConnection db = directory is null
                    ? ServerTestDatabase.Connect(foundation)
                    : new SqliteConnection(new SqliteConnectionStringBuilder
                        { DataSource = Path.Combine(directory, "foundation.db"), Pooling = false }.ToString());
                await db.OpenAsync(token);
                await using var tx = await db.BeginTransactionAsync(token);
                await using var command = db.CreateCommand();
                command.Transaction = tx;
                command.CommandText = """
                    INSERT INTO "elsa_engine_recorded_value" ("Tenant", "Reference", "Revision", "Ordinal", "Kind", "Key", "ActivityExecution",
                        "RecordedAt", "Status", "Size", "ExpiresAt", "Payload")
                    SELECT "Tenant", "Reference", 1, 1, 0, 'fixture-input', 'fixture-step', "SortAt", 0, 3, NULL, @payload
                    FROM "elsa_engine_actor_list" WHERE "Tenant" = @tenant AND "Reference" = @reference
                    """;
                foreach (var (name, value) in new (string, object)[]
                    { ("tenant", owner.Tenant), ("reference", actor.Id), ("payload", "110"u8.ToArray()) })
                {
                    var parameter = command.CreateParameter();
                    (parameter.ParameterName, parameter.Value) = (name, value);
                    command.Parameters.Add(parameter);
                }
                Assert.Equal(1, await command.ExecuteNonQueryAsync(token));
                await tx.CommitAsync(token);
            }

            async Task<string?> BirthExecutableAsync(string reference)
            {
                await using System.Data.Common.DbConnection db = directory is null
                    ? ServerTestDatabase.Connect(foundation)
                    : new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = Path.Combine(directory, "foundation.db"), Pooling = false }.ToString());
                await db.OpenAsync(token);
                await using var command = db.CreateCommand();
                command.CommandText = "SELECT \"Executable\" FROM \"elsa_engine_root\" WHERE \"Reference\" = @reference";
                var parameter = command.CreateParameter();
                (parameter.ParameterName, parameter.Value) = ("reference", reference);
                command.Parameters.Add(parameter);
                return await command.ExecuteScalarAsync(token) as string;
            }

            async Task<long> DurableRowCountAsync(bool birthsOnly = false)
            {
                await using System.Data.Common.DbConnection db = directory is null
                    ? ServerTestDatabase.Connect(foundation)
                    : new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = Path.Combine(directory, "foundation.db"), Pooling = false }.ToString());
                await db.OpenAsync(token);
                await using var command = db.CreateCommand();
                command.CommandText = birthsOnly ? "SELECT count(*) FROM \"elsa_engine_root\"" : """
                    SELECT (SELECT count(*) FROM "elsa_engine_actor") + (SELECT count(*) FROM "elsa_engine_root")
                       + (SELECT count(*) FROM "elsa_engine_start_receipt") + (SELECT count(*) FROM "elsa_engine_prepared_start")
                       + (SELECT count(*) FROM "elsa_engine_journal")
                    """;
                return Convert.ToInt64(await command.ExecuteScalarAsync(token));
            }

            async Task<string> VerifyRecoveryAsync(WorkflowExecutable executable, string path,
                ActorCore.BoundScope bound, ActorCore.IActorReads reads, string? otherSelection = null)
            {
                // Both labels are fixed test phases. Never record URLs or actor references.
                var phase = otherSelection is null ? "native-recovery" : "flowchart-recovery";
                timing?.Mark($"{phase}/execute");
                expressions.IsAvailable = false;
                using var start = await ExecuteAsync(executable.Identity.ArtifactId, new { });
                Assert.Equal(HttpStatusCode.OK, start.StatusCode);
                var receipt = Assert.IsType<WorkflowExecutionStartDispatchView>(await start.Content.ReadFromJsonAsync<WorkflowExecutionStartDispatchView>(token));
                var actor = new ActorCore.ActorRef(Assert.IsType<string>(receipt.WorkflowExecutionId));
                var projected = new ProjectedRun(reads, bound, actor, executable.Identity.DefinitionId, ActorCore.History.Full);
                timing?.Mark($"{phase}/initial-projection");
                await projected.ReadAsync(ActorCore.ActorStatus.Running, parked: false, token);
                var waitRoute = "/fixture/workflows/" + path;
                timing?.Mark($"{phase}/faulting-post");
                using var first = await http.PostAsync(waitRoute, null, token);
                timing?.Mark($"{phase}/parked-projection");
                var park = await projected.ReadAsync(ActorCore.ActorStatus.Faulted, parked: true, token);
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
                Assert.True(status.GetProperty("canResume").GetBoolean());
                Assert.Contains(actor.Id, await ListRunIdsAsync("Faulted", needsAttention: true));
                var selected = Assert.IsType<string>(park.Selection);
                if (otherSelection is null)
                {
                    timing?.Mark($"{phase}/recorded-value-fixture");
                    await SeedRecordedValueAsync(actor, bound);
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
                bool ReadsAudited() => audit.Items.Any(item => item.Actor == "park-reader" && item.Target == actor.Id);
                Assert.False(ReadsAudited());
                using var sensitiveEvidence = await InspectParkAsync(values: true);
                Assert.Equal(HttpStatusCode.OK, sensitiveEvidence.StatusCode);
                Assert.True(ReadsAudited());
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
                    var ingress = await app.Services.GetRequiredService<EngineShellStorage>().OpenOperatorsAsync(
                        (scope, target, kind) => scope.Tenant == bound.Tenant && target == actor && kind == ActorCore.Kinds.Recover,
                        token);
                    await using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
                        { DataSource = pathToFoundation, Pooling = false }.ToString());
                    await connection.OpenAsync(token);
                    await using var competingWriter = connection.BeginTransaction(deferred: false);
                    var refused = await ingress.SendAsync(bound, new ActorCore.Target.Ref(actor), "fixture-writer-held", ActorCore.Kinds.Recover,
                        JsonSerializer.Serialize(new ActorCore.OperatorCommand(selected, ExpectedTarget: actor)), cancellationToken: token);
                    Assert.Equal(ActorCore.AdmissionOutcome.Refused, refused.Outcome);
                    Assert.Equal(ActorCore.RefusalReason.NodeBusy, refused.Reason);
                    Assert.Equal(TimeSpan.FromSeconds(1), refused.RetryAfter);
                }

                timing?.Mark($"{phase}/first-recover");
                using var accepted = await RecoveryAsync(HttpMethod.Post, selection: selected);
                Assert.Equal(HttpStatusCode.Accepted, accepted.StatusCode);
                await projected.ReadAsync(ActorCore.ActorStatus.Running, parked: false, token);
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
                var ended = await projected.ReadAsync(ActorCore.ActorStatus.Finished, parked: false, token);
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

            async Task<HttpResponseMessage> RequestRecoveryAsync(ActorCore.ActorRef actor, HttpMethod method, bool manage = true,
                string? tenant = null, string? selection = null, string subject = "accepted", bool retry = false)
            {
                using var request = new HttpRequestMessage(method, $"/runtime/workflows/instances/{actor.Id}/recovery");
                if (method == HttpMethod.Post)
                    request.Content = retry ? JsonContent.Create(new { mode = "Retry", retryToken = selection }) : JsonContent.Create(new { token = selection });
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
                ActorCore.ActorView? actor;
                do
                {
                    await Task.Delay(50, token);
                    actor = await reads.GetAsync(bound, new(Assert.IsType<string>(receipt.WorkflowExecutionId)), token);
                } while (actor is null);
                Assert.Equal(ActorCore.ActorStatus.Running, actor.Header.Status);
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
                Assert.Equal(ActorCore.ActorStatus.Running, (await reads.GetAsync(bound, new(running), token))?.Header.Status);
                await VerifyUnconfirmedCancellationAsync(running);

                // This subject may manage a live run but not a Cancelled one: the policy is asked before the Terminate only.
                using var cancelled = await CancelAsync(running, manage: true, subject: "deny-terminal-purge");
                Assert.True(cancelled.StatusCode == HttpStatusCode.OK, await cancelled.Content.ReadAsStringAsync(token));
                Assert.Equal("no-store", cancelled.Headers.CacheControl?.ToString());
                Assert.Equal(new EngineRunCancellation.CancellationView(running, "Cancelled"),
                    await cancelled.Content.ReadFromJsonAsync<EngineRunCancellation.CancellationView>(token));
                Assert.Equal(ActorCore.ActorStatus.Cancelled, (await reads.GetAsync(bound, new(running), token))?.Header.Status);
                using var repeated = await CancelAsync(running, manage: true);
                Assert.Equal(HttpStatusCode.OK, repeated.StatusCode);
                using var deniedEnded = await CancelAsync(running, manage: true, subject: "deny-terminal-purge");
                Assert.Equal(HttpStatusCode.NotFound, deniedEnded.StatusCode);

                using var completedRun = await CancelAsync(ended, manage: true);
                Assert.Equal(HttpStatusCode.Conflict, completedRun.StatusCode);
                Assert.Contains("already ended", await completedRun.Content.ReadAsStringAsync(token), StringComparison.Ordinal);
                Assert.Equal(ActorCore.ActorStatus.Finished, (await reads.GetAsync(bound, new(ended), token))?.Header.Status);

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

            async Task<string[]> ListRunIdsAsync(string? status, bool needsAttention = false)
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, $"/runtime/workflows/instances/page?status={status}&needsAttention={needsAttention}");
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
                terminates.Answer(_ => ValueTask.FromResult(new ActorCore.Reply(null, null, Error: "timeout")));
                await ExpectAsync(HttpStatusCode.ServiceUnavailable, EngineRunCancellation.UnsettledDetail, requests: 1);
                // A deletion terminates the run first.
                using (var deletion = await DeleteAsync(running, manage: true))
                    Assert.Equal(HttpStatusCode.ServiceUnavailable, deletion.StatusCode);

                // Every Terminate meets a selection another operation moved on, so the attempts run out while the run still runs.
                terminates.Answer(_ => ValueTask.FromResult(new ActorCore.Reply(null, null, Error: "stale selection")));
                await ExpectAsync(HttpStatusCode.ServiceUnavailable, EngineRunCancellation.ChangedDetail, requests: 3);

                // The foundation refuses a request it cannot hold a reply for, before admitting it: a definite refusal.
                terminates.Answer(_ => ValueTask.FromResult(new ActorCore.Reply(null, null, Error: "operator reply capacity")));
                await ExpectAsync(HttpStatusCode.Conflict, "could not be cancelled yet", requests: 1);

                // The 5 s budget runs on the real clock. Like the rest of the Cancel verification, it runs only in the standard rows.
                timing?.Mark("cancellation/reply-budget");
                terminates.Answer(async cancel => { await Task.Delay(Timeout.Infinite, cancel); throw new UnreachableException(); });
                await ExpectAsync(HttpStatusCode.ServiceUnavailable, EngineRunCancellation.UnsettledDetail, requests: 1);
                terminates.Answer(null);

                async Task ExpectAsync(HttpStatusCode status, string detail, int requests)
                {
                    var before = terminates.Requests;
                    using var response = await CancelAsync(running, manage: true);
                    var body = await response.Content.ReadAsStringAsync(token);
                    Assert.True(response.StatusCode == status, body);
                    Assert.Contains(detail, body, StringComparison.Ordinal);
                    Assert.Equal(requests, terminates.Requests - before);
                    Assert.Equal(ActorCore.ActorStatus.Running, (await reads.GetAsync(bound, new(running), token))?.Header.Status);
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
                var actor = new ActorCore.ActorRef(Assert.IsType<string>(receipt.WorkflowExecutionId));
                ActorCore.ActorView? view;
                do
                {
                    await Task.Delay(50, token);
                    view = await reads.GetAsync(bound, actor, token);
                } while (view is null || view.Header.Status == ActorCore.ActorStatus.Running);
                Assert.Equal(ActorCore.ActorStatus.Finished, view.Header.Status);
                var selection = Assert.IsType<EngineExecutableSelection>(EngineExecutableSelection.Read(view.Header.Type, view.Header.TypeData));
                Assert.Equal(source.Identity.DefinitionId, selection.Definition);
                Assert.Equal(material, selection.Executable);
                var run = Elsa.Workflows.Engine.Model.WorkflowActors.WorkflowActor.DescribeRun(view.Header);
                Assert.Equal("accepted", run?.PublishedStart?.SubjectId);
                Assert.Equal(receipt.SourceReferenceId, run?.PublishedStart?.SourceReferenceId);
                var output = await Assert.IsAssignableFrom<Contract.IActorTerminalOutputReads>(reads).ReadTerminalOutputAsync(bound, actor,
                    view.Header.EndedAt!.Value, includeValues: true, cancellationToken: token);
                using var document = JsonDocument.Parse(output!.Values!);
                Assert.Equal(message, document.RootElement.GetProperty("message").GetString());
                if (seed is not null) Assert.Equal(seed, document.RootElement.GetProperty("seed").GetString());
                return actor.Id;
            }

            async Task VerifyHeldEphemeralTestsAsync()
            {
                var immediate = HeldExecutable("held-immediate", HeldResponse());
                var blocked = HeldExecutable("held-blocked", Node("script", Types.RunJavaScript, [Literal("Script", "return 1;", "String")]), HeldResponse());
                var replyFirst = HeldExecutable("held-reply-first", HeldResponse(),
                    Node("wait", Types.Delay, [Literal("Duration", "00:00:01", "TimeSpan")]),
                    Node("script", Types.RunJavaScript, [Literal("Script", BlockingScript.AfterReplySource, "String")]));
                var waitsForRetry = WithIncidentStrategy(HeldExecutable("held-waits-for-retry", HeldResponse()), IncidentStrategyBuiltIns.WaitForRetryReference);
                await materials.SaveAsync(waitsForRetry, token);
                await materials.SaveAsync(immediate, token);
                await materials.SaveAsync(blocked, token);
                await materials.SaveAsync(replyFirst, token);
                await using var authoring = await scopes.CreateAsyncScopeAsync(Scope);
                var services = authoring.ServiceProvider;
                var dispatcher = services.GetRequiredService<IWorkflowDirectTestRunDispatcher>();
                var production = app.Services.GetRequiredService<EngineRuns>();
                var scopeStore = services.GetRequiredService<IWorkflowTestScopeStore>();
                var durableBefore = await DurableRowCountAsync();
                var unsaved = await DispatchAsync((await PrepareAsync(waitsForRetry)).Request, TimeSpan.FromSeconds(5));
                Assert.Contains("'Wait for retry' needs a saved run", unsaved.CommandDispatch.Reason, StringComparison.Ordinal);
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

                await CheckImmediateAsync(await StartPreparedAsync(prepared, TimeSpan.FromSeconds(5)));

                pinBoundary.BeforeTestAdmission = (_, _) => ValueTask.FromException(new InvalidDataException("Refuse this exact fixture root pin."));
                try
                {
                    var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    scopeAdmission.Settling = (_, state, deadline) =>
                    {
                        Assert.Equal(WorkflowTestRunInlineState.Refused, state);
                        entered.TrySetResult();
                        return release.Task.WaitAsync(deadline);
                    };
                    var refusedStart = await PrepareAsync(immediate);
                    var waiting = StartPreparedAsync(refusedStart, TimeSpan.FromSeconds(10));
                    try
                    {
                        await entered.Task.WaitAsync(TimeSpan.FromSeconds(4), token);
                        Assert.Equal(WorkflowTestRunInlineState.Pending, (await scopeStore.FindAsync(refusedStart.Test.ScopeId, token))?.InlineStart);
                        Assert.False(waiting.IsCompleted);
                    }
                    finally
                    {
                        scopeAdmission.Settling = null;
                        release.TrySetResult();
                    }
                    var refused = await waiting.WaitAsync(TimeSpan.FromSeconds(5), token);
                    Assert.Equal(WorkflowExecutionCommandDispatchStatus.Rejected, refused.Dispatch.CommandDispatch.Status);
                    Assert.Null(refused.Dispatch.TestRunHeldReply);
                    Assert.Equal(WorkflowTestRunInlineState.Refused, (await scopeStore.FindAsync(refused.Test.ScopeId, token))?.InlineStart);

                    scopeAdmission.Settling = (_, _, _) => Task.FromException(new TimeoutException("Scope settlement is unavailable."));
                    var uncertain = await StartAsync(immediate, TimeSpan.FromSeconds(5));
                    Assert.Equal(WorkflowExecutionCommandDispatchStatus.Deferred, uncertain.Dispatch.CommandDispatch.Status);
                    Assert.Null(uncertain.Dispatch.TestRunHeldReply);
                    Assert.Equal(WorkflowTestRunInlineState.Pending, (await scopeStore.FindAsync(uncertain.Test.ScopeId, token))?.InlineStart);
                }
                finally
                {
                    scopeAdmission.Settling = null;
                    pinBoundary.BeforeTestAdmission = null;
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
                await RequireEndedAsync(finished.Test, finished.Source);
                Assert.Equal(1, scripts.Calls);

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
                    Assert.Equal(WorkflowExecutionCommandDispatchStatus.Deferred, live.Dispatch.CommandDispatch.Status);
                    Assert.Equal(WorkflowTestRunInlineState.Pending, (await scopeStore.FindAsync(live.Test.ScopeId, token))?.InlineStart);
                }
                finally { scripts.AfterReply.Released.TrySetResult(); }
                var answered = await answering;
                await RequireEndedAsync(answered.Test, answered.Source);
                Assert.Equal(2, scripts.Calls);

                var (fenced, _, _) = await PrepareAsync(immediate);
                var attempts = services.GetRequiredService<IWorkflowTestScopeAdmissionStore>();
                var previous = Guid.NewGuid();
                var current = Guid.NewGuid();
                Assert.True(await attempts.BeginHeldInlineStartAsync(fenced, previous, () => DateTimeOffset.UtcNow, token));
                Assert.True(await attempts.SettleHeldInlineStartAsync(fenced, previous, null, token));
                Assert.True(await attempts.BeginHeldInlineStartAsync(fenced, current, () => DateTimeOffset.UtcNow, token));
                Assert.False(await attempts.SettleHeldInlineStartAsync(fenced, previous, null, token));
                Assert.False(await attempts.SettleHeldInlineStartAsync(fenced, previous, WorkflowTestRunInlineState.Refused, token));
                Assert.Equal(current, (await scopeStore.FindAsync(fenced.ScopeId, token))?.HeldInlineAttempt);
                Assert.True(await attempts.SettleHeldInlineStartAsync(fenced, current, null, token));

                async Task CheckImmediateAsync((WorkflowTestScope Test, WorkflowExecutableSourceReference Source, WorkflowExecutionStartDispatchResult Dispatch) first)
                {
                    var reply = Assert.IsType<WorkflowTestRunHeldReply>(first.Dispatch.TestRunHeldReply);
                    Assert.Equal(201, reply.Payload.GetProperty("StatusCode").GetInt32());
                    Assert.Equal("held-ephemeral-owner", reply.Payload.GetProperty("Body").GetString());
                    Assert.True(reply.OwnerAccepted);
                    Assert.Equal(first.Dispatch.WorkflowExecutionId, reply.Payload.GetProperty("Headers").GetProperty("x-elsa-workflow-instance-id")[0].GetString());
                    Assert.True((await production.GetAsync(new(first.Dispatch.WorkflowExecutionId), token)).Missing);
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
                        Path = "/held/entry", Method = "POST",
                        Headers = new Dictionary<string, string>(), Query = new Dictionary<string, string>(), RouteValues = new Dictionary<string, string>()
                    }, Elsa.Serialization.Core.JsonBaseline.Options)); // The message of an HTTP request, as the module writes it.

                async Task RequireEndedAsync(WorkflowTestScope test, WorkflowExecutableSourceReference source)
                {
                    await using var recovered = await scopes.CreateAsyncScopeAsync(Scope);
                    var recovery = recovered.ServiceProvider;
                    var store = recovery.GetRequiredService<IWorkflowTestScopeStore>();
                    var observer = recovery.GetRequiredService<IWorkflowDirectTestRunDispatcher>();
                    while (await store.FindAsync(test.ScopeId, token) is not { IsolatedActor: not null } stored ||
                        await observer.ObserveAsync(stored, source, token) != WorkflowDirectTestRunObservation.Ended)
                        await Task.Delay(40, token);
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
                var computed = AttachedParent("attach-computed", original, logicalDefinition, waitFirst: true, computed: true);
                var terminating = AttachedParent("attach-stop", longChild);
                var detached = AttachedParent("attach-refuse-detached", original, logicalDefinition, detached: true);
                var invalidInputs = AttachedParent("attach-refuse-input", original, logicalDefinition, dynamicInputs: true);
                foreach (var artifact in new[] { original, replacement, longChild, immediate, delayed, computed, terminating, detached, invalidInputs })
                    await materials.SaveAsync(artifact, token);
                await PublishAsync(PublishedAs(original, logicalDefinition, "1"), "default");
                await PublishAsync(longChild, "default");

                var isolated = app.Services.GetRequiredService<EngineTestRuns>().Reads;
                var production = app.Services.GetRequiredService<EngineRuns>();
                await using var authoring = await scopes.CreateAsyncScopeAsync(Scope);
                var services = authoring.ServiceProvider;
                var scopeStore = services.GetRequiredService<IWorkflowTestScopeStore>();
                var pins = services.GetRequiredService<IRuntimeExecutablePinStore>();

                var (first, firstActor) = await StartAsync(immediate);
                var firstChild = await FindChildAsync(first, firstActor, original, logicalDefinition);
                await ExpectCompletionAsync(firstActor, firstChild, "original-default");

                // Both parents wait at their gate while the child is republished. A fixed target keeps the version it was pinned to,
                // and a computed target starts the version that is published when its step runs.
                var (held, heldActor) = await StartAsync(delayed);
                var (computedTest, computedActor) = await StartAsync(computed,
                    new Dictionary<string, object?> { ["target"] = logicalDefinition });
                var gate = await WaitForGateAsync(held, heldActor);
                var computedGate = await WaitForGateAsync(computedTest, computedActor);
                await PublishAsync(PublishedAs(replacement, logicalDefinition, "2"), "default", expectedRevision: 1);
                await OpenGateAsync(held, heldActor, gate);
                await OpenGateAsync(computedTest, computedActor, computedGate);
                var pinnedChild = await FindChildAsync(held, heldActor, original, logicalDefinition);
                await ExpectCompletionAsync(heldActor, pinnedChild, "original-default");
                var computedChild = await FindChildAsync(computedTest, computedActor, replacement, logicalDefinition);
                await ExpectCompletionAsync(computedActor, computedChild, "replacement");

                var (stopped, stoppedActor) = await StartAsync(terminating);
                var runningChild = await FindChildAsync(stopped, stoppedActor, longChild);
                Assert.Equal(ActorCore.ActorStatus.Running, (await isolated.GetAsync(runningChild, token)).Run?.View.Header.Status);
                await scopeStore.CloseAsync(new(stopped.ScopeId, WorkflowTestScopeCloseReason.ExplicitTeardown, DateTimeOffset.UtcNow), token);
                await services.GetRequiredService<IWorkflowDirectTestRunDispatcher>().RequestStopAsync(stopped, stoppedActor.Id, token);
                while ((await isolated.GetAsync(runningChild, token)).Run?.View.Header.Status == ActorCore.ActorStatus.Running)
                    await Task.Delay(35, token);
                Assert.Equal(ActorCore.ActorStatus.Cancelled, (await isolated.GetAsync(runningChild, token)).Run?.View.Header.Status);
                Assert.Equal(stoppedActor.Id, (await scopeStore.FindAsync(stopped.ScopeId, token))?.IsolatedActor?.ActorReference);

                await ExpectNoChildAsync(detached, "dispatch.test.detached");
                await ExpectNoChildAsync(invalidInputs, "dispatch.test.invalid-input",
                    new Dictionary<string, object?> { ["childInputs"] = new Dictionary<string, int> { ["message"] = 42 } });

                var provider = app.Services.GetRequiredService<EngineShellStorage>();
                var retirement = new EngineDirectTestRunRetirement(isolated.Tenant, await shell.ReadAsync(token), provider.OpenOperatorsAsync,
                    new FakeTimeProvider(DateTimeOffset.UtcNow.AddMinutes(31)), app.Services.GetRequiredService<ILogger<EngineDirectTestRunRetirement>>());
                while (!(await isolated.GetAsync(runningChild, token)).Missing)
                {
                    await retirement.SweepPageAsync(null, token);
                    await Task.Delay(80, token);
                }
                while (await services.GetRequiredService<RuntimeDbContext>().IsPinnedAsync(longChild.Identity.ArtifactId, token))
                    await Task.Delay(80, token);

                async Task<string> WaitForGateAsync(WorkflowTestScope test, ActorCore.ActorRef root)
                {
                    var control = services.GetRequiredService<IWorkflowTestRunWaitControl>();
                    WorkflowTestRunActiveWait? wait;
                    while ((wait = (await control.ReadAsync(test, root.Id, token)).SingleOrDefault()) is null)
                        await Task.Delay(35, token);
                    return wait.WaitId;
                }

                async Task OpenGateAsync(WorkflowTestScope test, ActorCore.ActorRef root, string wait)
                {
                    var digest = TestRunDeliveryReceipt.Digest(null);
                    var delivery = new TestRunDeliveryReceipt(test.ScopeId, Guid.NewGuid().ToString("D"), wait, digest, digest);
                    Assert.Equal("Delivered", await services.GetRequiredService<IWorkflowTestRunWaitControl>()
                        .DeliverAsync(test, root.Id, delivery, null, token));
                }

                async Task ExpectNoChildAsync(WorkflowExecutable executable, string code, IReadOnlyDictionary<string, object?>? inputs = null)
                {
                    var births = await DurableRowCountAsync(birthsOnly: true);
                    var (_, _, receipt) = await SubmitEphemeralTestAsync(services, executable, inputs);
                    Assert.Equal(WorkflowExecutionCommandDispatchStatus.AcceptedButFaulted, receipt.CommandDispatch.Status);
                    var root = new ActorCore.ActorRef(Assert.IsType<string>(receipt.WorkflowExecutionId));
                    Assert.Equal(code, (await isolated.GetAsync(root, token)).Run?.Run.SubStatus);
                    Assert.Equal(births + 1, await DurableRowCountAsync(birthsOnly: true));
                }

                async Task<(WorkflowTestScope Scope, ActorCore.ActorRef Root)> StartAsync(WorkflowExecutable executable,
                    IReadOnlyDictionary<string, object?>? inputs = null)
                {
                    var (test, _, started) = await SubmitReadyEphemeralTestAsync(services, executable, inputs);
                    Assert.True(started.CommandDispatch.Status == WorkflowExecutionCommandDispatchStatus.Accepted, started.CommandDispatch.Reason);
                    var actor = new ActorCore.ActorRef(Assert.IsType<string>(started.WorkflowExecutionId));
                    Assert.Equal(actor.Id, (await scopeStore.FindAsync(test.ScopeId, token))?.IsolatedActor?.ActorReference);
                    Assert.True((await production.GetAsync(actor, token)).Missing);
                    return (test, actor);
                }

                async Task<ActorCore.ActorRef> FindChildAsync(WorkflowTestScope test, ActorCore.ActorRef parent, WorkflowExecutable selected,
                    string? logicalDefinition = null)
                {
                    while (true)
                    {
                        var through = Assert.IsType<string>(await pins.ReadOpenTailAsync(Scope, token));
                        var page = await pins.ListOpenAsync(Scope, null, through, 32, token);
                        var found = new List<ActorCore.ActorRef>();
                        foreach (var pin in page.Items.Where(pin => pin.IsolatedTenant == isolated.Tenant.Tenant && pin.Executable == selected.Identity))
                        {
                            var actor = new ActorCore.ActorRef(pin.ActorReference);
                            if ((await isolated.GetAsync(actor, token)).Run is not { } run || run.View.Header.Parent != parent) continue;
                            Assert.Equal(test.ScopeId, run.Run.TestStart?.ScopeId);
                            Assert.Equal(parent.Id, run.Run.TestStart?.RootActor);
                            Assert.Equal(logicalDefinition ?? selected.Identity.DefinitionId, run.Run.Definition);
                            Assert.True((await production.GetAsync(actor, token)).Missing);
                            found.Add(actor);
                        }
                        if (found.Count != 0) return Assert.Single(found);
                        await Task.Delay(35, token);
                    }
                }

                async Task ExpectCompletionAsync(ActorCore.ActorRef parent, ActorCore.ActorRef child, string selection)
                {
                    while ((await isolated.GetAsync(parent, token)).Run?.View.Header.Status == ActorCore.ActorStatus.Running)
                        await Task.Delay(35, token);
                    Assert.Equal(ActorCore.ActorStatus.Finished, (await isolated.GetAsync(parent, token)).Run?.View.Header.Status);
                    var ended = Assert.IsType<long>((await isolated.GetAsync(child, token)).Run?.View.Header.EndedAt);
                    var output = await isolated.ReadTerminalOutputAsync(child, ended, includeValues: true, token);
                    using var values = JsonDocument.Parse(Assert.IsType<byte[]>(output?.Values));
                    Assert.Equal(selection, values.RootElement.GetProperty("selection").GetString());
                    using var sameTenant = await ReadChildAsync(child, Scope.Value);
                    Assert.Equal(HttpStatusCode.OK, sameTenant.StatusCode);
                    using var otherTenant = await ReadChildAsync(child, "other-tenant");
                    Assert.Equal(HttpStatusCode.NotFound, otherTenant.StatusCode);
                }

                async Task<HttpResponseMessage> ReadChildAsync(ActorCore.ActorRef child, string tenant)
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

            async Task VerifyEphemeralTestAsync(WorkflowExecutable executable, string sourceKind = WorkflowDraftSource)
            {
                var isolated = app.Services.GetRequiredService<EngineTestRuns>().Reads;
                var production = app.Services.GetRequiredService<EngineRuns>();
                await using var authoring = await scopes.CreateAsyncScopeAsync(Scope);
                var author = authoring.ServiceProvider;
                var scopeStore = author.GetRequiredService<IWorkflowTestScopeStore>();
                var (test, source, receipt) = await SubmitReadyEphemeralTestAsync(author, executable, sourceKind: sourceKind);
                Assert.True(receipt.CommandDispatch.Status == WorkflowExecutionCommandDispatchStatus.Accepted, receipt.CommandDispatch.Reason);
                Assert.Equal(source.SourceReferenceId, receipt.PinnedSource?.SourceReferenceId);
                var durable = Assert.IsType<WorkflowTestScopeRecord>(await scopeStore.FindAsync(test.ScopeId, token));
                var actor = new ActorCore.ActorRef(receipt.WorkflowExecutionId);
                Assert.Equal(actor.Id, durable.IsolatedActor?.ActorReference);
                Assert.True((await production.GetAsync(actor, token)).Missing);
                var read = (await isolated.GetAsync(actor, token)).Run;
                while (read is null) // A queued root is accepted before its first commit is readable.
                {
                    await Task.Delay(35, token);
                    read = (await isolated.GetAsync(actor, token)).Run;
                }
                Assert.Equal(test.ScopeId, read.Value.Run.TestStart?.ScopeId);
                Assert.Equal(!IPublishedActivityTestRunReader.IsActivitySource(sourceKind), read.Value.Run.Ephemeral);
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
                    if (restored.InlineStart == WorkflowTestRunInlineState.Refused) break;
                    await Task.Delay(40, settle.Token);
                } while (true);
                Assert.Equal(WorkflowTestScopeState.Closed, restored.State);
                Assert.Null(restored.IsolatedActor);
                var source = Assert.IsType<WorkflowExecutableSourceReference>(await recoveredServices
                    .GetRequiredService<IWorkflowExecutableSourceReferenceStore>().FindAsync(test.ScopeId, token));
                Assert.Equal(WorkflowDirectTestRunObservation.Refused, await recoveredServices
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
                    Assert.Equal(WorkflowTestRunInlineState.Refused, outcome);
                    entered.TrySetResult();
                    return release.Task.WaitAsync(budget);
                };
                pinBoundary.BeforeTestAdmission = (_, _) => ValueTask.FromException(new InvalidDataException("Refuse this exact fixture root pin."));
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
                Assert.Equal(WorkflowExecutionCommandDispatchStatus.Rejected, (await started).CommandDispatch.Status);
                await using var recovered = await scopes.CreateAsyncScopeAsync(Scope);
                var durable = await recovered.ServiceProvider.GetRequiredService<IWorkflowTestScopeStore>().FindAsync(test.ScopeId, token);
                Assert.Equal(WorkflowTestRunInlineState.Refused, durable?.InlineStart);
                Assert.Null(durable?.IsolatedActor);
            }

            async Task<(WorkflowTestScope Test, WorkflowExecutableSourceReference Source, WorkflowExecutionStartDispatchResult Receipt)>
                SubmitEphemeralTestAsync(IServiceProvider author, WorkflowExecutable executable, IReadOnlyDictionary<string, object?>? inputs = null,
                    string sourceKind = WorkflowDraftSource)
            {
                var (test, source, start) = await PrepareEphemeralTestAsync(author, executable, inputs, sourceKind: sourceKind);
                var dispatcher = author.GetRequiredService<IWorkflowDirectTestRunDispatcher>();
                return (test, source, await dispatcher.DispatchAsync(start, WorkflowExecutableReferenceScope.TestRun, cancellationToken: token));
            }

            async Task<(WorkflowTestScope Test, WorkflowExecutableSourceReference Source, WorkflowExecutionStartDispatchResult Receipt)>
                SubmitReadyEphemeralTestAsync(IServiceProvider author, WorkflowExecutable executable,
                    IReadOnlyDictionary<string, object?>? inputs = null, string sourceKind = WorkflowDraftSource)
            {
                var started = System.Diagnostics.Stopwatch.GetTimestamp();
                var result = await SubmitEphemeralTestAsync(author, executable, inputs, sourceKind: sourceKind);
                while (result.Receipt.CommandDispatch.Metadata.GetValueOrDefault("elsa.engine.start.persistence-outcome") == "Unavailable" &&
                    System.Diagnostics.Stopwatch.GetElapsedTime(started) < TimeSpan.FromSeconds(8))
                {
                    // An owner may still be acquiring partitions. A definitive shed response did not enter the queue.
                    var now = DateTimeOffset.UtcNow;
                    var store = author.GetRequiredService<IWorkflowTestScopeStore>();
                    await store.CloseAsync(new(result.Test.ScopeId, WorkflowTestScopeCloseReason.ExplicitTeardown, now), token);
                    await store.CompleteAsync(result.Test.ScopeId, now, token);
                    await Task.Delay(100, token);
                    result = await SubmitEphemeralTestAsync(author, executable, inputs, sourceKind: sourceKind);
                }
                return result;
            }

            async Task<(WorkflowTestScope Test, WorkflowExecutableSourceReference Source, WorkflowExecutionStartDispatchRequest Request)>
                PrepareEphemeralTestAsync(IServiceProvider author, WorkflowExecutable executable, IReadOnlyDictionary<string, object?>? inputs = null,
                    JsonElement? httpStimulus = null, string sourceKind = WorkflowDraftSource)
            {
                var now = DateTimeOffset.UtcNow;
                var selected = new WorkflowTestScope(Guid.NewGuid().ToString("N"), now.AddMinutes(30), Scope.Value, new(Scope.Value));
                await author.GetRequiredService<IWorkflowTestScopeStore>().CreateAsync(selected, now, token);
                var id = executable.Identity;
                var reference = new WorkflowExecutableSourceReference(selected.ScopeId, id.ArtifactId, sourceKind, "draft:witness",
                    id.ArtifactVersion, id.DefinitionId, id.DefinitionVersionId, id.ArtifactVersion, now, null,
                    WorkflowExecutableReferenceScope.TestRun, ExpiresAt: selected.ExpiresAt, TenantId: selected.TenantId);
                await author.GetRequiredService<IWorkflowExecutableSourceReferenceStore>().SaveAsync(reference, token);
                var start = new WorkflowExecutionStartDispatchRequest(id.ArtifactId, "workflow-designer-test-run",
                    workflowExecutionId: httpStimulus is null ? null : "test-target-" + selected.ScopeId,
                    idempotencyKey: httpStimulus is null ? null : selected.ScopeId, metadata: null, variables: null, inputs: inputs,
                    stimulusInput: httpStimulus, triggerNodeId: httpStimulus is null ? null : "http", runKind: WorkflowRunKind.TestRun,
                    sourceSelection: new(sourceReferenceId: reference.SourceReferenceId),
                    parentWorkflowExecutionId: null, correlationId: null, tenantId: Scope.Value, partition: selected.Partition,
                    authority: WorkflowExecutionAuthoritySnapshot.CreateRoot("workflow-designer-test-run",
                        new Dictionary<string, string> { ["elsa.identity.subject-id"] = "accepted", ["elsa.identity.subject-kind"] = "persisted-user" }),
                    dispatchNestingDepth: 0, testScope: selected,
                    triggerMetadata: httpStimulus is null ? null : new Dictionary<string, string> { ["http:responseMode"] = "Sync" });
                return (selected, reference, start);
            }

            async Task VerifyDirectTestAsync(WorkflowExecutable executable, string sourceKind, string version, bool closeBeforePin,
                bool stop = false, bool expire = false, bool interruptAfterPin = false)
            {
                var privateRuns = app.Services.GetRequiredService<EngineTestRuns>().Reads;
                Assert.Throws<InvalidOperationException>(() => EmbeddedActorTenant.Bind(privateRuns.Tenant.Tenant));
                var real = app.Services.GetRequiredService<EngineRuns>();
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
                    parentWorkflowExecutionId: null, correlationId: null, tenantId: Scope.Value, partition: test.Partition,
                    authority: WorkflowExecutionAuthoritySnapshot.CreateRoot("workflow-designer-test-run",
                        new Dictionary<string, string> { ["elsa.identity.subject-id"] = "accepted", ["elsa.identity.subject-kind"] = "persisted-user" }),
                    dispatchNestingDepth: 0, testScope: test);
                var dispatcher = author.GetRequiredService<IWorkflowDirectTestRunDispatcher>();
                var interrupted = new TaskCompletionSource<RuntimeExecutablePin>();
                if (interruptAfterPin)
                    pinBoundary.AfterTestAdmission = async (pin, cancellation) =>
                    {
                        interrupted.SetResult(pin);
                        var oldActor = new ActorCore.ActorRef(pin.ActorReference);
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
                    var oldActor = new ActorCore.ActorRef(abandoned.ActorReference);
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
                var actor = new ActorCore.ActorRef(result.WorkflowExecutionId);
                isolatedActors.Add(actor);
                if (stop || expire)
                {
                    while ((await privateRuns.TailAsync(actor, cancellationToken: token)).JournalHeadRevision is not > 0)
                        await Task.Delay(40, token);
                    Assert.Equal(ActorCore.ActorStatus.Running, (await privateRuns.GetAsync(actor, token)).Run?.View.Header.Status);
                    if (expire) return;
                    // An isolated Test Run stops through its own scope; the production Cancel route does not reach it.
                    using var productionCancel = await CancelAsync(actor.Id, manage: true);
                    Assert.Equal(HttpStatusCode.NotFound, productionCancel.StatusCode);
                    Assert.Equal(ActorCore.ActorStatus.Running, (await privateRuns.GetAsync(actor, token)).Run?.View.Header.Status);
                    await Assert.ThrowsAsync<Elsa.Workflows.Runtime.Core.Exceptions.TestScopeAdmissionException>(() =>
                        dispatcher.RequestStopAsync(test, actor.Id, token).AsTask());
                    await scopeStore.CloseAsync(new(test.ScopeId, WorkflowTestScopeCloseReason.ExplicitTeardown, DateTimeOffset.UtcNow), token);
                    await dispatcher.RequestStopAsync(test, actor.Id, token);
                    Assert.Equal(ActorCore.ActorStatus.Cancelled, (await privateRuns.GetAsync(actor, token)).Run?.View.Header.Status);
                    Assert.True((await real.GetAsync(actor, token)).Missing);
                    return;
                }
                ActorCore.ActorView? view;
                do
                {
                    await Task.Delay(50, token);
                    view = (await privateRuns.GetAsync(actor, token)).Run?.View;
                } while (view is null || view.Header.Status == ActorCore.ActorStatus.Running);
                Assert.Equal(ActorCore.ActorStatus.Finished, view.Header.Status);
                Assert.True((await real.GetAsync(actor, token)).Missing);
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
                var privateRuns = app.Services.GetRequiredService<EngineTestRuns>().Reads;
                var storage = app.Services.GetRequiredService<EngineShellStorage>();
                var logger = app.Services.GetRequiredService<ILogger<EngineDirectTestRunRetirement>>();
                var clock = new FakeTimeProvider(DateTimeOffset.UtcNow.AddMinutes(31));
                var cleanup = new EngineDirectTestRunRetirement(privateRuns.Tenant, await shell.ReadAsync(token),
                    storage.OpenOperatorsAsync, clock, logger);
                while (!(await Task.WhenAll(isolatedActors.Select(async actor =>
                    (await privateRuns.GetAsync(actor, token)).Missing))).All(missing => missing))
                {
                    await cleanup.SweepPageAsync(null, token);
                    await Task.Delay(80, token);
                }

                while (await stores.GetRequiredService<RuntimeDbContext>().EngineExecutablePins.AnyAsync(token))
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

    private sealed class FixtureExpressions : IPortableExpressionHandler
    {
        public volatile bool IsAvailable;
        public string Language => "JavaScript";

        public ValueTask<JsonElement> EvaluateAsync(ExpressionEvaluationRequest request) => IsAvailable
            ? ValueTask.FromResult(JsonSerializer.SerializeToElement("recovered"))
            : throw new Elsa.Workflows.Engine.Model.NativeExpressionsUnavailableException("The fixture evaluator is unavailable.");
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
        executable.CreatedAt, executable.CompatibilityMetadata, executable.IncidentStrategy, executable.InputContract,
        executable.Dependencies, executable.RuntimeRequirements, executable.StorageDriverRequirements,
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
        new(executable.Identity, executable.RootActivity, executable.CreatedAt,
            executable.CompatibilityMetadata, executable.IncidentStrategy, contract ?? new(WorkflowExecutableInputContract.CurrentVersion, []),
            executable.Dependencies, executable.RuntimeRequirements, executable.StorageDriverRequirements, workflowVariables: executable.WorkflowVariables);

    private static WorkflowExecutable AttachedParent(string id, WorkflowExecutable child, string? logicalDefinition = null,
        bool waitFirst = false, bool detached = false, bool dynamicInputs = false, bool computed = false)
    {
        const string dispatch = "dispatch";
        var identity = child.Identity;
        var definition = logicalDefinition ?? identity.DefinitionId;
        var publication = new WorkflowExecutableSourceProvenance("activation-ref:publish-" + definition, "definition", definition, "1",
            definition, definition + "-v1", "1", "publish-" + definition, WorkflowActivationSlotIdentity.Create(definition, "default"));
        List<RuntimeInputBinding> inputs = [
            computed ? Request("WorkflowDefinitionId", "target") : Literal("WorkflowDefinitionId", definition, "String"),
            Literal("WaitForCompletion", !detached, "Boolean")];
        if (dynamicInputs) inputs.Add(Request("Inputs", "childInputs"));
        var start = Node(dispatch, Types.Dispatch, inputs.ToArray(),
            metadata: computed ? null : new Dictionary<string, string>
            {
                [WorkflowReferencePin.MetadataPrefix + "WorkflowDefinitionId"] = JsonSerializer.Serialize(new WorkflowReferencePin(identity, publication),
                    new JsonSerializerOptions(JsonSerializerDefaults.Web))
            });
        var root = waitFirst ? Sequence("root", Node("gate", Types.Event,
            [Literal("EventName", "continue", "String"), Literal("CanStartWorkflow", false, "Boolean")]), start) : Sequence("root", start);
        var executable = ExecutableOf(id, id, root);
        return new(executable.Identity, root, executable.CreatedAt, executable.CompatibilityMetadata,
            executable.IncidentStrategy, executable.InputContract, computed ? [] : [new(identity.ArtifactId, identity.ArtifactHash, [dispatch])],
            executable.RuntimeRequirements, executable.StorageDriverRequirements, persistenceMode: PersistenceMode.Ephemeral);
    }

    private static WorkflowExecutable PublishedAs(WorkflowExecutable canonical, string definition, string version) =>
        new(canonical.Identity with { DefinitionId = definition, DefinitionVersionId = definition + "-v" + version, ArtifactVersion = version },
            canonical.RootActivity, canonical.CreatedAt, canonical.CompatibilityMetadata,
            canonical.IncidentStrategy, canonical.InputContract, canonical.Dependencies, canonical.RuntimeRequirements, canonical.StorageDriverRequirements,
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
                new(IdentityClaimTypes.SessionRole, FixtureReadAuthorizer.SessionRole),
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
        private Func<CancellationToken, ValueTask<ActorCore.Reply>>? _reply;
        private int _requests;

        public int Requests => Volatile.Read(ref _requests);

        public void Answer(Func<CancellationToken, ValueTask<ActorCore.Reply>>? reply) => Volatile.Write(ref _reply, reply);

        public ActorCore.IIngress Wrap(ActorCore.IIngress inner) => new Ingress(this, inner);

        private sealed class Ingress(ScriptedTerminates script, ActorCore.IIngress inner) : ActorCore.IIngress
        {
            public ValueTask<ActorCore.Admission> SendAsync(ActorCore.BoundScope scope, ActorCore.Target target, string id, string kind,
                string? payload = null, ActorCore.AddOptions? options = null, CancellationToken cancellationToken = default) =>
                inner.SendAsync(scope, target, id, kind, payload, options, cancellationToken);

            public ValueTask<ActorCore.Reply> RequestAsync(ActorCore.BoundScope scope, ActorCore.Target target, string id, string kind,
                string? payload, ActorCore.AddOptions? add, ActorCore.RequestOptions request, CancellationToken cancellationToken = default)
            {
                if (kind != ActorCore.Kinds.Terminate || Volatile.Read(ref script._reply) is not { } reply)
                    return inner.RequestAsync(scope, target, id, kind, payload, add, request, cancellationToken);
                Interlocked.Increment(ref script._requests);
                return reply(cancellationToken);
            }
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
        public Func<RuntimeExecutablePin, CancellationToken, ValueTask<bool>>? AfterTestAdmission { get; set; }
        public bool Retracted { get; set; }
    }

    private sealed class FixturePins(IRuntimeExecutablePinStore inner, PinBoundary boundary) : IRuntimeExecutablePinStore
    {
        public async ValueTask<bool> TryPinPublishedAsync(RuntimeExecutablePin pin, WorkflowActivationSlot slot,
            WorkflowExecutableSourceReference source, CancellationToken token)
        {
            if (boundary.BeforeAdmission is { } before) await before(source, token);
            return await inner.TryPinPublishedAsync(pin, slot, source, token);
        }

        public ValueTask<bool> TryPinAsync(IReadOnlyCollection<RuntimeExecutablePin> pins, CancellationToken token) => inner.TryPinAsync(pins, token);
        public async ValueTask<bool> TryPinTestRunAsync(RuntimeExecutablePin pin, WorkflowTestScope scope,
            WorkflowExecutableSourceReference source, WorkflowTestRunActorBinding? observedBinding, CancellationToken token)
        {
            if (boundary.BeforeTestAdmission is { } before) await before(source, token);
            if (!await inner.TryPinTestRunAsync(pin, scope, source, observedBinding, token)) return false;
            return boundary.AfterTestAdmission is not { } after || await after(pin, token);
        }
        public ValueTask<bool> TryPinAttachedTestRunAsync(RuntimeExecutablePin pin, WorkflowTestScope scope,
            WorkflowExecutableSourceReference source, WorkflowTestRunActorBinding root, CancellationToken token) =>
            inner.TryPinAttachedTestRunAsync(pin, scope, source, root, token);
        public ValueTask<string?> ReadOpenTailAsync(PersistenceScope scope, CancellationToken token) => inner.ReadOpenTailAsync(scope, token);
        public ValueTask<RuntimeExecutablePinPage> ListOpenAsync(PersistenceScope scope, string? after, string through, int limit,
            CancellationToken token) => inner.ListOpenAsync(scope, after, through, limit, token);
        public ValueTask<bool> TryReleaseAsync(RuntimeExecutablePin pin,
            Func<RuntimeExecutablePin, CancellationToken, ValueTask<RuntimeExecutablePinProof>> confirmAsync,
            CancellationToken token) => inner.TryReleaseAsync(pin, confirmAsync, token);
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
