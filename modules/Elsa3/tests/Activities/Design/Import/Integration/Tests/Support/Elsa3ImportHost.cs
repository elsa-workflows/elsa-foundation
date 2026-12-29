using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Elsa.Cluster.Readability;
using CShells;
using CShells.AspNetCore.Configuration;
using CShells.AspNetCore.Extensions;
using CShells.DependencyInjection;
using CShells.Lifecycle;
using Elsa.Activities.ControlFlow;
using Elsa.Activities.Design.Api;
using Elsa.Activities.Design.Persistence.EntityFrameworkCore;
using Elsa.Activities.Design.Reconciliation;
using Elsa.Activities.Design.Reconciliation.Clr;
using Elsa.Activities.Flowchart;
using Elsa.Activities.Graph.Design;
using Elsa.Activities.Graph.Runtime;
using Elsa.Activities.Primitives;
using Elsa.Activities.Runtime;
using Elsa.Activities.Sequence;
using Elsa.Api.Capabilities;
using Elsa.Api.AspNetCore;
using Elsa.Events;
using Elsa.Expressions;
using Elsa.Expressions.JavaScript;
using Elsa.Expressions.JavaScript.Jint;
using Elsa.Expressions.Liquid;
using Elsa.Foundation.Identity.Core.Authorization;
using Elsa.Locking.Core;
using Elsa.Mediator;
using Elsa.Primitives.Hosting;
using Elsa.Serialization.SystemText;
using Elsa.Tasks;
using Elsa.Workflows.Design.Api;
using Elsa.Workflows.Design.Persistence.EntityFrameworkCore;
using Elsa.Workflows.Design.Validations;
using Elsa.Workflows.Publishing;
using Elsa.Workflows.Publishing.Api;
using Elsa.Workflows.Publishing.Persistence.EntityFrameworkCore;
using Elsa.Workflows.Runtime.Api;
using Elsa.Workflows.Engine.Hosting;
using Elsa.Workflows.Runtime.Hosting;
using Elsa.Workflows.Engine.Serving;
using Elsa.Persistence.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Persistence.Core.Models;
using Elsa.Primitives.Models;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore;
using Elsa3.Activities.Design.Import.Contracts;
using Elsa3.Activities.Design.Import.Models;
using Elsa3.Activities.Design.Import.Persistence.EntityFrameworkCore;
using Elsa3.Activities.Design.Import.Publishing;
using Elsa3.Mapping;
using Elsa.Actors.Core;
using Elsa.Workflows.Engine.Core;
using Elsa.Workflows.Engine.Model.WorkflowActors;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Xunit;

namespace Elsa3.Activities.Design.Import.Integration.Tests.Support;

/// <summary>A workflow version the Publishing API published: what the runtime API executes.</summary>
public sealed record PublishedWorkflow(string VersionId, string ArtifactId, string SourceReferenceId);

/// <summary>An apply's answer: its status code and its body (the receipt, or the problem).</summary>
public sealed record ApplyResponse(HttpStatusCode StatusCode, JsonNode Body)
{
    /// <summary>The problem's diagnostic codes, for a refused apply.</summary>
    public IReadOnlyList<string> DiagnosticCodes =>
        Body["diagnostics"]?.AsArray().Select(diagnostic => (string?)diagnostic?["code"]).OfType<string>().ToArray() ?? [];
}

/// <summary>One upload, its analysis and the apply of a selection from it; replaying it needs all of them.</summary>
public sealed record ImportAttempt(string Handle, string PlanId, IReadOnlyList<string> Selection, IReadOnlyList<JsonNode> Items, ApplyResponse Apply)
{
    /// <summary>The analyzed item of the source version <paramref name="sourceVersionId"/>.</summary>
    public JsonNode Item(string sourceVersionId) =>
        Items.Single(item => Elsa3ImportHost.Required(item, "sourceVersionId") == sourceVersionId);

    /// <summary>The plan's activity version id for the reusable source version <paramref name="sourceVersionId"/>.</summary>
    public string VersionId(string sourceVersionId) => Elsa3ImportHost.Required(Item(sourceVersionId), "activityDefinitionVersionId");
}

/// <summary>One entry of a receipt's <c>publications</c>, as the import API returns it.</summary>
public sealed record PublicationEntry(string VersionId, string SourceVersionId, ReusableActivityPublicationStatus Status, string? ErrorCode, string? BlockedBy, JsonNode Json)
{
    /// <summary>The receipt's publication states in its order; none when it carries none.</summary>
    public static IReadOnlyList<PublicationEntry> Of(JsonNode receipt) =>
        receipt["publications"]?.AsArray().Select(state => new PublicationEntry(
            Elsa3ImportHost.Required(state, "activityDefinitionVersionId"),
            Elsa3ImportHost.Required(state, "sourceVersionId"),
            (ReusableActivityPublicationStatus)(int)state!["status"]!,
            (string?)state["errorCode"],
            (string?)state["blockedBy"],
            state)).ToArray() ?? [];

    /// <summary>Each source version's status, by source version id.</summary>
    public static IReadOnlyDictionary<string, ReusableActivityPublicationStatus> StatusBySource(JsonNode receipt) =>
        Of(receipt).ToDictionary(entry => entry.SourceVersionId, entry => entry.Status, StringComparer.Ordinal);
}

/// <summary>What the runtime API tells about a run itself.</summary>
public sealed record RunInstance(string WorkflowExecutionId, string ArtifactId, string DefinitionVersionId, string? SourceReferenceId, WorkflowExecutionStatus Status, string? SubStatus,
    DateTimeOffset? CompletedAt, string? CorrelationId, string? ParentWorkflowExecutionId, string? InstanceName);

/// <summary>The states of an activity execution, by the names the runtime API returns.</summary>
public enum ActivityExecutionStatus { Scheduled, Running, Waiting, Suspended, Completed, Faulted, Cancelled, Recovered }

/// <summary>What one attempt of a step changed on its workflow, with the fields these tests read.</summary>
public sealed record RunStateEffectReceipt(DateTimeOffset AcceptedAt, IReadOnlyCollection<string> Kinds);

/// <summary>One activity execution as the runtime API lists it, with the fields these tests read.</summary>
public sealed record RunActivity(string ActivityExecutionId, string WorkflowExecutionId, string ExecutableNodeId, string AuthoredActivityId, string ActivityType,
    ActivityExecutionStatus Status, DateTimeOffset? StartedAt, DateTimeOffset? CompletedAt,
    IReadOnlyCollection<string> OutcomeNames, int IncidentCount, IReadOnlyCollection<string> WorkflowStateEffects,
    IReadOnlyCollection<RunStateEffectReceipt> WorkflowStateEffectReceipts);

/// <summary>A run and its activity executions, as the runtime API returns them.</summary>
public sealed record RunState(IReadOnlyCollection<RunActivity> Activities, RunInstance? Workflow,
    IReadOnlyDictionary<string, ValueEnvelope>? Variables = null)
{
    public IReadOnlyList<string> ExecutedNodeIds => Activities.Select(activity => activity.AuthoredActivityId).ToArray();

    public string Describe() =>
        $"workflow {Workflow?.Status}, activities {string.Join(", ", Activities.Select(activity => $"{activity.ExecutableNodeId}={activity.Status}"))}";
}

