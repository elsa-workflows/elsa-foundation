using Elsa.Workflows.Engine.Serving;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CShells;
using Elsa.Activities;
using Elsa.Api.AspNetCore;
using Elsa.Expressions.Core.Contracts;
using Elsa.Foundation.Identity.Authorization;
using Elsa.Foundation.Identity.Core.Authorization;
using Elsa.Foundation.Identity.Extensions;
using Elsa.Integrations.Connectors.Slack;
using Elsa.Integrations.Sdk.Delivery;
using Elsa.Persistence.Core.Extensions;
using Elsa.Persistence.Core.Models;
using Elsa.Serialization.Core;
using Elsa.Workflows.Runtime.Api.Models;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Api;
using Elsa.Workflows.Engine.Hosting;
using Elsa.Workflows.Runtime.Hosting;
using Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;
using static Elsa.Workflows.Engine.Hosting.Testing.Compiled;

namespace Elsa.Workflows.Engine.Hosting.Tests;

/// <summary>
/// One Elsa host of a cluster, in a process of its own: the engine shell with worker pickup on and the shipped Execute endpoint,
/// over a database server that the Runtime store and the engine share. A test starts several and may kill or pause one.
/// A test of a single host can build it in its own process, and give it another store.
/// </summary>
internal static class EngineWorkerClusterNode
{
    internal const string Command = "worker-cluster-node";
    internal const string NodeHeader = "X-Fixture-Node";
    internal static readonly PersistenceScope Scope = new(PersistenceScope.DefaultValue);

    /// <param name="Database">Where the Runtime store is.</param>
    /// <param name="HostCapacity">The jobs this host runs at once.</param>
    /// <param name="ServiceRetryDelay">What the host sets as the first retry delay of <see cref="CallService"/>.</param>
    /// <param name="Pools">The worker pools this host is in.</param>
    /// <param name="ServicePool">The pool that the host sets for the jobs of <see cref="CallService"/> and <see cref="RequestServiceCall"/>.</param>
    /// <param name="ClassPool">The pool that the host sets for the jobs of the workload class "batch", which has the workflow <paramref name="BatchWorkflow"/>.</param>
    /// <param name="EngineDatabase">Where the engine is, when it does not share the Runtime store's database. A path for SQLite.</param>
    internal sealed record Settings(string Name, string Database, int HostCapacity = 2, int? Owners = null,
        string? Provider = null, string? EngineDatabase = null, int? JobAttempts = null, int? LostJobAttempts = null, TimeSpan? ServiceRetryDelay = null,
        string[]? Pools = null, string? ServicePool = null, string? ClassPool = null, string? BatchWorkflow = null);

    internal static async Task<int> RunAsync(string settings)
    {
        await using var app = Build(JsonSerializer.Deserialize<Settings>(settings)!);
        var shell = app.Services.GetRequiredService<EngineShellRuntime>();
        await shell.StartAsync(CancellationToken.None);
        await app.StartAsync();
        Console.WriteLine("ready " + app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single());
        // The parent asks for a graceful stop with a line. A closed pipe is a parent that died.
        await Console.In.ReadLineAsync();
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        await shell.StopAsync(CancellationToken.None);
        Console.WriteLine($"stopped {(long)System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds}");
        await app.StopAsync();
        return 0;
    }

