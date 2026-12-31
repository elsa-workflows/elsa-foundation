using System.Runtime.CompilerServices;
using System.Text.Json;
using Elsa.Studio.Dashboard.Core;
using Elsa.Studio.Dashboard.Core.Query;
using Elsa.Events;
using Elsa.Studio.Dashboard.Core.Authoring;
using Elsa.Studio.Dashboard.Core.Resources;
using Elsa.Studio.Dashboard.Management;
using Elsa.Studio.Dashboard.Persistence.EntityFrameworkCore;
using Elsa.AI.Core;
using Elsa.AI.Core.Context;
using Elsa.AI.Core.Policy;
using Elsa.AI.Core.Providers;
using Elsa.AI.Core.Sessions;
using Elsa.AI.Core.Tools;
using Elsa.AI.Core.Turns;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;

namespace Elsa.AI.Dashboard.Tests;

// The actual registered assistant collector, registry, invoker, session store and turn engine run here.
// Only the model and application-owned source/identity/host-authority boundaries are deterministic.
internal sealed class DashboardAssistantHost : IAsyncDisposable
{
    private readonly ServiceProvider provider;
    private readonly AsyncServiceScope scope;
    private readonly string database = Path.Combine(Path.GetTempPath(), "elsa-3604-assistant-" + Guid.NewGuid().ToString("N") + ".db");
    internal FixtureActor Actors { get; } = new();
    internal FixtureSource Source { get; }
    internal ScriptedProvider Model { get; } = new();
    internal IServiceProvider Services => scope.ServiceProvider;
    internal IDashboardAuthoringService Authoring => Services.GetRequiredService<IDashboardAuthoringService>();
    internal IDashboardResourceService Resources => Services.GetRequiredService<IDashboardResourceService>();
    internal IAssistantSessionService Sessions => Services.GetRequiredService<IAssistantSessionService>();
    internal IAssistantContextCollector Collector => Services.GetRequiredService<IAssistantContextCollector>();

    internal DashboardAssistantHost(FixtureSource? source = null, bool providerAvailable = true, bool useShell = true)
    {
        Source = source ?? new();
        Model.Available = providerAvailable;
        var services = new ServiceCollection();
        services.AddLogging();
        new EventsFeature().ConfigureServices(services);
        if (useShell)
            new DashboardManagementFeature().ConfigureServices(services);
        else
            services.AddDashboardManagement();
        services.AddSingleton<IDashboardDatasetExtension>(Source);
        services.AddSingleton<IDashboardQueryValidationExtension>(Source);
        services.AddSingleton<IDashboardQueryExecutionExtension>(Source);
        services.AddSingleton<IDashboardActorContext>(Actors);
        services.AddSingleton<IHostEnvironment>(new FixtureEnvironment());
        services.AddSingleton<IDashboardAudienceDirectory, FixtureDirectory>();
        services.AddDashboardResourcesEntityFrameworkCore(new() { ConnectionString = "Data Source=" + database + ";Pooling=False" });
        if (useShell)
            new DashboardAssistantFeature().ConfigureServices(services);
        else
            services.AddAssistantCore().AddDashboardAuthoring().ValidateDashboardAuthoring();
        services.Replace(ServiceDescriptor.Singleton<IAssistantToolAuthorizer>(new FixtureAuthority(Actors)));
        services.AddSingleton<IAssistantProvider>(Model);
        provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        scope = provider.CreateAsyncScope();
    }

    internal async Task InitializeAsync() => await Services.GetRequiredService<DashboardResourceDbContext>().Database.MigrateAsync();
    internal static DashboardQueryRequest Question() => new()
    {
        Query = new() { Dataset = new("fixture.records", "1"), Form = "records", Fields = ["id", "amount"] },
        Visualization = new() { Kind = "table" }
    };
    internal static DashboardAuthoringDraft Draft(DashboardQueryRequest? question = null) => new(
        new(DashboardAssistantProtocol.ModuleId, "question-draft", "local-draft", "draft-1"),
        new("editor-1", "generation-1"), "working-1", question);

    internal async Task<AssistantSession> SessionAsync(string? subject = null, string? tenant = null) => await Sessions.CreateAsync(new(
        tenant ?? Actors.Actor.TenantId, subject ?? Actors.Actor.AuthenticationSubjectId!, "fixture-conversation", Model.ProviderId,
        "build", "Authoring test", AssistantPolicy.Default with { AutonomyMode = AssistantAutonomyMode.AutoReadOnly },
        new Dictionary<string, string> { ["route"] = "/questions" }) { Workspace = "dashboards" });