/// <summary>
/// The Elsa 3 import host composes the import, its persistence and optional publishing bridge in the default shell.
/// The import shares an SQLite file with activity and workflow design for their transaction. Publishing, Runtime
/// artifacts and engine storage each have their own file, all under one temporary directory.
/// </summary>
public sealed class Elsa3ImportHost : IAsyncDisposable
{
    private const string ShellName = "default";
    public const string TenantId = PersistenceScope.DefaultValue;
    private const string AuthenticationScheme = "Elsa3ImportTest";
    private const string PermissionsHeader = "X-Elsa3-Import-Permissions";
    private const string ImportRoute = "migration/elsa3/reusable-activities";

    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web) { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private static readonly JsonSerializerOptions Runs = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    /// <summary>The built-in activities an imported body converts to; reconciliation must have published them.</summary>
    private static readonly string[] RequiredCatalogTypes =
    [
        "Elsa.Sequence",
        "Elsa.Flowchart",
        "Elsa.Complete"
    ];

    private readonly WebApplication _app;
    private readonly DirectoryInfo _root;
    private readonly bool _withPublishing;
    private readonly bool _withPublishSeam;
    private readonly bool _withHttp;
    private readonly bool _withConverter;
    private readonly IReadOnlyList<(string Namespace, string Text)> _javaScriptLibraries;
    private bool _ownsRoot = true;
    private bool _disposed;

    private Elsa3ImportHost(WebApplication app, IShell shell, DirectoryInfo root, WarningLog warnings,
        bool withPublishing, bool withPublishSeam, bool withHttp, bool withConverter, IReadOnlyList<(string Namespace, string Text)> javaScriptLibraries)
    {
        _app = app;
        _root = root;
        _withPublishing = withPublishing;
        _withPublishSeam = withPublishSeam;
        _withHttp = withHttp;
        _withConverter = withConverter;
        _javaScriptLibraries = javaScriptLibraries;
        Shell = shell;
        Warnings = warnings;
        Client = withHttp ? new HttpClient { BaseAddress = new Uri(app.Urls.Single()) } : app.GetTestClient();
    }

    /// <summary>
    /// Stops this host and starts a new one on the same stores (the same SQLite files), composed as this one was, with the
    /// folder import of <paramref name="reconcileFolder"/> when given. This host is disposed; use the returned one.
    /// </summary>
    /// <remarks>
    /// When the new host fails to start, nobody owns the stores any more: a test that expects that failure reads them
    /// through this host and then calls <see cref="DeleteStores"/>.
    /// </remarks>
    public async Task<Elsa3ImportHost> RestartAsync(string? reconcileFolder = null, bool strict = false, bool refuseAllPublications = false,
        Action<IServiceCollection>? configureServices = null)
    {
        _ownsRoot = false;
        await DisposeAsync();
        return await StartAsync(_withPublishing, _withPublishSeam, _withHttp, reconcileFolder, strict, refuseAllPublications, _root,
            configureServices: configureServices, withConverter: _withConverter, javaScriptLibraries: _javaScriptLibraries);
    }

    public IShell Shell { get; }

    /// <summary>Every warning and error the host logged, and the folder import's information lines.</summary>
    public WarningLog Warnings { get; }
    public HttpClient Client { get; }

    /// <summary>The version ids the host's publish seam refuses (<see cref="Elsa3ImportPublishSeamFeature"/>).</summary>
    public PublishRefusals Refusals => Shell.ServiceProvider.GetRequiredService<PublishRefusals>();

    /// <summary>The permissions every request carries; every permission unless a test narrows it.</summary>
    public IReadOnlyList<string> Permissions { get; set; } = [PermissionKey.Wildcard];

    /// <summary>The SQLite file activity design, workflow design and the import share.</summary>
    public string DesignDatabase => Path.Join(_root.FullName, "design.db");

    internal string EngineDatabase => Path.Join(_root.FullName, "engine.db");

    /// <summary>
    /// Starts a host, activates its shell, waits for its startup tasks (catalog reconciliation among them) and checks the
    /// catalog holds the built-in activities an imported body converts to. Without <paramref name="withPublishing"/> the
    /// shell does not compose <c>Elsa3ImportActivitiesPublishing</c>; with <paramref name="withPublishSeam"/> it composes
    /// the test publish seam (<see cref="Refusals"/>). With <paramref name="withHttp"/> the host composes HTTP activities under
    /// <c>/workflows/http</c>. With <paramref name="reconcileFolder"/> the shell composes <c>Elsa3JsonReconciliation</c> on
    /// that folder (spec 235), strict when <paramref name="strict"/>, so the folder is imported while the shell activates.
    /// With <paramref name="refuseAllPublications"/> the publish seam refuses every reusable from the first publication on
    /// (it needs <paramref name="withPublishSeam"/>). With <paramref name="javaScriptLibraries"/> the shell's settings hold
    /// those inline libraries under the <c>Libraries</c> setting of the <c>JavaScriptJintEngine</c> feature, where an
    /// operator configures them (spec 1252).
    /// </summary>
    public static async Task<Elsa3ImportHost> StartAsync(
        bool withPublishing = true,
        bool withPublishSeam = false,
        bool withHttp = false,
        string? reconcileFolder = null,
        bool strict = false,
        bool refuseAllPublications = false,
        DirectoryInfo? existingRoot = null,
        Func<string, CancellationToken, Task>? beforeAcquireLock = null,
        int? converterRevision = null,
        Action<IServiceCollection>? configureServices = null,
        bool withConverter = true,
        IReadOnlyList<(string Namespace, string Text)>? javaScriptLibraries = null,
        IReadOnlyList<string>? alsoAsWorkflow = null)
    {
        var libraries = javaScriptLibraries?.ToArray() ?? [];
        var root = existingRoot ?? Directory.CreateTempSubdirectory("elsa3-import-");
        var warnings = new WarningLog();
        var refusals = new PublishRefusals();
        if (refuseAllPublications)
            refusals.RefuseAll();
        try
        {
            var settings = ShellSettings(root.FullName, withPublishing, withPublishSeam, withHttp);
            if (!withConverter)
            {
                if (reconcileFolder is not null) throw new ArgumentException("Reconciliation requires the converter feature.", nameof(reconcileFolder));
                foreach (var key in settings.Keys.Where(key => key.StartsWith($"CShells:Shells:{ShellName}:Features:Elsa3", StringComparison.Ordinal)).ToArray())
                    settings.Remove(key);
            }
            if (reconcileFolder is not null)
            {
                var reconciliation = $"CShells:Shells:{ShellName}:Features:Elsa3JsonReconciliation:Options:";
                settings[$"{reconciliation}SourceId"] = "elsa3-test";
                settings[$"{reconciliation}FolderPath"] = reconcileFolder;
                settings[$"{reconciliation}FailOnUnconvertible"] = strict ? "true" : "false";
                foreach (var (definitionId, index) in (alsoAsWorkflow ?? []).Select((definitionId, index) => (definitionId, index)))
                    settings[$"{reconciliation}AlsoAsWorkflow:{index}"] = definitionId;
            }
            foreach (var (library, index) in libraries.Select((library, index) => (library, index)))
            {
                var entry = $"CShells:Shells:{ShellName}:Features:JavaScriptJintEngine:Libraries:{index}:";
                settings[$"{entry}Namespace"] = library.Namespace;
                settings[$"{entry}Text"] = library.Text;
            }

            var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
            var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Development" });
            // The authored HTTP edge matches the raw request target supplied by the actual server.
            if (withHttp)
                builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0));
            else
                builder.WebHost.UseTestServer();
            builder.Logging.ClearProviders();
            builder.Logging.AddProvider(warnings);
            builder.Configuration.AddConfiguration(configuration);
            builder.Services.AddSingleton<IConfiguration>(configuration);
            builder.Services.AddElsaJsonResponseHeaders();
            if (converterRevision is { } revision)
                builder.Services.AddSingleton<IElsa3ConverterRevision>(new FixedConverterRevision(revision));
            builder.Services.AddSingleton<IDistributedLockProvider>(new ProcessLockProvider(beforeAcquireLock));
            // An instance, not a type: a shell copies the host's registrations, and the tests read the one its seam uses.
            builder.Services.AddSingleton(refusals);
            // Same host-wide fleet/observed schema boundary as Workbench; the publisher must not infer finalization.
            builder.Services.AddEfSchemaReadability();
            builder.Services.Configure<Elsa.Foundation.Identity.FoundationIdentityOptions>(options =>
                options.NormalizedAuthenticationTypes = new HashSet<string>(StringComparer.Ordinal) { AuthenticationScheme });
            builder.Services.AddAuthentication(AuthenticationScheme).AddScheme<AuthenticationSchemeOptions, TestAuthenticationHandler>(AuthenticationScheme, _ => { });
            builder.Services.AddAuthorization();
            builder.Services.AddCShellsAspNetCore(shells => shells
                .WithAuthorization()
                .WithAssemblies(
                    typeof(Elsa.Foundation.Identity.FoundationIdentityAbstractionsFeature).Assembly,
                    typeof(PrimitivesFeature).Assembly,
                    typeof(SerializationFeature).Assembly,
                    typeof(MediatorFeature).Assembly,
                    typeof(EventsFeature).Assembly,
                    typeof(ExpressionsFeature).Assembly,
                    typeof(JavaScriptFeature).Assembly,
                    typeof(JintFeature).Assembly,
                    typeof(LiquidExpressionsFeature).Assembly,
                    typeof(Elsa.Activities.Scripting.ActivitiesScriptingFeature).Assembly,
                    typeof(ApiCapabilitiesFeature).Assembly,
                    typeof(TasksFeature).Assembly,
                    typeof(ActivitiesRuntimeHostingFeature).Assembly,
                    typeof(ActivitiesPrimitivesFeature).Assembly,
                    typeof(ActivitiesSequenceFeature).Assembly,
                    typeof(ActivitiesFlowchartFeature).Assembly,
                    typeof(ActivitiesControlFlowFeature).Assembly,
                    typeof(Elsa.Activities.DispatchWorkflow.Design.DispatchWorkflowDesignFeature).Assembly,
                    // The engine publisher still needs the authored CLR type to pin its activity contract.
                    typeof(Elsa.Activities.DispatchWorkflow.Runtime.Activities.DispatchWorkflow).Assembly,
                    typeof(GraphActivitiesDesignFeature).Assembly,
                    typeof(GraphActivitiesRuntimeHostingFeature).Assembly,
                    typeof(ActivitiesDesignApiFeature).Assembly,
                    typeof(ActivitiesDesignEntityFrameworkCoreFeature).Assembly,
                    typeof(ActivitiesDesignReconciliationFeature).Assembly,
                    typeof(ClrActivityReconciliationFeature).Assembly,
                    typeof(WorkflowDesignValidationsFeature).Assembly,
                    typeof(WorkflowsDesignApiFeature).Assembly,
                    typeof(WorkflowsDesignEntityFrameworkCoreFeature).Assembly,
                    typeof(WorkflowsPublishingFeature).Assembly,
                    typeof(WorkflowsPublishingApiFeature).Assembly,
                    typeof(PublishingEntityFrameworkCoreFeature).Assembly,
                    typeof(Elsa.Workflows.Engine.Serving.WorkflowsEngineFeature).Assembly,
                    typeof(WorkflowsRuntimeApiFeature).Assembly,
                    typeof(WorkflowsRuntimeHostingFeature).Assembly,
                    typeof(RuntimeArtifactsEntityFrameworkCoreFeature).Assembly,
                    typeof(Elsa.Workflows.Runtime.Scheduling.WorkflowsRuntimeScheduleCalculationFeature).Assembly,
                    typeof(Elsa.Activities.Scheduling.ActivitiesSchedulingFeature).Assembly,
                    typeof(Elsa.Http.HttpFeature).Assembly,
                    typeof(Elsa.Workflows.Runtime.Http.WorkflowsRuntimeStandaloneHttpFeature).Assembly,
                    typeof(Elsa.Activities.Http.ActivitiesHttpFeature).Assembly,
                    typeof(Elsa3MappingFeature).Assembly,
                    typeof(Elsa3ImportActivitiesFeature).Assembly,
                    typeof(Elsa3ImportActivitiesEntityFrameworkCoreFeature).Assembly,
                    typeof(Elsa3ImportActivitiesPublishingFeature).Assembly,
                    typeof(Elsa3.Activities.Design.Import.Reconciliation.Elsa3JsonReconciliationFeature).Assembly,
                    typeof(Elsa3ImportPublishSeamFeature).Assembly)
                .WithConfigurationProvider(configuration));

            configureServices?.Invoke(builder.Services);
            var app = builder.Build();
            app.MapShells();
            // Select the shell before authentication/authorization resolve its services. Explicit calls
            // also prevent WebApplication from automatically inserting root auth before ShellMiddleware.
            app.UseAuthentication();
            app.UseAuthorization();
            await app.StartAsync();
            IShell shell;
            try
            {
                shell = await app.Services.GetRequiredService<IShellRegistry>().GetOrActivateAsync(ShellName);
            }
            catch
            {
                // A startup task refused the shell (for example a strict folder import); release the app's stores.
                // The app was started, so stop it and drain what did activate before it is disposed (#6799).
                await StopQuietlyAsync(app);
                await app.DisposeAsync();
                throw;
            }

            // A restarted host takes over the stores and deletes them when it is disposed.
            var host = new Elsa3ImportHost(app, shell, root, warnings, withPublishing, withPublishSeam, withHttp, withConverter, libraries);
            try
            {
                await host.RequireCatalogAsync();
            }
            catch
            {
                await host.DisposeAsync();
                throw;
            }

            return host;
        }
        catch
        {
            if (existingRoot is null)
                DeleteQuietly(root);
            throw;
        }
    }

    private static Dictionary<string, string?> ShellSettings(string root, bool withPublishing, bool withPublishSeam, bool withHttp)
    {
        var features = $"CShells:Shells:{ShellName}:Features:";
        var design = Sqlite(Path.Join(root, "design.db"));
        const string hosting = WorkflowsRuntimeHostingFeature.FeatureName;
        const string artifacts = "WorkflowsRuntimeArtifactsEntityFrameworkCorePersistence";
        var settings = new Dictionary<string, string?>
        {
            [$"CShells:Shells:{ShellName}:Configuration:WebRouting:Path"] = "",
            [$"{features}ActivitiesDesignEntityFrameworkCore:ConnectionString"] = design,
            [$"{features}WorkflowsDesignEntityFrameworkCore:ConnectionString"] = design,
            [$"{features}Elsa3ImportActivitiesEntityFrameworkCore:ConnectionString"] = design,
            [$"{features}WorkflowsPublishingEntityFrameworkCore:ConnectionString"] = Sqlite(Path.Join(root, "publishing.db")),
            [$"{features}{artifacts}:ConnectionString"] = Sqlite(Path.Join(root, "runtime.db")),
            [$"{features}{artifacts}:RecoveryContinuationSigningKey"] = GeneratedKey(),
            [$"{features}{hosting}:SqlitePath"] = Path.Join(root, "engine.db"),
            [$"{features}{hosting}:Tenant"] = TenantId,
            [$"{features}Elsa3Mapping:SourceHttpTimeout"] = "00:01:40"
        };
        foreach (var feature in Features
                     .Concat(withPublishing ? ["Elsa3ImportActivitiesPublishing"] : [])
                     .Concat(withPublishSeam ? [Elsa3ImportPublishSeamFeature.Name] : [])
                     .Concat(withHttp ? ["ActivitiesHttp"] : []))
            settings.TryAdd($"{features}{feature}", null);
        return settings;
    }

    /// <summary>The features the shell enables by name. CShells adds what they depend on.</summary>
    private static readonly string[] Features =
    [
        "FoundationIdentityAbstractions",
        "Primitives",
        "Serialization",
        "Mediator",
        "Events",
        "Expressions",
        "JavaScriptExpressions",
        "JavaScriptJintEngine",
        "Liquid",
        "ActivitiesScripting",
        "ApiCapabilities",
        "Tasks",
        "ActivitiesRuntimeHosting",
        "ActivitiesPrimitives",
        "ActivitiesSequence",
        "ActivitiesFlowchart",
        "ActivitiesControlFlow",
        "ActivitiesDispatchWorkflowDesign",
        "ActivitiesGraphDesign",
        "ActivitiesGraphRuntimeHosting",
        "ActivitiesScheduling",
        "ActivitiesDesignApi",
        "ActivitiesDesignEntityFrameworkCore",
        "ActivitiesDesignReconciliation",
        "ClrActivityReconciliation",
        "WorkflowDesignValidations",
        "WorkflowsDesignApi",
        "WorkflowsDesignEntityFrameworkCore",
        "WorkflowsPublishing",
        "WorkflowsPublishingApi",
        "WorkflowsPublishingEntityFrameworkCore",
        "WorkflowsRuntimeArtifactsEntityFrameworkCorePersistence",
        "WorkflowsRuntimePublicationEntityFrameworkCorePersistence",
        "Elsa3Mapping",
        "Elsa3ImportJsonActivities",
        "Elsa3ImportActivitiesEntityFrameworkCore"
    ];

    /// <summary>Fails at once, naming what is missing, when reconciliation has not published a built-in an import needs.</summary>
    private async Task RequireCatalogAsync()
    {
        var missing = new List<string>();
        foreach (var typeKey in RequiredCatalogTypes)
        {
            var catalog = await GetJsonAsync($"design/activities/definitions?search={Uri.EscapeDataString(typeKey)}");
            var item = catalog["items"]?.AsArray().SingleOrDefault(candidate => (string?)candidate?["definition"]?["activityTypeKey"] == typeKey);
            if ((string?)item?["definition"]?["headVersionId"] is null)
                missing.Add(typeKey);
        }

        Assert.True(missing.Count == 0, $"Catalog reconciliation did not publish {string.Join(", ", missing)}; the host cannot convert an imported body.");
    }

    // ---- The import API ------------------------------------------------------------------------------------------

    /// <summary>The fixtures' Elsa 3 definitions as one export: a JSON array of the named files under <c>Fixtures</c>.</summary>
    public static string Collection(params string[] fixtureNames)
    {
        var definitions = new JsonArray();
        foreach (var name in fixtureNames)
        {
            // A fixture holds one definition, or an array of the versions that belong together.
            var fixture = JsonNode.Parse(File.ReadAllText(Path.Join(AppContext.BaseDirectory, "Fixtures", $"{name}.json")));
            foreach (var definition in fixture is JsonArray versions ? versions.Select(version => version!.DeepClone()).ToArray() : [fixture!])
                definitions.Add(definition);
        }
        return definitions.ToJsonString();
    }

    /// <summary>Uploads the named fixtures as one collection and returns its handle.</summary>
    public Task<string> UploadCollectionAsync(params string[] fixtureNames) => UploadCollectionJsonAsync(Collection(fixtureNames));

    /// <summary>Uploads an export given as JSON text (a fixture a test adapted, such as a stub server's URL); returns its handle.</summary>
    /// <param name="alsoAsWorkflow">The definition ids of the reusable workflows that also import as a workflow.</param>
    public async Task<string> UploadCollectionJsonAsync(string collection, params string[] alsoAsWorkflow)
    {
        var query = string.Join('&', alsoAsWorkflow.Select(id => $"alsoAsWorkflow={Uri.EscapeDataString(id)}"));
        using var request = Request(HttpMethod.Post, $"{ImportRoute}/collections?{query}");
        request.Content = new StringContent(collection, Encoding.UTF8, "application/json");
        using var response = await Client.SendAsync(request);
        return Required(await ReadSuccessAsync(response, "upload"), "collectionHandle");
    }

    /// <summary>The collection's plan id and every source version id it analyzed.</summary>
    public async Task<(string PlanId, IReadOnlyList<JsonNode> Items)> AnalyzeAsync(string collectionHandle)
    {
        var page = await GetJsonAsync($"{ImportRoute}/collections/{Uri.EscapeDataString(collectionHandle)}/analysis?limit=500");
        return (Required(page, "planId"), page["items"]!.AsArray().Select(item => item!).ToArray());
    }

    /// <summary>Expands <paramref name="sourceVersionIds"/> to its dependency closure; returns the readiness.</summary>
    public async Task<JsonNode> SelectAsync(string collectionHandle, string planId, params string[] sourceVersionIds) =>
        await PostAsync($"{ImportRoute}/collections/{Uri.EscapeDataString(collectionHandle)}/selection", new JsonObject
        {
            ["planId"] = planId,
            ["selectedSourceVersionIds"] = new JsonArray(sourceVersionIds.Select(id => (JsonNode?)id).ToArray())
        });

    /// <summary>Applies the selection under <paramref name="idempotencyKey"/>; returns the answer whatever its status.</summary>
    public async Task<ApplyResponse> ApplyAsync(string collectionHandle, string planId, string idempotencyKey, params string[] sourceVersionIds)
    {
        using var response = await Send(HttpMethod.Post, $"{ImportRoute}/collections/{Uri.EscapeDataString(collectionHandle)}/apply", new JsonObject
        {
            ["planId"] = planId,
            ["selectedSourceVersionIds"] = new JsonArray(sourceVersionIds.Select(id => (JsonNode?)id).ToArray()),
            ["idempotencyKey"] = idempotencyKey
        });
        var content = await response.Content.ReadAsStringAsync();
        return new(response.StatusCode, Body(content));
    }

    /// <summary>Uploads, analyzes, selects and applies every source version of the named fixtures.</summary>
    public async Task<(ApplyResponse Apply, IReadOnlyList<JsonNode> Items)> ImportAsync(string idempotencyKey, params string[] fixtureNames)
    {
        var handle = await UploadCollectionAsync(fixtureNames);
        var (planId, items) = await AnalyzeAsync(handle);
        var all = items.Select(item => Required(item, "sourceVersionId")).ToArray();
        await SelectAsync(handle, planId, all);
        return (await ApplyAsync(handle, planId, idempotencyKey, all), items);
    }

    /// <summary>The Elsa 3 source version id of the caller <see cref="CallerOf"/> generates for a reusable version.</summary>
    public static string CallerSourceVersionId(string reusableSourceVersionId) => $"{reusableSourceVersionId}-caller-v1";

    /// <summary>
    /// The Elsa 4 workflow version id that caller imports as on a host running the current converter revision
    /// (spec 235 R-8: above revision 0 the id is derived from the source version id and the revision).
    /// </summary>
    public static string CallerVersionId(string reusableSourceVersionId) =>
        ReusableActivityImportIdentity.WorkflowVersion(
            CallerSourceVersionId(reusableSourceVersionId),
            Elsa3.Mapping.Services.Elsa3ConverterRevision.CurrentRevision);

    /// <summary>
    /// A generated Elsa 3 caller of reusable version <paramref name="reusableSourceVersionId"/> in
    /// <paramref name="collection"/>: a workflow whose flowchart holds one step <c>call</c>, that reusable, with each of
    /// <paramref name="inputs"/> bound to a literal of the type the reusable declares. A reusable imports as an activity
    /// only, so a test runs its body from a workflow that uses it (running an activity directly is #6325).
    /// </summary>
    public static JsonObject CallerOf(string reusableSourceVersionId, JsonArray collection, IReadOnlyDictionary<string, string>? inputs = null)
    {
        var reusable = collection.Single(definition => Required(definition, "id") == reusableSourceVersionId)!;
        var declared = (reusable["inputs"]?.AsArray() ?? []).ToDictionary(input => Required(input, "name"), input => Required(input, "type"), StringComparer.Ordinal);
        var call = Node("call", Required(reusable, "definitionId"));
        call["version"] = (int)reusable["version"]!;
        call["workflowDefinitionVersionId"] = reusableSourceVersionId;
        foreach (var (name, literal) in inputs ?? new Dictionary<string, string>())
            call[name] = new JsonObject { ["typeName"] = declared[name], ["expression"] = new JsonObject { ["type"] = "Literal", ["value"] = literal } };
        var root = Node("caller-root", "Elsa.Flowchart");
        root["activities"] = new JsonArray(call);
        root["connections"] = new JsonArray();
        var definitionId = $"{reusableSourceVersionId}-caller";
        return new JsonObject
        {
            ["id"] = CallerSourceVersionId(reusableSourceVersionId),
            ["definitionId"] = definitionId,
            ["name"] = definitionId,
            ["createdAt"] = "1970-01-01T00:00:00Z",
            ["version"] = 1,
            ["toolVersion"] = "3.6.0",
            ["variables"] = new JsonArray(),
            ["inputs"] = new JsonArray(),
            ["outputs"] = new JsonArray(),
            ["outcomes"] = new JsonArray(),
            ["customProperties"] = new JsonObject(),
            ["isReadonly"] = false,
            ["isSystem"] = false,
            ["isLatest"] = true,
            ["isPublished"] = true,
            ["options"] = new JsonObject { ["usableAsActivity"] = false },
            ["root"] = root
        };

        static JsonObject Node(string id, string type) => new()
        {
            ["id"] = id,
            ["nodeId"] = id,
            ["name"] = id,
            ["type"] = type,
            ["version"] = 1,
            ["customProperties"] = new JsonObject { ["canStartWorkflow"] = false, ["runAsynchronously"] = false },
            ["metadata"] = new JsonObject
            {
                ["designer"] = new JsonObject
                {
                    ["position"] = new JsonObject { ["x"] = 0, ["y"] = 0 },
                    ["size"] = new JsonObject { ["width"] = 100, ["height"] = 50 }
                }
            }
        };
    }

    /// <summary>
    /// Imports every source version of the named fixtures together with a generated caller of reusable version
    /// <paramref name="reusableSourceVersionId"/> (<see cref="CallerOf"/>), then publishes the caller. The items leave the
    /// caller out.
    /// </summary>
    public async Task<(ApplyResponse Apply, IReadOnlyList<JsonNode> Items, PublishedWorkflow Caller)> ImportCalledAsync(
        string idempotencyKey,
        string reusableSourceVersionId,
        IReadOnlyDictionary<string, string>? inputs,
        params string[] fixtureNames)
    {
        var collection = JsonNode.Parse(Collection(fixtureNames))!.AsArray();
        collection.Add(CallerOf(reusableSourceVersionId, collection, inputs));
        var handle = await UploadCollectionJsonAsync(collection.ToJsonString());
        var (planId, items) = await AnalyzeAsync(handle);
        var all = items.Select(item => Required(item, "sourceVersionId")).ToArray();
        await SelectAsync(handle, planId, all);
        var apply = await ApplyAsync(handle, planId, idempotencyKey, all);
        if ((int)apply.StatusCode >= 300)
            throw new Xunit.Sdk.XunitException($"The import with the caller of '{reusableSourceVersionId}' was refused: {apply.Body.ToJsonString()}");
        var callerSourceVersionId = CallerSourceVersionId(reusableSourceVersionId);
        var callerItem = items.Single(item => Required(item, "sourceVersionId") == callerSourceVersionId);
        var caller = await PublishWorkflowAsync(Required(callerItem, "workflowVersionId"));
        return (apply, items.Where(item => Required(item, "sourceVersionId") != callerSourceVersionId).ToArray(), caller);
    }

    /// <summary>
    /// Uploads the named fixtures, analyzes them and applies <paramref name="sourceVersionIds"/> (every analyzed source
    /// version when none are named) under <paramref name="idempotencyKey"/>; <paramref name="beforeApply"/> runs between
    /// the analysis and the apply. With <paramref name="callerOf"/>, the collection also holds the generated caller of that
    /// reusable version (<see cref="CallerOf"/>).
    /// </summary>
    public async Task<ImportAttempt> ImportSelectionAsync(
        string idempotencyKey,
        string[] fixtureNames,
        string[]? sourceVersionIds = null,
        Action<IReadOnlyList<JsonNode>>? beforeApply = null,
        string? callerOf = null)
    {
        var collection = JsonNode.Parse(Collection(fixtureNames))!.AsArray();
        if (callerOf is not null)
            collection.Add(CallerOf(callerOf, collection));
        var handle = await UploadCollectionJsonAsync(collection.ToJsonString());
        var (planId, items) = await AnalyzeAsync(handle);
        var selection = sourceVersionIds ?? items.Select(item => Required(item, "sourceVersionId")).ToArray();
        beforeApply?.Invoke(items);
        return new(handle, planId, selection, items, await ApplyAsync(handle, planId, idempotencyKey, selection.ToArray()));
    }

    /// <summary>Applies <paramref name="attempt"/>'s selection again under <paramref name="idempotencyKey"/>.</summary>
    public Task<ApplyResponse> ReplayAsync(ImportAttempt attempt, string idempotencyKey) =>
        ApplyAsync(attempt.Handle, attempt.PlanId, idempotencyKey, attempt.Selection.ToArray());

    /// <summary>The import status under <paramref name="idempotencyKey"/>; its answer whatever its status.</summary>
    public async Task<(HttpStatusCode StatusCode, JsonNode Body)> GetImportStatusAsync(string idempotencyKey)
    {
        using var response = await Send(HttpMethod.Get, $"{ImportRoute}/imports/{Uri.EscapeDataString(idempotencyKey)}");
        return (response.StatusCode, Body(await response.Content.ReadAsStringAsync()));
    }

    // ---- Publishing and runs -------------------------------------------------------------------------------------

    /// <summary>Publishes an imported workflow version through the Publishing API.</summary>
    public async Task<PublishedWorkflow> PublishWorkflowAsync(string workflowVersionId)
    {
        var published = await PostAsync($"publishing/workflows/{Uri.EscapeDataString(workflowVersionId)}/publish", new JsonObject());
        return new(workflowVersionId, Required(published, "artifactId"), Required(published, "sourceReferenceId"));
    }

    /// <summary>Publishes a copy of a version whose runs record the values of their steps, which an Elsa 3 document cannot ask for.</summary>
    public async Task<PublishedWorkflow> PublishWithRecordedValuesAsync(string workflowVersionId)
    {
        var state = (await GetJsonAsync($"design/workflows/versions/{Uri.EscapeDataString(workflowVersionId)}"))["state"]!.DeepClone();
        if (state["strategyOptions"] is null) state["strategyOptions"] = new JsonObject();
        state["strategyOptions"]!["valueRecording"] = new JsonObject();
        var copy = await PostAsync("design/workflows/definitions/submit", new JsonObject { ["name"] = $"{workflowVersionId} with recorded values", ["state"] = state });
        return await PublishWorkflowAsync(Required(copy, "version", "id"));
    }

    /// <summary>
    /// The active publication of <paramref name="definitionId"/>'s default slot and its source reference, read in the
    /// host's persistence scope; null when the slot has none.
    /// </summary>
    public async Task<(PublishedWorkflow Workflow, WorkflowExecutableSourceReference Reference)?> ActivePublicationAsync(string definitionId)
    {
        await using var scope = await Shell.ServiceProvider.GetRequiredService<IPersistenceOperationScopeFactory>()
            .CreateAsync(new PersistenceScope(TenantId));
        var services = scope.ServiceProvider;
        var slot = await services.GetRequiredService<IWorkflowActivationAuthority>().FindAsync(definitionId, "default");
        if (slot?.ActiveActivationId is not { } publicationId)
            return null;
        var record = await services.GetRequiredService<Elsa.Workflows.Publishing.Core.Contracts.IPublicationRecordStore>().FindAsync(publicationId);
        if (record?.SourceReferenceId is not { } sourceReferenceId)
            return null;
        var reference = await services.GetRequiredService<IWorkflowExecutableSourceReferenceReader>().FindAsync(sourceReferenceId);
        return reference is null ? null : (new PublishedWorkflow(record.WorkflowDefinitionVersionId, record.ArtifactId, sourceReferenceId), reference);
    }

    /// <summary>Every publication record of <paramref name="definitionId"/>'s default slot, read in the host's persistence scope.</summary>
    public async Task<IReadOnlyCollection<Elsa.Workflows.Publishing.Core.Models.PublicationRecord>> PublicationRecordsAsync(string definitionId)
    {
        await using var scope = await Shell.ServiceProvider.GetRequiredService<IPersistenceOperationScopeFactory>()
            .CreateAsync(new PersistenceScope(TenantId));
        var services = scope.ServiceProvider;
        var slot = await services.GetRequiredService<IWorkflowActivationAuthority>().FindAsync(definitionId, "default");
        return slot is null ? [] : await services.GetRequiredService<Elsa.Workflows.Publishing.Core.Contracts.IPublicationRecordStore>().ListBySlotAsync(slot.SlotId);
    }

    /// <summary>Starts a published workflow with <paramref name="inputs"/> through the runtime API; returns its execution id.</summary>
    public async Task<string> ExecuteAsync(PublishedWorkflow workflow, JsonObject? inputs = null)
    {
        var started = await PostAsync($"runtime/workflows/executables/{Uri.EscapeDataString(workflow.ArtifactId)}/execute", new JsonObject
        {
            ["sourceReferenceId"] = workflow.SourceReferenceId,
            ["inputs"] = inputs ?? new JsonObject()
        });
        return Required(started, "workflowExecutionId");
    }

    /// <summary>Starts the workflow and waits for its run to settle.</summary>
    public async Task<RunState> RunAsync(PublishedWorkflow workflow, JsonObject? inputs = null) =>
        await WaitForSettledAsync(await ExecuteAsync(workflow, inputs));

    /// <summary>The exact run and its bounded committed activity summaries.</summary>
    public async Task<RunState> ReadRunAsync(string workflowExecutionId)
    {
        var route = $"runtime/workflows/instances/{Uri.EscapeDataString(workflowExecutionId)}";
        if (await FindJsonAsync(route) is not { } details)
            return new([], null);
        var instance = details["instance"].Deserialize<RunInstance>(Runs)!;
        // A run has no activity page before its first commit.
        var page = await FindJsonAsync($"{route}/activity-executions?limit={RuntimeStorePageRequest.MaximumLimit}");
        var items = page?["items"]!.AsArray() ?? [];
        Assert.Equal((int?)page?["totalCount"] ?? 0, items.Count);
        return new(items.Select(item => item!["execution"].Deserialize<RunActivity>(Runs)!).ToArray(), instance,
            instance.Status == WorkflowExecutionStatus.Running ? null : ReadVariables(details));
    }

    /// <summary>The run's workflow variables by key (spec 1266). A redacted variable is left out.</summary>
    private static IReadOnlyDictionary<string, ValueEnvelope>? ReadVariables(JsonNode details)
    {
        if (details["variables"] is not JsonArray variables)
            return null;
        var type = new ValueTypeDescriptor("Object");
        var values = new Dictionary<string, ValueEnvelope>(StringComparer.Ordinal);
        foreach (var variable in variables.OfType<JsonObject>().Where(variable => variable["isRedacted"]?.GetValue<bool>() != true))
            values[variable["key"]!.GetValue<string>()] = variable["presence"]?.GetValue<string>() switch
            {
                "present" => ValueEnvelope.Inline(type, JsonSerializer.SerializeToElement(variable["value"]), ValueProtectionPolicy.InstanceInline),
                "null" => ValueEnvelope.Null(type, ValueProtectionPolicy.InstanceInline),
                _ => ValueEnvelope.Absent(type, ValueProtectionPolicy.InstanceInline)
            };
        return values;
    }

    /// <summary>
    /// Generous because the tests run on a shared machine whose parallel sessions compete for the CPU (AGENTS.md,
    /// "Builds on a shared machine"). No test relies on reaching it.
    /// </summary>
    private static readonly TimeSpan SettleTimeout = TimeSpan.FromSeconds(60);

    /// <summary>
    /// Polls the run's committed state until its workflow is completed, faulted or cancelled; the drain may outlive the
    /// request that started it.
    /// </summary>
    public async Task<RunState> WaitForSettledAsync(string workflowExecutionId)
    {
        var deadline = Stopwatch.StartNew();
        while (true)
        {
            var run = await ReadRunAsync(workflowExecutionId);
            if (run.Workflow?.Status is WorkflowExecutionStatus.Completed or WorkflowExecutionStatus.Faulted or WorkflowExecutionStatus.Cancelled)
                return await ReadRunAsync(workflowExecutionId);
            Assert.True(deadline.Elapsed < SettleTimeout, $"Run '{workflowExecutionId}' did not settle: {run.Describe()}.");
            await Task.Delay(100);
        }
    }

    /// <summary>Resolves one imported graph-body occurrence in the exact published executable.</summary>
    public async Task<string> ResolveBodyNodeIdAsync(PublishedWorkflow workflow, string authoredOccurrenceId)
    {
        var executable = await ReadAsync(services => services.GetRequiredService<IWorkflowExecutableStore>()
            .FindAsync(workflow.ArtifactId).AsTask());
        Assert.NotNull(executable);
        return Assert.Single(executable.Nodes, node =>
            node.Metadata.TryGetValue("activity.invocationOrigin", out var origin) &&
            JsonSerializer.Deserialize<ActivityInvocationOriginSegment[]>(origin)?
                .LastOrDefault(segment => segment.Kind == ActivityInvocationOriginSegmentKind.NestedPlacement)?.Id == authoredOccurrenceId)
            .ExecutableNodeId;
    }

    /// <summary>Waits until the engine has committed the start of one activity that has yet to complete.</summary>
    public async Task WaitForActiveNodeAsync(string workflowExecutionId, string executableNodeId)
    {
        using var deadline = new CancellationTokenSource(SettleTimeout);
        while (true)
        {
            var run = await ReadRunAsync(workflowExecutionId);
            Assert.True(run.Workflow?.Status is null or WorkflowExecutionStatus.Running, run.Describe());
            if (run.Activities.Any(activity => activity.ExecutableNodeId == executableNodeId && activity.Status == ActivityExecutionStatus.Running))
                return;
            await Task.Delay(100, deadline.Token);
        }
    }

    /// <summary>Waits for the one engine run started for an imported definition.</summary>
    public async Task<(ActorView View, WorkflowRunHeader Run)> WaitForActorAsync(string definitionId)
    {
        var reads = Shell.ServiceProvider.GetRequiredService<EngineRuns>();
        using var deadline = new CancellationTokenSource(SettleTimeout);
        while (true)
        {
            var candidates = await reads.ListAsync(definitionId, deadline.Token).ToListAsync(deadline.Token);
            if (candidates.Count != 0)
                return Assert.Single(candidates);
            await Task.Delay(100, deadline.Token);
        }
    }

    /// <summary>
    /// The fault a faulted run ended with, as the engine committed it: its retained code and message, else its fault
    /// description, else its fault code; null for any other run.
    /// </summary>
    public async Task<string?> ReadFaultAsync(string workflowExecutionId)
    {
        var runs = Shell.ServiceProvider.GetRequiredService<EngineRuns>();
        var actor = new ActorRef(workflowExecutionId);
        var (_, run) = await runs.GetAsync(actor);
        if (run is not { View.Header: { Status: ActorStatus.Faulted } header } faulted)
            return null;
        if (header.EndedAt is { } endedAt && await runs.ReadTerminalOutputAsync(actor, endedAt, includeValues: true) is { Values: { } values })
            return Encoding.UTF8.GetString(values);
        return header.Fault ?? faulted.Run.SubStatus;
    }

    /// <summary>
    /// The fault a run ended with and the messages of its faulted steps. The run read gives only the fault's code; the
    /// message is on the incident the faulted step raised (#6727), read from its inspection.
    /// </summary>
    public async Task<string> ReadFaultMessagesAsync(RunState run)
    {
        var fault = await ReadFaultAsync(run.Workflow!.WorkflowExecutionId) ?? throw new Xunit.Sdk.XunitException($"The run has no fault: {run.Describe()}.");
        var messages = new List<string> { fault };
        foreach (var activity in run.Activities.Where(activity => activity.Status == ActivityExecutionStatus.Faulted))
        {
            var detail = await GetJsonAsync($"runtime/workflows/instances/{Uri.EscapeDataString(activity.WorkflowExecutionId)}/activity-executions/{Uri.EscapeDataString(activity.ActivityExecutionId)}");
            messages.AddRange((detail["incidents"]?.AsArray() ?? []).Select(incident => (string?)incident?["message"]).OfType<string>());
        }
        return string.Join("\n", messages);
    }

    /// <summary>The run's committed journal entries, in order.</summary>
    public async Task<IReadOnlyList<string>> ReadJournalAsync(string workflowExecutionId)
    {
        var runs = Shell.ServiceProvider.GetRequiredService<EngineRuns>();
        var entries = new List<string>();
        PageToken? from = null;
        do
        {
            var page = await runs.TailAsync(new ActorRef(workflowExecutionId), from);
            entries.AddRange(page.Items.Select(item => item.Entry));
            from = page.Next;
        } while (from is not null);
        return entries;
    }

    /// <summary>The workflow outputs the completed run committed, by name; null for a run that has not completed or committed none.</summary>
    public async Task<JsonObject?> ReadOutputsAsync(string workflowExecutionId)
    {
        var runs = Shell.ServiceProvider.GetRequiredService<EngineRuns>();
        var actor = new ActorRef(workflowExecutionId);
        var (_, run) = await runs.GetAsync(actor);
        if (run?.View.Header is not { Status: ActorStatus.Finished, EndedAt: { } endedAt })
            return null;
        var output = await runs.ReadTerminalOutputAsync(actor, endedAt, includeValues: true);
        return output?.Values is { } values ? JsonNode.Parse(values)?.AsObject() : null;
    }

    /// <summary>
    /// The value a step's input or output held, by input key or output name, read as an operator reads it: inspection lists
    /// the recorded value and the payload route returns it.
    /// </summary>
    public async Task<JsonNode?> ReadStepValueAsync(RunActivity step, string subject, string name)
    {
        var path = $"runtime/workflows/instances/{Uri.EscapeDataString(step.WorkflowExecutionId)}/activity-executions/{Uri.EscapeDataString(step.ActivityExecutionId)}";
        var inspection = await GetJsonAsync(path);
        var recorded = inspection["valueSnapshots"]!.AsArray().LastOrDefault(value =>
                (string?)value!["subject"] == subject && ((string?)value["inputKey"] ?? (string?)value["name"]) == name)
            ?? throw new Xunit.Sdk.XunitException($"Step '{step.ExecutableNodeId}' has no recorded {subject} '{name}': {inspection.ToJsonString()}");
        return (await GetJsonAsync($"{path}/value-evidence/{Uri.EscapeDataString(Required(recorded, "evidenceId"))}/payload"))["payload"];
    }

    // ---- HTTP ----------------------------------------------------------------------------------------------------

    private HttpRequestMessage Request(HttpMethod method, string path)
    {
        var request = new HttpRequestMessage(method, path);
        request.Headers.Add(PermissionsHeader, string.Join(' ', Permissions));
        return request;
    }

    public async Task<HttpResponseMessage> Send(HttpMethod method, string path, JsonNode? body = null)
    {
        using var request = Request(method, path);
        if (body is not null)
            request.Content = JsonContent.Create(body, options: Web);
        return await Client.SendAsync(request);
    }

    public async Task<JsonNode> GetJsonAsync(string path)
    {
        using var response = await Send(HttpMethod.Get, path);
        return await ReadSuccessAsync(response, $"GET {path}");
    }

    private async Task<JsonNode?> FindJsonAsync(string path)
    {
        using var response = await Send(HttpMethod.Get, path);
        return response.StatusCode == HttpStatusCode.NotFound ? null : await ReadSuccessAsync(response, $"GET {path}");
    }

    public async Task<JsonNode> PostAsync(string path, JsonNode body)
    {
        using var response = await Send(HttpMethod.Post, path, body);
        // A server error's cause is only in the host's log; name it in the failure.
        return await ReadSuccessAsync(response, (int)response.StatusCode >= 500
            ? $"POST {path} (log: {string.Join(" | ", Warnings.Entries.TakeLast(3))})"
            : $"POST {path}");
    }

    private static async Task<JsonNode> ReadSuccessAsync(HttpResponseMessage response, string what)
    {
        var content = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, $"{what} returned {(int)response.StatusCode}: {content}");
        return JsonNode.Parse(content)!;
    }

    /// <summary>A response body as JSON; an empty object for an empty body, as a 403 has.</summary>
    private static JsonNode Body(string content) =>
        string.IsNullOrWhiteSpace(content) ? new JsonObject() : JsonNode.Parse(content) ?? new JsonObject();

    public static string Required(JsonNode? node, params string[] path)
    {
        foreach (var segment in path)
            node = node?[segment];
        return (string?)node ?? throw new InvalidOperationException($"The response lacks '{string.Join('.', path)}'.");
    }

    // ---- Stores --------------------------------------------------------------------------------------------------

    /// <summary>Runs <paramref name="read"/> against the shell's services in a fresh scope.</summary>
    public async Task<T> ReadAsync<T>(Func<IServiceProvider, Task<T>> read)
    {
        await using var scope = Shell.ServiceProvider.CreateAsyncScope();
        return await read(scope.ServiceProvider);
    }

    /// <summary>The number of rows of every table of the shared design database, by table.</summary>
    public async Task<IReadOnlyDictionary<string, long>> CountDesignRowsAsync()
    {
        await using var connection = new SqliteConnection($"Data Source={DesignDatabase};Mode=ReadOnly;Pooling=False");
        await connection.OpenAsync();
        var tables = new List<string>();
        await using (var command = connection.CreateCommand())
        {
            command.CommandText = "SELECT name FROM sqlite_master WHERE type = 'table' AND name NOT LIKE 'sqlite_%' AND name NOT LIKE '__EF%'";
            await using var reader = await command.ExecuteReaderAsync();
            while (await reader.ReadAsync())
                tables.Add(reader.GetString(0));
        }

        var counts = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var table in tables)
        {
            await using var command = connection.CreateCommand();
            command.CommandText = $"SELECT COUNT(*) FROM \"{table}\"";
            counts[table] = (long)(await command.ExecuteScalarAsync())!;
        }

        return counts;
    }

    /// <summary>Deletes the stores' folder, for a test whose restart failed (see <see cref="RestartAsync"/>).</summary>
    public void DeleteStores() => DeleteQuietly(_root);

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
            return;
        _disposed = true;
        try
        {
            Client.Dispose();
            try
            {
                // Run the normal shell terminators so a restart can claim the same SQLite store.
                var registry = _app.Services.GetRequiredService<IShellRegistry>();
                var drain = await registry.DrainAsync(Shell);
                await drain.WaitAsync();
                await _app.StopAsync();
            }
            finally
            {
                await _app.DisposeAsync();
            }
        }
        finally
        {
            if (_ownsRoot)
                DeleteQuietly(_root);
        }
    }

    /// <summary>How long one shell, and the app, get to stop after a failed start.</summary>
    private static readonly TimeSpan StopBudget = TimeSpan.FromSeconds(45);

    /// <summary>
    /// Drains every active shell and stops the app, best effort and bounded: the start failure is what the test sees.
    /// </summary>
    private static async Task StopQuietlyAsync(WebApplication app)
    {
        var registry = app.Services.GetRequiredService<IShellRegistry>();
        foreach (var active in registry.GetActiveShells().ToArray())
        {
            try
            {
                var drain = await registry.DrainAsync(active).WaitAsync(StopBudget);
                await drain.WaitAsync().WaitAsync(StopBudget);
            }
            catch (Exception)
            {
            }
        }

        try
        {
            using var stopping = new CancellationTokenSource(StopBudget);
            await app.StopAsync(stopping.Token);
        }
        catch (Exception)
        {
        }
    }

    /// <summary>
    /// A pooled connection string. Without a pool every command opens the file afresh and SQLite parses the whole schema
    /// again, a few milliseconds of CPU per statement, which made a host's start and idle loops several times dearer
    /// (#6831). <see cref="DeleteQuietly"/> clears these pools, so the files are released before the folder is deleted.
    /// </summary>
    private static string Sqlite(string path) => $"Data Source={path}";

    private sealed class FixedConverterRevision(int revision) : IElsa3ConverterRevision
    {
        public int Current => revision;
    }

    /// <summary>A key generated per host: plain hex, at least 32 bytes, so no key material is written into a test.</summary>
    private static string GeneratedKey() => $"{Guid.NewGuid():N}{Guid.NewGuid():N}";

    private static void DeleteQuietly(DirectoryInfo directory)
    {
        try
        {
            // The pools hold their files open; only this host's databases are cleared, not the other tests' hosts.
            foreach (var database in directory.Exists ? directory.GetFiles("*.db") : [])
            {
                using var pooled = new SqliteConnection(Sqlite(database.FullName));
                SqliteConnection.ClearPool(pooled);
            }

            directory.Delete(recursive: true);
        }
        catch (IOException)
        {
            // A SQLite handle can outlive the host for a moment; the temp folder is cleaned later.
        }
        catch (UnauthorizedAccessException)
        {
            // As above.
        }
    }

    /// <summary>Collects every warning and error any logger of the host writes.</summary>
    public sealed class WarningLog : ILoggerProvider
    {
        private readonly System.Collections.Concurrent.ConcurrentQueue<string> _entries = new();

        public IReadOnlyList<string> Entries => _entries.ToArray();

        public ILogger CreateLogger(string categoryName) => new Logger(categoryName, _entries);

        public void Dispose() { }

        private sealed class Logger(string category, System.Collections.Concurrent.ConcurrentQueue<string> entries) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
            // The folder import's summary and conversion-warning lines are Information; the tests assert them (spec 235).
            public bool IsEnabled(LogLevel logLevel) =>
                logLevel >= LogLevel.Warning
                || (logLevel == LogLevel.Information && category.StartsWith("Elsa3.Activities.Design.Import.Reconciliation", StringComparison.Ordinal));

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            {
                if (IsEnabled(logLevel))
                    entries.Enqueue($"{logLevel} {category}: {formatter(state, exception)}{(exception is null ? string.Empty : $" ({exception.GetType().Name}: {exception.Message}{(exception.InnerException is null ? string.Empty : $" <- {exception.InnerException.Message}")})")}");
            }
        }
    }

    /// <summary>A lock provider for one process, which is all one test host needs.</summary>
    private sealed class ProcessLockProvider(Func<string, CancellationToken, Task>? beforeAcquireLock) : IDistributedLockProvider
    {
        public IDistributedSynchronizationHandle? TryAcquireLock(string name, TimeSpan? timeout = null, CancellationToken cancellationToken = default) => new Handle();
        public ValueTask<IDistributedSynchronizationHandle?> TryAcquireLockAsync(string name, TimeSpan? timeout = null, CancellationToken cancellationToken = default) => ValueTask.FromResult<IDistributedSynchronizationHandle?>(new Handle());
        public async ValueTask<IDistributedSynchronizationHandle> AcquireLockAsync(string name, TimeSpan? timeout = null, CancellationToken cancellationToken = default)
        {
            if (beforeAcquireLock is not null)
                await beforeAcquireLock(name, cancellationToken);
            return new Handle();
        }

        private sealed class Handle : IDistributedSynchronizationHandle
        {
            public CancellationToken HandleLostToken => CancellationToken.None;
            public void Dispose() { }
            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }

    /// <summary>
    /// Authenticates every request as a user of the host's tenant holding the permissions the request's header names
    /// (<see cref="Permissions"/>).
    /// </summary>
    private sealed class TestAuthenticationHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var permissions = Request.Headers[PermissionsHeader].ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var claims = new List<Claim>
            {
                new(ClaimTypes.NameIdentifier, "elsa3-importer"),
                new(IdentityClaimTypes.Normalized, "v1"),
                new(IdentityClaimTypes.TenantId, TenantId)
            };
            claims.AddRange(permissions.Select(permission => new Claim(IdentityClaimTypes.Permission, permission)));
            var principal = new ClaimsPrincipal(new ClaimsIdentity(claims, Scheme.Name));
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(principal, Scheme.Name)));
        }
    }
}