    internal static WebApplication Build(Settings settings, IJobDispatcher? dispatcher = null)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.ConfigureKestrel(kestrel => kestrel.Listen(IPAddress.Loopback, 0));
        builder.Logging.ClearProviders();
        builder.Logging.AddSimpleConsole(console => { console.SingleLine = true; console.TimestampFormat = "HH:mm:ss.fff "; console.UseUtcTimestamp = true; });
        builder.Logging.SetMinimumLevel(LogLevel.Warning);
        var services = builder.Services;
        services.AddElsaEndpoints();
        services.AddHttpContextAccessor();
        services.AddAuthentication("EngineExecuteFixture").AddScheme<AuthenticationSchemeOptions, EnginePublishedExecuteTests.FixtureAuthentication>("EngineExecuteFixture", _ => { });
        services.AddFoundationIdentityAbstractions(options => options.NormalizedAuthenticationTypes = new HashSet<string>(StringComparer.Ordinal)
            { "EngineExecuteFixture" });
        services.AddPermissionContributor<PublishingPermissions>();
        services.AddAuthorization();
        services.AddSingleton<IWorkflowExecutableStartPolicy, AllowStarts>();
        services.AddSingleton<IWellKnownTypeRegistry, EnginePublishedExecuteTests.FixtureTypes>();
        services.AddSingleton(new ShellSettings(new ShellId("default")));
        services.AddSingleton<IPortableExpressionEvaluator, NoExpressions>();
        EngineRuntimeFixture.Add(services, settings.Provider ?? ServerTestDatabase.Provider, settings.Database);
        var api = new WorkflowsRuntimeApiFeature();
        api.ConfigureServices(services);
        var engine = new WorkflowsEngineFeature();
        engine.ConfigureServices(services);
        new Elsa.Activities.Primitives.ActivitiesPrimitivesFeature().ConfigureServices(services);
        new Elsa.Activities.ControlFlow.ActivitiesControlFlowFeature().ConfigureServices(services);
        new Elsa.Activities.Sequence.ActivitiesSequenceFeature().ConfigureServices(services);
        new Elsa.Activities.DispatchWorkflow.Design.DispatchWorkflowDesignFeature().ConfigureServices(services);
        var http = new Elsa.Activities.Http.ActivitiesHttpFeature();
        http.ConfigureServices(services);
        if (dispatcher is not null) services.AddSingleton(dispatcher);
        services.AddActivity<CallService>();
        services.AddActivity<RequestServiceCall>();
        services.AddJob<ServiceCall, ServiceAnswer, ServiceCallHandler>(ServiceCallHandler.Job,
            new(error => error is HttpRequestException { StatusCode: HttpStatusCode.ServiceUnavailable }) { FirstDelay = TimeSpan.FromMilliseconds(200) });
        services.AddSlackConnector();
        services.AddHttpClient(Elsa.Activities.Http.Sending.HttpActivityConstants.HttpClientName).AddHttpMessageHandler(() => new SlackAtReceiver());
        // Each outgoing workflow request names the process that made it.
        services.ConfigureHttpClientDefaults(clients => clients.ConfigureHttpClient(client =>
            client.DefaultRequestHeaders.Add(NodeHeader, settings.Name)));
        var hosting = new WorkflowsRuntimeHostingFeature
        {
            Provider = settings.Provider ?? ServerTestDatabase.Provider,
            SqlitePath = settings.Provider == "Sqlite" ? settings.EngineDatabase : null,
            ConnectionString = settings.Provider == "Sqlite" ? null : settings.EngineDatabase,
            JobsPerHost = settings.HostCapacity,
            JobAttempts = settings.JobAttempts,
            JobPools = settings.Pools,
            Jobs = new Dictionary<string, JobSettings>
            {
                [CallService.Type] = new() { FirstDelay = settings.ServiceRetryDelay, Pool = settings.ServicePool },
                [ServiceCallHandler.Job.Name] = new() { Pool = settings.ServicePool }
            },
            WorkloadClasses = settings.BatchWorkflow is null ? null : new Dictionary<string, WorkloadClasses.WorkloadClassSettings>
            {
                ["batch"] = new() { Workflows = [settings.BatchWorkflow], JobPool = settings.ClassPool }
            },
            AtomicFirstTurnOwners = settings.Owners
        };
        if (settings.LostJobAttempts is { } lost) hosting.LostJobAttempts = lost;
        hosting.ConfigureServices(services);
        hosting.PostConfigureServices(services);
        engine.PostConfigureServices(services);
        api.PostConfigureServices(services);
        http.PostConfigureServices(services);
        var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        api.MapEndpoints(app, app.Environment);
        hosting.MapEndpoints(app, app.Environment);
        app.MapPost("/fixture/test-runs/{artifact}", StartTestRunAsync);
        app.MapGet("/fixture/test-runs/{run}", async (string run, EngineTestRuns runs, CancellationToken token) =>
            (await runs.Reads.GetAsync(new(run), token)).Run is { } read
                ? Results.Ok(new TestRun(run, read.View.Header.Status.ToString(), read.Run.SubStatus)) : Results.NotFound());
        return app;
    }

    internal sealed record TestRun(string Run, string Status, string? SubStatus);

    // The dispatch that Studio's Test Run makes, without the draft it starts from.
    private static async Task<TestRun> StartTestRunAsync(string artifact, IServiceScopeFactory scopes, CancellationToken token)
    {
        await using var scope = await scopes.CreateAsyncScopeAsync(Scope);
        var services = scope.ServiceProvider;
        var id = (await services.GetRequiredService<IWorkflowExecutableStore>().FindAsync(artifact, token))!.Identity;
        var now = DateTimeOffset.UtcNow;
        var test = new WorkflowTestScope(Guid.NewGuid().ToString("N"), now.AddMinutes(30), Scope.Value, new(Scope.Value));
        await services.GetRequiredService<IWorkflowTestScopeStore>().CreateAsync(test, now, token);
        var source = new WorkflowExecutableSourceReference(test.ScopeId, id.ArtifactId, "workflow-draft-snapshot", "draft:witness",
            id.ArtifactVersion, id.DefinitionId, id.DefinitionVersionId, id.ArtifactVersion, now, null,
            WorkflowExecutableReferenceScope.TestRun, ExpiresAt: test.ExpiresAt, TenantId: test.TenantId);
        await services.GetRequiredService<IWorkflowExecutableSourceReferenceStore>().SaveAsync(source, token);
        var start = new WorkflowExecutionStartDispatchRequest(id.ArtifactId, "workflow-designer-test-run",
            workflowExecutionId: null, idempotencyKey: null, metadata: null, variables: null, inputs: null,
            stimulusInput: null, triggerNodeId: null, runKind: WorkflowRunKind.TestRun,
            sourceSelection: new(sourceReferenceId: source.SourceReferenceId),
            parentWorkflowExecutionId: null, correlationId: null, tenantId: Scope.Value, partition: test.Partition,
            authority: WorkflowExecutionAuthoritySnapshot.CreateRoot("workflow-designer-test-run",
                new Dictionary<string, string> { ["elsa.identity.subject-id"] = "accepted", ["elsa.identity.subject-kind"] = "persisted-user" }),
            dispatchNestingDepth: 0, testScope: test);
        var result = await services.GetRequiredService<IWorkflowDirectTestRunDispatcher>()
            .DispatchAsync(start, WorkflowExecutableReferenceScope.TestRun, cancellationToken: token);
        return new(result.WorkflowExecutionId, result.CommandDispatch.Status.ToString(), result.CommandDispatch.Reason);
    }

    /// <summary>Creates both schemas and publishes the workflows, before any host runs.</summary>
    internal static async Task PublishAsync(Settings settings, IEnumerable<WorkflowExecutable> workflows, CancellationToken token)
    {
        await using var app = Build(settings with { Name = "publisher" });
        await using var scope = await app.Services.GetRequiredService<IServiceScopeFactory>().CreateAsyncScopeAsync(Scope);
        await scope.ServiceProvider.GetRequiredService<RuntimeDbContext>().Database.MigrateAsync(token);
        await app.Services.GetRequiredService<EngineShellRuntime>().PrepareStoreAsync(token);
        foreach (var workflow in workflows)
        {
            await scope.ServiceProvider.GetRequiredService<IWorkflowExecutableStore>().SaveAsync(workflow, token);
            var id = workflow.Identity;
            var now = DateTimeOffset.UtcNow;
            var source = new WorkflowExecutableSourceReference("candidate", id.ArtifactId, "definition", id.DefinitionId, id.ArtifactVersion,
                id.DefinitionId, id.DefinitionVersionId, id.ArtifactVersion, now, now, WorkflowExecutableReferenceScope.Published);
            var result = await scope.ServiceProvider.GetRequiredService<IWorkflowActivationCoordinator>().ActivateAsync(
                new(workflow, source, "default", "publish-" + id.DefinitionId, WorkflowActivationSource.Publishing, 0), token);
            Assert.True(result.Succeeded, result.Diagnostic);
        }
    }

    internal static async Task<WorkflowExecutionStartDispatchView> ExecuteAsync(HttpClient host, string workflow, CancellationToken token)
    {
        while (true)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, $"/runtime/workflows/executables/{workflow}/execute")
                { Content = JsonContent.Create(new { sourceReferenceId = WorkflowActivationReferenceIdentity.Create("publish-" + workflow) }) };
            request.Headers.Add("X-Fixture-Subject", "accepted");
            using var response = await host.SendAsync(request, token);
            // A host that just started may not own a partition yet. It answers so before it queues anything.
            if (response.StatusCode == HttpStatusCode.TooManyRequests)
            {
                await Task.Delay(100, token);
                continue;
            }
            Assert.True(response.StatusCode == HttpStatusCode.OK, $"{response.StatusCode}: {await response.Content.ReadAsStringAsync(token)}");
            return (await response.Content.ReadFromJsonAsync<WorkflowExecutionStartDispatchView>(token))!;
        }
    }

    /// <summary>Parallel requests, then one request after the join. The receiver sees <c>/job/{id}/{branch}</c>.</summary>
    internal static WorkflowExecutable ParallelJobs(string id, string receiver, PersistenceMode mode, params string[] branches) =>
        Jobs(id, receiver, mode, call => Parallel([.. branches.Select(call)]));

    /// <summary>Parallel requests by <see cref="CallService"/> and by Send HTTP Request, then one request after the join.</summary>
    internal static WorkflowExecutable ParallelPools(string id, string receiver, string[] serviceBranches, string[] otherBranches) =>
        Jobs(id, receiver, PersistenceMode.Balanced, call => Parallel(
        [
            .. serviceBranches.Select(branch => Node(branch, CallService.Type, [Literal("url", $"{receiver}/job/{id}/{branch}", "String")])),
            .. otherBranches.Select(call)
        ]));

    private static ExecutableNode Parallel(ExecutableNode[] branches) => Node("parallel", "Elsa.Parallel",
        structure: Structure("elsa.parallel.structure", new { branches = branches.Select(branch => new { name = branch.ExecutableNodeId, activity = branch.ExecutableNodeId }).ToArray() }),
        slots: branches.Select(branch => Slot($"Parallel.Branch[{branch.ExecutableNodeId}]", branch)).ToArray());

    /// <summary>The same requests, one after the other.</summary>
    internal static WorkflowExecutable SequentialJobs(string id, string receiver, PersistenceMode mode, params string[] branches) =>
        Jobs(id, receiver, mode, call => Sequence("ordered", branches.Select(call).ToArray()));

    /// <summary>One request by <see cref="CallService"/> or <see cref="RequestServiceCall"/>, then one by Send HTTP Request.</summary>
    internal static WorkflowExecutable ServiceCall(string id, string receiver, PersistenceMode mode, string activity = CallService.Type, bool detached = false,
        TimeSpan? timeLimit = null, TimeSpan? totalLimit = null) =>
        Jobs(id, receiver, mode, _ => Node("service", activity, activity == CallService.Type
            ? [Literal("url", $"{receiver}/job/{id}/service", "String")]
            : [Literal("url", $"{receiver}/job/{id}/service", "String"), Literal("detached", detached, "Boolean"),
                .. new[] { (Key: "timeLimit", Limit: timeLimit), (Key: "totalLimit", Limit: totalLimit) }.Where(input => input.Limit is not null)
                    .Select(input => Literal(input.Key, input.Limit, "TimeSpan"))]));

    /// <summary>One message by Slack's Send Message, then one request by Send HTTP Request.</summary>
    internal static WorkflowExecutable Message(string id, string receiver, UncertainDelivery ifUncertain) =>
        Jobs(id, receiver, PersistenceMode.Balanced, _ => Node("message", "Slack.SendMessage",
            [Literal("Channel", $"{receiver}/job/{id}/message", "String"), Literal("Text", "Hello", "String"), Literal("IfUncertain", ifUncertain.ToString(), "String")],
            version: "2.1.0"));

    private static WorkflowExecutable Jobs(string id, string receiver, PersistenceMode mode, Func<Func<string, ExecutableNode>, ExecutableNode> work)
    {
        ExecutableNode Call(string branch) => SendHttp(branch, [Literal("Url", $"{receiver}/job/{id}/{branch}", "Uri"), Literal("Timeout", "00:00:45", "TimeSpan")]);
        var workflow = ExecutableOf(id, id, Sequence("sequence", work(Call), Call("downstream")));
        return new(workflow.Identity, workflow.RootActivity, workflow.CreatedAt, workflow.CompatibilityMetadata,
            workflow.IncidentStrategy, workflow.InputContract, workflow.Dependencies, workflow.RuntimeRequirements,
            workflow.StorageDriverRequirements, persistenceMode: mode);
    }

    private sealed class AllowStarts : IWorkflowExecutableStartPolicy
    {
        public ValueTask<WorkflowExecutableStartDecision> EvaluateAsync(WorkflowExecutableStartPolicyContext context, CancellationToken cancellationToken) =>
            ValueTask.FromResult(WorkflowExecutableStartDecision.Allow());
    }

    /// <summary>Takes a message for Slack to the receiver of the test, at the address that the test gave as its channel.</summary>
    private sealed class SlackAtReceiver : DelegatingHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri!.Host != "slack.com") return await base.SendAsync(request, cancellationToken);
            var message = await request.Content!.ReadFromJsonAsync<JsonElement>(cancellationToken);
            using var call = new HttpRequestMessage(HttpMethod.Get, message.GetProperty("channel").GetString());
            foreach (var header in request.Headers) call.Headers.TryAddWithoutValidation(header.Key, header.Value);
            using var answer = await base.SendAsync(call, cancellationToken);
            return new(answer.StatusCode) { Content = new StringContent("""{"ok":true,"channel":"C1","ts":"1.2"}""") };
        }
    }

    private sealed class NoExpressions : IPortableExpressionEvaluator
    {
        public ValueTask<JsonElement> EvaluateAsync(Elsa.Expressions.Core.Models.ExpressionEvaluationRequest request) =>
            throw new NotSupportedException("The cluster workflows have no expressions.");
    }
}