    internal async Task<AssistantResult<AssistantContextContribution>> CollectAsync(AssistantSession session, DashboardAuthoringDraft draft,
        AssistantClientBinding? client = null) => await Collector.CollectAsync(session.Policy, new(session.Id, "dashboard-question", new Dictionary<string, string>())
        { CallerAttachments = [DashboardAssistantProtocol.ClientAttachment(draft)], Client = client ?? DashboardAssistantProtocol.Client(draft),
            Target = DashboardAssistantProtocol.Target(draft.Target) });

    internal async Task<AssistantToolInvocation> InvocationAsync(string tool, object arguments, DashboardAuthoringDraft? draft = null)
    {
        draft ??= Draft(Question());
        var session = await SessionAsync();
        var collected = await CollectAsync(session, draft);
        if (!collected.Succeeded) throw new InvalidOperationException(collected.Error?.Message);
        var values = JsonSerializer.Deserialize<Dictionary<string, object?>>(JsonSerializer.Serialize(arguments, DashboardAssistantProtocol.Json))!;
        return new("call-1", tool, session.Id, Actors.Actor.AuthenticationSubjectId!, values, collected.Value!.Attachments)
        { TenantId = Actors.Actor.TenantId, TurnId = "turn-1", Client = DashboardAssistantProtocol.Client(draft), AllowMutations = false };
    }

    internal async Task<AssistantPreparedToolInvocation> PrepareAsync(IAssistantTool tool, AssistantToolInvocation invocation)
    {
        var prepared = await tool.PrepareAsync(invocation);
        if (!prepared.Succeeded) throw new InvalidOperationException(prepared.Error?.Message);
        var value = prepared.Value!;
        return new("invocation-1", invocation.SessionId, invocation.TurnId, invocation.ToolCallId, tool.Descriptor.Name,
            tool.Descriptor.ContractVersion, tool.Descriptor.ModuleId, invocation.ActorId, invocation.TenantId,
            value.Target, value.Arguments, "fixture-digest", value.Risk, value.Preview, AssistantExecutionLocation.Server,
            false, value.Client, DateTimeOffset.UtcNow.AddMinutes(5)) { DisclosureSourceId = tool.Descriptor.DisclosureSourceId };
    }

    public async ValueTask DisposeAsync()
    {
        await scope.DisposeAsync(); await provider.DisposeAsync();
        foreach (var suffix in new[] { "", "-shm", "-wal" }) if (File.Exists(database + suffix)) File.Delete(database + suffix);
    }
}

internal sealed class FixtureActor : IDashboardActorContext
{
    internal DashboardActor Actor { get; set; } = new("tenant-a", "canonical-user", new HashSet<string>(), new HashSet<string>(["*"]))
        { AuthenticationSubjectId = "external-subject" };
    public ValueTask<DashboardActor> GetAsync(CancellationToken cancellationToken = default) => ValueTask.FromResult(Actor);
}

internal sealed class FixtureAuthority(FixtureActor actors) : IAssistantToolAuthorizer
{
    public Task<AssistantPolicyDecision> AuthorizeAsync(AssistantToolDescriptor tool, string actorId, string tenantId,
        AssistantResourceTarget? target, CancellationToken cancellationToken = default) => Task.FromResult(new AssistantPolicyDecision(
        actorId == actors.Actor.AuthenticationSubjectId && tenantId == actors.Actor.TenantId, []));
}

internal sealed class FixtureEnvironment : IHostEnvironment
{
    public string EnvironmentName { get; set; } = "Test";
    public string ApplicationName { get; set; } = "owned-test-host";
    public string ContentRootPath { get; set; } = Path.GetTempPath();
    public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
}

internal sealed class FixtureDirectory : IDashboardAudienceDirectory
{
    public ValueTask<bool> IsValidAsync(DashboardActor actor, DashboardAudienceGrant grant, CancellationToken cancellationToken = default) =>
        ValueTask.FromResult(grant.Kind == "user" && grant.Id == "viewer");
    public ValueTask<DashboardAudienceCandidatePage> SearchAsync(DashboardActor actor, string kind, string? search,
        string? continuationToken = null, CancellationToken cancellationToken = default) => ValueTask.FromResult(new DashboardAudienceCandidatePage([]));
}