/// <summary>A background activity that reports a busy service as a failure that is safe to retry, and any other refusal as final.</summary>
[Activity(Type), Elsa.Activities.Version("1.0.0"), Background(MaxAttempts = 3, FirstRetryDelayMilliseconds = 200)]
public sealed class CallService(IHttpClientFactory clients) : Activity<ActivityUnit>
{
    internal const string Type = "Fixture.CallService";
    internal const string EffectKeyHeader = "Idempotency-Key";
    internal const string LostAttemptsHeader = "X-Lost-Attempts";

    [ActivityInput(Key = "url")]
    public string Url { get; set; } = "";

    protected override async ValueTask<ActivityTransition> ExecuteAsync(ActivityExecutionContext context)
    {
        using var client = clients.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, Url) { Headers = { { EffectKeyHeader, context.EffectKey }, { LostAttemptsHeader, context.LostAttempts.ToString() } } };
        using var response = await client.SendAsync(request, context.CancellationToken);
        return response.IsSuccessStatusCode ? Complete(ActivityUnit.Value)
            : Fault("service." + response.StatusCode, "The service refused the call.", isRetryable: response.StatusCode == HttpStatusCode.ServiceUnavailable);
    }
}

/// <summary>Asks for a <see cref="ServiceCall"/> job, and waits for it unless it is detached.</summary>
[Activity(Type), Elsa.Activities.Version("1.0.0")]
public sealed class RequestServiceCall : StatefulActivity<ActivityUnit, int, ServiceAnswer>
{
    internal const string Type = "Fixture.RequestServiceCall";

    [ActivityInput(Key = "url")]
    public string Url { get; set; } = "";

    [ActivityInput(Key = "detached")]
    public bool Detached { get; set; }

    [ActivityInput(Key = "timeLimit")]
    public TimeSpan? TimeLimit { get; set; }

    [ActivityInput(Key = "totalLimit")]
    public TimeSpan? TotalLimit { get; set; }

    protected override ValueTask<ActivityTransition> ExecuteAsync(ActivityExecutionContext context, ServiceAnswer? start)
    {
        if (Detached) return new(Complete(ActivityUnit.Value).With(Effect.StartJob(ServiceCallHandler.Job, new(Url), TimeLimit)));
        var answer = Wait.ForJob(ServiceCallHandler.Job, new(Url), TimeLimit);
        return new(TotalLimit is { } limit ? Suspend(0, answer, Wait.For(limit)) : Suspend(0, answer));
    }

    protected override ValueTask<ActivityTransition> ResumeAsync(ActivityExecutionContext context, int state, ServiceAnswer? payload) =>
        new(payload is null ? Fault("service.too-late", "The service did not answer in time.") : Complete(ActivityUnit.Value));
}

public sealed record ServiceCall(string Url);

public sealed record ServiceAnswer(HttpStatusCode Status)
{
    /// <summary>Fails for partial content, so that such an answer cannot be saved, with the error that the job's module calls safe to retry.</summary>
    public string Text => Status == HttpStatusCode.PartialContent
        ? throw new HttpRequestException("The rest is missing.", null, HttpStatusCode.ServiceUnavailable) : "";
}

internal sealed class ServiceCallHandler(IHttpClientFactory clients) : IJobHandler<ServiceCall, ServiceAnswer>
{
    internal static readonly JobType<ServiceCall, ServiceAnswer> Job = new("fixture.service-call");

    public async ValueTask<ServiceAnswer> RunAsync(ServiceCall call, JobContext context, CancellationToken cancellationToken)
    {
        using var client = clients.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, call.Url) { Headers =
            { { CallService.EffectKeyHeader, context.EffectKey }, { CallService.LostAttemptsHeader, context.LostAttempts.ToString() } } };
        using var response = await client.SendAsync(request, cancellationToken);
        response.EnsureSuccessStatusCode();
        return new(response.StatusCode);
    }
}

internal static class EngineHostTestProgram
{
    // The test runner loads this assembly as a library. Only a cluster test starts it as a program.
    private static async Task<int> Main(string[] args) => args is [EngineWorkerClusterNode.Command, var settings]
        ? await EngineWorkerClusterNode.RunAsync(settings) : 2;
}