internal sealed class FixtureSource : IDashboardDatasetExtension, IDashboardQueryValidationExtension, IDashboardQueryExecutionExtension
{
    internal const string RowCanary = "protected-row-7d820b";
    internal const string ValueCanary = "93746.28";
    internal bool TrendGrammar { get; set; }
    internal bool Hidden { get; set; }
    internal bool AmountWithdrawn { get; set; }
    internal bool ThrowOnDiscovery { get; set; }
    internal int AdditionalDatasets { get; set; }
    internal int ExecutionCalls { get; private set; }
    internal List<DashboardRequestScope> ExecutionScopes { get; } = [];
    internal string Title { get; set; } = "Fixture records";
    public IReadOnlyCollection<DashboardDatasetOwner> Ownership => Enumerable.Range(0, AdditionalDatasets + 1)
        .Select(i => new DashboardDatasetOwner(i == 0 ? "fixture.records" : "fixture.extra-" + i, "Fixture")).ToArray();
    public ValueTask CollectAsync(DashboardDatasetsCollecting context, CancellationToken cancellationToken)
    {
        if (ThrowOnDiscovery) throw new IOException("protected-database-connection-canary");
        if (Hidden) return ValueTask.CompletedTask;
        foreach (var owner in Ownership)
            context.Datasets.Add(new()
            {
                Id = owner.DatasetId, OwnerModuleId = "Fixture", SchemaRevision = "1", Title = Title,
                Description = "Authorized source with intentionally unknown coverage.",
                Metrics = TrendGrammar ? [new("fixture.rate", "started-current-status-v1", "Rate", "percent", "Fixture rate", Comparable: true)] : [],
                Time = TrendGrammar ? new(["startedAt"], ["calendarWeekToDate"], [], ["previousCalendarWeekSameElapsed"]) : null,
                Fields = TrendGrammar ? [new("id", "Record", "string", ["in"], Groupable: true), new("startedAt", "Started", "instant", [])] : AmountWithdrawn ? [new("id", "Record", "string", ["eq"], Sortable: true)] :
                    [new("id", "Record", "string", ["eq"], Sortable: true), new("amount", "Amount", "decimal", ["eq", "gte"], Sortable: true)]
            });
        return ValueTask.CompletedTask;
    }
    public ValueTask ValidateAsync(DashboardQueryValidating context, CancellationToken cancellationToken)
    { context.Results.Add(new(true, [])); return ValueTask.CompletedTask; }
    public ValueTask ExecuteAsync(DashboardQueryExecuting context, CancellationToken cancellationToken)
    {
        ExecutionCalls++; ExecutionScopes.Add(context.Query.Scope);
        context.Results.Add(new()
        {
            Columns = [new("id", "Record", "string"), new("amount", "Amount", "decimal")],
            Rows = [new("record-1", new Dictionary<string, DashboardResultCell>
                { ["id"] = new("string", RowCanary), ["amount"] = new("decimal", ValueCanary) })]
        });
        return ValueTask.CompletedTask;
    }
}

internal sealed class ScriptedProvider : IAssistantProvider
{
    public string ProviderId => "deterministic-dashboard-test";
    internal bool Available { get; set; } = true;
    internal List<AssistantTurnContext> Seen { get; } = [];
    internal List<AssistantSession> Created { get; } = [];
    internal string Tool { get; set; } = "dashboard_preview_question";
    internal object Arguments { get; set; } = new { question = DashboardAssistantHost.Question() };
    public Task<AssistantProviderSession> CreateSessionAsync(AssistantSession session, CancellationToken cancellationToken = default)
    { Created.Add(session); return Task.FromResult(new AssistantProviderSession(session.Id, ProviderId, new Dictionary<string, string>())); }
    public async IAsyncEnumerable<AssistantStreamEvent> ContinueTurnAsync(AssistantTurnContext context, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        await Task.Yield(); Seen.Add(context);
        if (context.PendingToolResults.Count == 0)
            yield return new(Guid.NewGuid().ToString("N"), AssistantStreamEventKind.ToolCallRequested, null, "call-1", null, DateTimeOffset.UtcNow,
                Payload: new AssistantToolCallRequest("call-1", Tool, JsonSerializer.Serialize(Arguments, DashboardAssistantProtocol.Json), AssistantRisk.ReadOnly, false));
        else yield return new(Guid.NewGuid().ToString("N"), AssistantStreamEventKind.MessageDelta, "Inspect the unsaved native preview.", null, null, DateTimeOffset.UtcNow, AssistantResultKind.Message);
    }
    public Task<AssistantToolApprovalResult> ApproveToolAsync(AssistantProviderToolApprovalRequest request, CancellationToken cancellationToken = default) =>
        Task.FromResult(new AssistantToolApprovalResult(false, "Read-only fixture."));
    public Task<AssistantProviderDiagnostics> GetDiagnosticsAsync(CancellationToken cancellationToken = default) => Task.FromResult(new AssistantProviderDiagnostics(
        ProviderId, Available, "Deterministic backend test fixture; no model access.", AssistantProviderKind.ProviderSdkBinding,
        [AssistantProviderOperation.Chat, AssistantProviderOperation.Streaming, AssistantProviderOperation.ToolApproval], AssistantProviderRiskProfile.ReadOnly,
        new Dictionary<string, string>()));
}
