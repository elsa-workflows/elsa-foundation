using Elsa.Actors.Hosting;
using Elsa.Workflows.Engine.Model.WorkflowActors;
using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore;
using Elsa.Workflows.Engine.Persistence.Sqlite;
using Elsa.Workflows.Engine.Serving;
using System.Data.Common;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CShells;
using CShells.DependencyInjection;
using CShells.Features;
using CShells.Lifecycle;
using Elsa.Workflows.Engine.Hosting;
using Elsa.Api.Capabilities;
using Elsa.Api.Capabilities.Contracts;
using Elsa.Events;
using Elsa.Foundation.Identity.Core.Authorization;
using Elsa.Foundation.Identity.Core.Security;
using Microsoft.Extensions.Logging.Abstractions;
using Elsa.Workflows.Runtime.Api.ValueAccess;
using Elsa.Foundation.Identity.Security;
using Elsa.Foundation.Identity.Extensions;
using Elsa.Workflows.Design.Validations;
using Elsa.Workflows.Publishing;
using Elsa.Workflows.Runtime.Api.Authorization;
using Elsa.Workflows.Runtime.Api.Handlers;
using Elsa.Workflows.Runtime.Api.Models;
using Elsa.Workflows.Runtime.Api.Requests;
using Elsa.Persistence.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Engine.Serving.ActivationStrategies;
using Elsa.Workflows.Runtime.Core.Exceptions;
using Elsa.Persistence.Core.Extensions;
using Elsa.Persistence.Core.Models;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Inspection.Core;
using Elsa.Workflows.Runtime.Api;
using Elsa.Workflows.Runtime.Api.Runs;
using Elsa.Workflows.Runtime.Services.Executables;
using Elsa.Workflows.Runtime.Services.Values;
using Elsa.Workflows.Runtime.Services.Recovery;
using Elsa.Actors.Core;
using Elsa.Workflows.Engine.Core;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;
using static Elsa.Workflows.Engine.Hosting.Testing.Compiled;
using Native = Elsa.Workflows.Engine.Model;

namespace Elsa.Workflows.Engine.Hosting.Tests;

/// <summary>An engine shell's Runs list: the engine's runs in the host's tenant, through the runtime API's own list.</summary>
public sealed class EngineRunListTests
{
    private const string Tenant = "default";
    private static readonly BoundScope Scope = EmbeddedActorTenant.Bind(Tenant);

    /// <summary>The foundation's reads over fixed views, two to a page, so a list reads every page.</summary>
    private class Reads(params ActorView[] views) : IActorReads, IActorTerminalOutputReads, IActorCommittedStateReads
    {
        public string? CommittedState { get; init; }

        public ValueTask<CommittedActorCheckpoint?> ReadCommittedStateAsync(BoundScope scope, ActorRef actor, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult<CommittedActorCheckpoint?>(CommittedState is null ? null : new("", CommittedState, ActorStatus.Finished, false));

        public List<ActorQuery> Queries { get; } = [];
        public List<(BoundScope Scope, ActorRef Actor)> Gets { get; } = [];
        public List<(BoundScope Scope, ActorRef Actor)> Tails { get; } = [];
        public Func<ActorRef, ActorView?>? PointResult { get; init; }
        public Action? ReadTail { get; set; }
        public JournalCancellation? Cancellation { get; set; }
        public IReadOnlyDictionary<string, JournalEntry[]> Journal { get; init; } = new Dictionary<string, JournalEntry[]>();
        public ActorTerminalOutput? TerminalOutput { get; init; }

        public ValueTask<ActorTerminalOutput?> ReadTerminalOutputAsync(BoundScope scope, ActorRef actor, long endedAt,
            bool includeValues, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(includeValues && TerminalOutput?.CapturedAt == endedAt ? TerminalOutput : null);

        public ValueTask<ActorView?> GetAsync(BoundScope scope, ActorRef actor, CancellationToken cancellationToken = default)
        {
            Gets.Add((scope, actor));
            return ValueTask.FromResult(PointResult is { } get ? get(actor) : views.FirstOrDefault(view => view.Header.Ref == actor));
        }

        public ValueTask<Page<ActorView>> ListAsync(BoundScope scope, ActorQuery query, PageToken? from = null, CancellationToken cancellationToken = default)
        {
            Queries.Add(query);
            var matching = views.Where(view => view.Header.Type == query.Type && (query.Status is null || view.Header.Status == query.Status) &&
                (query.From is null || Time(view) >= query.From) && (query.To is null || Time(view) <= query.To) &&
                (query.Labels is null || query.Labels.All(label => view.Header.Labels.GetValueOrDefault(label.Key) == label.Value))).ToArray();
            if (query.Order == ActorListOrder.NewestFirst) matching = matching.OrderByDescending(Time).ToArray();
            var skip = from is { } token ? int.Parse(token.Value) : 0;
            var page = matching.Skip(skip).Take(2).ToArray();
            return ValueTask.FromResult(new Page<ActorView>(page.Select((view, index) => view with { Continuation = new PageToken((skip + index + 1).ToString()), ListedAt = Time(view) }).ToArray(),
                skip + 2 < matching.Length ? new PageToken((skip + 2).ToString()) : null, 1_000));

            static long Time(ActorView view) => view.Header.EndedAt ??
                Elsa.Workflows.Engine.Model.WorkflowActors.WorkflowActor.DescribeRun(view.Header)?.StartedAt?.ToUnixTimeMilliseconds() ?? 0;
        }

        public ValueTask<Page<JournalEntry>> TailAsync(BoundScope scope, ActorRef actor, PageToken? from = null, CancellationToken cancellationToken = default)
        {
            Tails.Add((scope, actor));
            var skip = from is { } token ? int.Parse(token.Value) : 0;
            var entries = Journal.GetValueOrDefault(actor.Id) ?? [];
            var items = entries.Skip(skip).Take(2).ToArray();
            var cancellation = Cancellation;
            ReadTail?.Invoke();
            return ValueTask.FromResult(new Page<JournalEntry>(items, items.Length == 0 ? null : new PageToken((skip + items.Length).ToString()), 1_000)
                { JournalHeadRevision = entries.LastOrDefault()?.Revision, JournalCancellation = cancellation });
        }

        public ValueTask<Page<DeliveryView>> InboxAsync(BoundScope scope, ActorRef actor, PageToken? from = null, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    /// <summary>Reads that also offer the actor's sequenced journal.</summary>
    private sealed class SequencedReads(params ActorView[] views) : Reads(views), IActorSequencedJournalReads
    {
        public required List<SequencedJournalEntry> Sequence { get; init; }
        public Func<ActorSequencedJournalPage, ActorSequencedJournalPage>? SequencePage { get; set; }
        public int SequenceReads { get; private set; }

        public ValueTask<ActorSequencedJournalPage?> ReadSequencedJournalAsync(BoundScope scope, ActorRef actor, long afterSequence,
            long? upperSequence, int limit, CancellationToken cancellationToken = default)
        {
            Assert.Equal(Tenant, scope.Tenant);
            Assert.Contains(views, view => view.Header.Ref == actor);
            SequenceReads++;
            var upper = upperSequence ?? Sequence.Count;
            // The stores refuse this range too.
            if (afterSequence > upper) throw new ArgumentException("The requested journal range is no longer retained.", nameof(upperSequence));
            var items = Sequence.Where(entry => entry.Sequence > afterSequence && entry.Sequence <= upper).Take(limit).ToArray();
            var page = new ActorSequencedJournalPage(items, upper == 0 ? 0 : 1, upper,
                items.LastOrDefault()?.Sequence ?? afterSequence, AsOf: 3_000);
            return ValueTask.FromResult<ActorSequencedJournalPage?>(SequencePage is { } project ? project(page) : page);
        }
    }

    private sealed class Access(PersistenceAccessContext current) : IPersistenceAccessContextAccessor
    {
        public PersistenceAccessContext Current { get; } = current;
    }

    private static ActorView Run(string id, ActorStatus status, string workflow, string definition, long? startedAt, long? endedAt = null,
        bool suspended = false, string? subStatus = null, Elsa.Actors.Core.History history = Elsa.Actors.Core.History.Full,
        Elsa.Workflows.Engine.Model.WorkflowActors.WorkflowPublishedStart? published = null)
    {
        var typeData = System.Text.Json.JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["Model"] = "native", ["Workflow"] = workflow, ["Version"] = 14, ["Suspended"] = suspended, ["SubStatus"] = subStatus,
            ["Ephemeral"] = false, ["History"] = history, ["Definition"] = definition == workflow ? null : definition, ["StartedAt"] = startedAt,
            ["PublishedStart"] = published
        });
        return new ActorView(new ActorHeader(new ActorRef(id), Elsa.Workflows.Engine.Model.WorkflowActors.WorkflowActor.ActorType, Tenant, status, null, null, endedAt,
            typeData, new Dictionary<string, string> { ["definition"] = definition }), null, null, 1_000);
    }

    [Fact]
    public void A_run_reads_the_correlation_id_and_instance_name_its_labels_hold()
    {
        // Correlate and Set Name label the instance (Native.NativeLabels); a run read shows them as its correlation id and name.
        var plain = Run("run-1", ActorStatus.Finished, "orders@1", "orders", 1_000, 1_500);
        var labelled = plain with
        {
            Header = plain.Header with
            {
                Labels = new Dictionary<string, string>(plain.Header.Labels)
                {
                    [Native.NativeLabels.CorrelationId] = "order-7", [Native.NativeLabels.InstanceName] = "Order 7"
                }
            }
        };

        var state = EngineRunStates.From(labelled, Elsa.Workflows.Engine.Model.WorkflowActors.WorkflowActor.DescribeRun(labelled.Header)!, null, Tenant);
        var unlabelled = EngineRunStates.From(plain, Elsa.Workflows.Engine.Model.WorkflowActors.WorkflowActor.DescribeRun(plain.Header)!, null, Tenant);

        Assert.Equal("order-7", state.CorrelationId);
        Assert.Equal("Order 7", state.SystemMetadata[Elsa.Workflows.Runtime.Core.Constants.RuntimeMetadataKeys.InstanceName]);
        Assert.Null(unlabelled.CorrelationId);
        Assert.Empty(unlabelled.SystemMetadata);
    }

    private static readonly ActorView[] Views =
    [
        Run("run-1", ActorStatus.Finished, "orders@1", "orders", 1_000, 1_500),
        Run("run-2", ActorStatus.Running, "orders@1", "orders", 2_000),
        Run("run-3", ActorStatus.Running, "orders@1", "orders", 3_000, suspended: true),
        Run("run-4", ActorStatus.Faulted, "invoices@2", "invoices", 4_000, 4_100, subStatus: "native.burst.limit"),
        Run("run-5", ActorStatus.Cancelled, "invoices@2", "invoices", 5_000, 5_200),
    ];

    /// <summary>A shell with retained Actor workflow reads and the request's persistence scope.</summary>
    private static ServiceProvider Shell(Reads reads, PersistenceAccessContext access, IActivityInspectionContextAsync? authorization = null,
        IWorkflowExecutableSourceReferenceStore? references = null, IAuditEventSink? audit = null)
    {
        var services = new ServiceCollection();
        if (audit is not null) services.AddSingleton(audit);
        services.AddSingleton<IWorkflowExecutableStore, InMemoryWorkflowExecutableStore>();
        if (references is not null) services.AddSingleton(references);
        services.AddSingleton<IPersistenceAccessContextAccessor>(new Access(access));
        services.AddSingleton<IActivityInspectionContextAsync>(authorization ?? new HidesRuns());
        services.AddSingleton(new EngineRuns(Scope, _ => ValueTask.FromResult<IActorReads>(reads)));
        services.AddSingleton<IRuntimeDurableValueStorageDriverRegistry>(new RuntimeDurableValueStorageDriverRegistry([]));
        services.AddSingleton(TimeProvider.System);
        services.AddFoundationIdentityAbstractions();

        var feature = new WorkflowsRuntimeApiFeature();
        feature.ConfigureServices(services);
        feature.PostConfigureServices(services);
        return services.BuildServiceProvider();
    }

    private static Task<Elsa.Workflows.Runtime.Api.Models.WorkflowInstanceListView> ListAsync(ServiceProvider shell, ListWorkflowInstances request) =>
        shell.CreateScope().ServiceProvider.GetRequiredService<IWorkflowInstanceListService>().ListAsync(request, CancellationToken.None);

    private static readonly PersistenceAccessContext HostTenant = PersistenceAccessContext.Scoped(new PersistenceScope(Tenant));

    [Theory]
    [InlineData(IPublishedActivityTestRunReader.SourceKind, IPublishedActivityTestRunReader.SourceKind, true)]
    [InlineData(IPublishedActivityTestRunReader.DraftSourceKind, IPublishedActivityTestRunReader.DraftSourceKind, true)]
    [InlineData(IPublishedActivityTestRunReader.DraftSourceKind, IPublishedActivityTestRunReader.SourceKind, false)]
    [InlineData("WorkflowDesignDraft", "WorkflowDesignDraft", false)]
    public async Task Expired_source_does_not_hide_retained_activity_root(string sourceKind, string requestedKind, bool hasEvidence)
    {
        var isolated = EmbeddedActorTenant.Isolate(Scope, "test-run");
        var created = DateTimeOffset.UtcNow.AddMinutes(-60);
        var scope = new WorkflowTestScope("bound", created.AddMinutes(30), Tenant, new(WorkflowExecutionPartition.DefaultValue));
        var record = new WorkflowTestScopeRecord(scope, WorkflowTestScopeState.Closed, created,
            scope.ExpiresAt, scope.ExpiresAt, WorkflowTestScopeCloseReason.Expired) { IsolatedActor = new("bound-actor", "issued") };
        var actor = Run("bound-actor", ActorStatus.Finished, "activity-artifact", "activity-definition", 1000, 1500);
        var data = System.Text.Json.Nodes.JsonNode.Parse(actor.Header.TypeData)!.AsObject();
        data["TestStart"] = JsonSerializer.SerializeToNode(new Elsa.Workflows.Engine.Model.WorkflowActors.WorkflowTestStart(scope.ScopeId,
            scope.ExpiresAt, Tenant, scope.Partition.Value, scope.ScopeId, sourceKind, "activity-source", "1.0.0",
            "activity-v1", "1.0.0", "digest", null));
        var ordinary = new EngineRuns(Scope, _ => ValueTask.FromResult<IActorReads>(new Reads()));
        var tests = new Reads(actor with { Header = actor.Header with { Tenant = isolated.Tenant, TypeData = data.ToJsonString() } })
        {
            CommittedState = """{"Mode":"Ephemeral","StoredValues":{"r:root/receipt":{"Driver":"Acme.BlobStorageDriver","Encoding":{"blob":"blob-1"}}}}""",
            TerminalOutput = new(1500, """["outputs","outcome"]""", false,
                """{"outputs":{"echo":"benign"},"outcome":"Accepted"}"""u8.ToArray())
        };
        var executables = new InMemoryWorkflowExecutableStore();
        await executables.SaveAsync(ExecutableOf("activity-artifact", "activity-definition", Sequence("root")));
        var driver = new RememberingStorageDriver { Stored = { ("r:root/receipt", "\"in the blob store\"") } };
        var reader = new EngineRunReader(ordinary, executables, new Access(HostTenant),
            new EngineTestRuns(new EngineRuns(isolated, _ => ValueTask.FromResult<IActorReads>(tests))),
            new RetainedTestScopeStore(record));
        var audit = new CapturedAudit();
        var results = new EnginePublishedActivityTestRunReader(reader, new EngineActivityTimeline(ordinary),
            new HidesRuns(), new EngineRunInspection(ordinary, new RuntimeDurableValueStorageDriverRegistry([driver])),
            new WorkflowValueAccessAudit(new AuditEventPublisher([audit], TimeProvider.System, NullLogger<AuditEventPublisher>.Instance), new HidesRuns()));

        var evidence = await results.ReadAsync(record,
            new(requestedKind, "activity-source", "activity-artifact", "activity-definition", "activity-v1"), CancellationToken.None);
        var inspection = await reader.GetAsync("bound-actor", CancellationToken.None);
        Assert.Equal(IPublishedActivityTestRunReader.IsActivitySource(sourceKind), inspection is not null);
        if (hasEvidence)
        {
            Assert.Equal(inspection!.State.WorkflowExecutionId, evidence?.Execution.WorkflowExecutionId);
            Assert.Equal("Accepted", evidence?.Outcome);
            Assert.Equal("benign", evidence?.Outputs?.GetProperty("echo").GetString());
            Assert.Equal("in the blob store", evidence?.Outputs?.GetProperty("receipt").GetString());
            Assert.Equal(("workflow-values.run", "bound-actor"), Assert.Single(audit.Items.Select(item => (item.Action, item.Target))));
        }
        else
        {
            Assert.Null(evidence);
            Assert.Empty(audit.Items);
        }
    }

    [Fact]
    public async Task Retained_run_stream_includes_exact_actor_test_scope_and_counts_hidden_candidates()
    {
        var isolated = EmbeddedActorTenant.Isolate(Scope, "test-run");
        var now = DateTimeOffset.UtcNow;
        var testScope = new WorkflowTestScope("bound", now.AddMinutes(10), Tenant, new(WorkflowExecutionPartition.DefaultValue));
        var scopeStore = new RetainedTestScopeStore(new WorkflowTestScopeRecord(testScope, WorkflowTestScopeState.Open, now)
        {
            IsolatedActor = new("run-bound", "issued")
        });
        var testSource = new WorkflowExecutableSourceReference("bound", "orders@1", "test", "draft", null, "orders", "1", "1", now, null,
            WorkflowExecutableReferenceScope.TestRun, testScope.ExpiresAt);
        var malformed = Views[0] with { Header = Views[0].Header with { TypeData = "invalid" } };
        var misplacedTest = TestRun("misplaced-test", "bound");
        misplacedTest = misplacedTest with { Header = misplacedTest.Header with { Tenant = Tenant } };
        var misplacedRun = Views[1] with { Header = Views[1].Header with { Tenant = isolated.Tenant } };
        var ordinary = new Reads([malformed, misplacedTest, .. Views]);
        var tests = new Reads(misplacedRun, TestRun("run-bound", "bound"), TestRun("run-unbound", "bound"),
            TestRun("run-unknown-scope", "missing"));
        var runs = new EngineRuns(Scope, _ => ValueTask.FromResult<IActorReads>(ordinary));
        var testRuns = new EngineTestRuns(new EngineRuns(isolated, _ => ValueTask.FromResult<IActorReads>(tests)));
        IWorkflowRetainedRunSource source = new EngineRunReader(runs, new InMemoryWorkflowExecutableStore(), new Access(HostTenant),
            testRuns: testRuns, testScopes: scopeStore);

        // A one-row dashboard budget must see both physical candidates in this hidden-only page.
        await using (var bounded = source.ReadAsync(Tenant).GetAsyncEnumerator())
        {
            for (var examined = 0; examined < 2; examined++)
            {
                Assert.True(await bounded.MoveNextAsync());
                Assert.Null(bounded.Current);
            }
        }
        Assert.Single(ordinary.Queries);
        Assert.Empty(tests.Queries);
        ordinary.Queries.Clear();

        var returned = new List<WorkflowExecutionState?>();
        await foreach (var state in source.ReadAsync(Tenant)) returned.Add(state);
        Assert.Equal(Views.Select(view => view.Header.Ref.Id).Append("run-bound"),
            returned.OfType<WorkflowExecutionState>().Select(state => state.WorkflowExecutionId));
        Assert.Equal(5, returned.Count(candidate => candidate is null));
        Assert.Equal(WorkflowRunKind.TestRun, returned.OfType<WorkflowExecutionState>().Last().RunKind);
        Assert.Equal(4, ordinary.Queries.Count);
        Assert.Equal(2, tests.Queries.Count);

        var listed = new List<ActorRef>();
        await foreach (var (view, _) in runs.ListAsync(definition: null))
            listed.Add(view.Header.Ref);
        Assert.Equal(Views.Select(view => view.Header.Ref), listed);

        await foreach (var _ in source.ReadAsync("foreign"))
            throw new InvalidOperationException("A foreign request returned an Actor candidate.");

        // An executable keeps the published runs and the test runs of an open scope, and only its own tenant sees them.
        EngineWorkflowExecutableRetentionReader Retention(PersistenceAccessContext access) => new(runs, new Access(access), testRuns, scopeStore);
        Assert.Equal(new Dictionary<string, int> { ["orders@1"] = 4, ["invoices@2"] = 2 }, await Retention(HostTenant).CountRunsAsync(default));
        Assert.True(await Retention(HostTenant).IsPinnedAsync(testSource with { DeletedReason = "retired" }, default));
        Assert.False(await Retention(HostTenant).IsPinnedAsync(testSource with { SourceVersion = "2" }, default));
        Assert.False(await Retention(HostTenant).IsPinnedAsync(testSource with { PublicationScope = new("foreign") }, default));
        var foreign = Retention(PersistenceAccessContext.Scoped(new PersistenceScope("foreign")));
        Assert.Empty(await foreign.CountRunsAsync(default));
        Assert.False(await foreign.IsPinnedAsync(testSource, default));

        ActorView TestRun(string actor, string scopeId)
        {
            var view = Run(actor, ActorStatus.Running, "orders@1", "orders", 1_000);
            var data = System.Text.Json.Nodes.JsonNode.Parse(view.Header.TypeData)!.AsObject();
            data["TestStart"] = System.Text.Json.JsonSerializer.SerializeToNode(new Elsa.Workflows.Engine.Model.WorkflowActors.WorkflowTestStart(
                scopeId, testScope.ExpiresAt, Tenant, testScope.Partition.Value, scopeId, "test", "draft", null, "1", "1", EngineSourceStamp.Digest(testSource), null));
            return view with { Header = view.Header with { Tenant = isolated.Tenant, TypeData = data.ToJsonString() } };
        }
    }

    [Fact]
    public async Task Unfinished_runs_include_pending_starts_across_pages_only_for_the_requested_tenant_and_definition()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var token = timeout.Token;
        var folder = Directory.CreateTempSubdirectory("elsa-pending-starts-");
        try
        {
            // No owner takes the first turn. Reopen reads after admission to prove the store holds the evidence.
            var store = new SqliteEmbeddedFoundation(Path.Join(folder.FullName, "engine.db"), "pending", WorkflowActor.ActorType);
            await store.PrepareStoreAsync((connection, stop) =>
                EngineMigrations.ApplyAsync("Sqlite", connection, new(), cancellationToken: stop), token);
            var ingress = await store.OpenIngressAsync(token);
            WorkflowStart order = new("native", "shared", Definition: "orders");
            WorkflowPublishedStart publication = new("reference", "WorkflowDefinition", "orders", "1", "orders-v1", "1",
                "activation", "slot", "default", 1, "digest", null);
            for (var i = 0; i < 65; i++)
                await AdmitAsync(Scope, $"start-{i}", WorkflowActor.StartPublished(order, publication with { DefinitionVersionId = $"v{i}" }));
            await AdmitAsync(Scope, "without-version", WorkflowActor.Start(order));
            await AdmitAsync(Scope, "another-definition", WorkflowActor.StartPublished(order with { Definition = "invoices" }, publication));
            await AdmitAsync(EmbeddedActorTenant.Isolate(Scope, "other"), "another-tenant", WorkflowActor.StartPublished(order, publication));
            await AdmitAsync(Scope, "test", WorkflowActor.Start(order, null, new WorkflowTestStart("scope", DateTimeOffset.UtcNow.AddMinutes(1),
                Tenant, "partition", "source", "test", "draft", null, "draft", "1", "digest", null)));

            var reads = store.CreateReads();
            var runs = new EngineRuns(Scope, _ => ValueTask.FromResult(reads));
            Assert.Empty(await runs.ListAsync("orders", token).ToArrayAsync(token));
            var unfinished = await new EngineUnfinishedWorkflowRunReader(runs, new Access(HostTenant)).ListAsync("orders", token).ToArrayAsync(token);
            Assert.All(unfinished, run => Assert.Equal("shared", run.ArtifactId));
            Assert.Single(unfinished, run => run.DefinitionVersionId is null);
            Assert.Equal(Enumerable.Range(0, 65).Select(i => $"v{i}").Order(),
                unfinished.Select(run => run.DefinitionVersionId).OfType<string>().Order());

            async Task AdmitAsync(BoundScope scope, string id, Elsa.Actors.Core.StartSpec start)
            {
                var receipt = await ingress.SendAsync(scope, new Target.Start(start), id, Kinds.Start, cancellationToken: token);
                Assert.Equal(AdmissionOutcome.Accepted, receipt.Outcome);
            }
        }
        finally { folder.Delete(recursive: true); }
    }

    private sealed class CountingReads(ActorLabelCounts counts) : Reads, IActorLabelCounts
    {
        public ValueTask<ActorLabelCounts> CountByLabelAsync(BoundScope scope, string type, string label, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult((scope, type, label) == (Scope, WorkflowActor.ActorType, "executable") ? counts : throw new NotSupportedException());
    }

    [Fact]
    public async Task Runs_are_counted_by_the_executable_they_run_with_or_without_a_foundation_that_counts()
    {
        var parked = Run("parked", ActorStatus.Faulted, "orders@1", "orders", 1);
        var other = Run("other", ActorStatus.Finished, "invoices@2", "invoices", 1, 2);
        var counting = new CountingReads(new(new Dictionary<string, int> { ["orders@1"] = 2, [Native.DetachedRegisteredWork.ModelKey] = 5 }, [parked, other]));
        var walked = new Reads(parked, other, Run("first", ActorStatus.Running, "orders@1", "orders", 1), Run("second", ActorStatus.Running, "orders@1", "orders", 1));

        foreach (var reads in new[] { counting, walked })
            Assert.Equal(new Dictionary<string, int> { ["orders@1"] = 3, ["invoices@2"] = 1 },
                await new EngineRuns(Scope, _ => ValueTask.FromResult<IActorReads>(reads)).CountByExecutableAsync(CancellationToken.None));
        Assert.Empty(counting.Queries);
    }

    /// <summary>What the check before a version is deleted reads: every run of the workflow that can still go on, on all pages.</summary>
    [Fact]
    public async Task Unfinished_runs_of_one_workflow_name_the_version_they_started_from()
    {
        Elsa.Workflows.Engine.Model.WorkflowActors.WorkflowPublishedStart published = new("reference", "WorkflowDefinition", "orders", "1", "orders-v1", "1",
            "activation", "slot", "default", 1, "digest", null);
        var reads = new Reads([.. Views,
            Run("run-6", ActorStatus.Running, "orders@2", "orders", 6_000, suspended: true, published: published),
            Run("run-7", ActorStatus.Running, "invoices@2", "invoices", 7_000)]);
        var runs = new EngineRuns(Scope, _ => ValueTask.FromResult<IActorReads>(reads));

        Assert.Equal([new("orders@1", null), new("orders@1", null), new("orders@2", "orders-v1")],
            await new EngineUnfinishedWorkflowRunReader(runs, new Access(HostTenant)).ListAsync("orders").ToArrayAsync());
        // Another tenant's runs are not here, and an empty list would say that there are none.
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await new EngineUnfinishedWorkflowRunReader(runs,
            new Access(PersistenceAccessContext.Scoped(new PersistenceScope("foreign")))).ListAsync("orders").ToArrayAsync());
    }

    private sealed class RetainedTestScopeStore(WorkflowTestScopeRecord scope) : IWorkflowTestScopeStore
    {
        public ValueTask<WorkflowTestScopeRecord?> FindAsync(string scopeId, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(scope.Scope.ScopeId == scopeId ? scope : null);

        public ValueTask<WorkflowTestScopeRecord> CreateAsync(WorkflowTestScope value, DateTimeOffset createdAt,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public ValueTask<WorkflowTestScopeCloseResult> CloseAsync(WorkflowTestScopeCloseRequest request,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public ValueTask<WorkflowTestScopeRecord> CompleteAsync(string scopeId, DateTimeOffset completedAt,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public ValueTask<WorkflowTestScopePage> QueryAsync(WorkflowTestScopePageQuery query, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task Retained_http_reads_use_only_actor_execution(bool publishingPermissions, bool lateExecute)
    {
        const string scheme = "EngineExecuteFixture";
        var reads = new Reads(Views[0]);
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.ConfigureKestrel(kestrel => kestrel.Listen(IPAddress.Loopback, 0));
        builder.Services.AddAuthentication(scheme)
            .AddScheme<AuthenticationSchemeOptions, EnginePublishedExecuteTests.FixtureAuthentication>(scheme, _ => { });
        builder.Services.AddAuthorization();
        builder.Services.AddFoundationIdentityAbstractions(options => options.NormalizedAuthenticationTypes = new HashSet<string> { scheme });
        new ApiCapabilitiesFeature().ConfigureServices(builder.Services);
        if (publishingPermissions)
            builder.Services.AddPermissionContributor<PublishingPermissions>();
        builder.Services.AddPersistenceCore();
        builder.Services.AddSingleton<IRuntimeRecoveryContinuationCodec, HmacRuntimeRecoveryContinuationCodec>();
        builder.Services.AddSingleton<IWorkflowExecutableStore, InMemoryWorkflowExecutableStore>();
        builder.Services.AddSingleton<IWorkflowExecutableSourceReferenceStore, InMemoryWorkflowExecutableSourceReferenceStore>();
        builder.Services.AddSingleton(new EngineRuns(Scope, _ => ValueTask.FromResult<IActorReads>(reads)));
        builder.Services.AddSingleton<IRuntimeDurableValueStorageDriverRegistry>(new RuntimeDurableValueStorageDriverRegistry([]));
        builder.Services.AddSingleton<IRuntimePersistenceModeResolver>(new EnginePersistenceModeResolver(PersistenceMode.Durable));
        builder.Services.AddSingleton<IWorkflowActivationStrategy, CorrelatedSingletonStrategy>();
        var feature = new WorkflowsRuntimeApiFeature();
        feature.ConfigureServices(builder.Services);
        feature.PostConfigureServices(builder.Services);
        if (lateExecute)
            builder.Services.AddSingleton<IWorkflowExecutionStartService, FixtureStartService>();

        await using var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        feature.MapEndpoints(app, app.Environment);
        app.MapGet("/fixture/run-inspection/{id}", static (string id, IWorkflowRunInspection inspection, CancellationToken token) =>
            inspection.GetAsync(new(id, ActivityExecutionId: "missing-activity"), token));
        await app.StartAsync();
        await using var scope = app.Services.CreateAsyncScope();
        Assert.Single(scope.ServiceProvider.GetServices<IWorkflowRunInspection>());
        var permissions = scope.ServiceProvider.GetRequiredService<IPermissionCatalog>();
        Assert.NotNull(permissions.Find(WorkflowRuntimePermissions.WorkflowRuntimeRead));
        Assert.DoesNotContain(permissions.List(), permission => permission.Category == "User Tasks");
        var declared = await scope.ServiceProvider.GetRequiredService<IApiCapabilityCatalog>().GetAsync();
        var links = Assert.Single(declared.Capabilities, capability => capability.Id == "elsa.api.runtime").Links;
        Assert.Contains(links, link => link.Rel == "workflow-instances-page");
        Assert.Contains(links, link => link.Rel == "activity-executions");
        Assert.Contains(links, link => link.Rel == "member-paths-split-on-dot");
        Assert.DoesNotContain(links, link => link.Rel == "workflow-instance-delete");
        Assert.Equal(lateExecute, links.Any(link => link.Rel == "workflow-execute"));
        Assert.Equal(publishingPermissions, links.Any(link => link.Rel == "workflow-executable-input-sources"));

        var address = Assert.Single(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses);
        using var client = new HttpClient { BaseAddress = new(address) };
        client.DefaultRequestHeaders.Add("X-Fixture-Subject", "read-verifier");
        client.DefaultRequestHeaders.Add("X-Fixture-Tenant", Tenant);
        client.DefaultRequestHeaders.Add("X-Fixture-Read", "yes");
        client.DefaultRequestHeaders.Add("X-Fixture-Inspect", "yes");

        var mode = Assert.Single(links, link => link.Rel == "runtime-persistence-mode");
        Assert.Equal("Durable", (await client.GetFromJsonAsync<JsonElement>("/" + mode.Href)).GetProperty("persistenceMode").GetString());
        var strategies = Assert.Single(links, link => link.Rel == "runtime-activation-strategies");
        var strategy = Assert.Single((await client.GetFromJsonAsync<JsonElement>("/" + strategies.Href)).GetProperty("items").EnumerateArray());
        Assert.Equal("CorrelatedSingleton", strategy.GetProperty("alias").GetString());
        Assert.Equal("Correlated singleton", strategy.GetProperty("displayName").GetString());
        Assert.StartsWith("Only one run of this workflow", strategy.GetProperty("description").GetString(), StringComparison.Ordinal);
        Assert.True(strategy.GetProperty("requiresCorrelationId").GetBoolean());

        var list = await client.GetFromJsonAsync<WorkflowInstanceListView>("/runtime/workflows/instances/page");
        var row = Assert.Single(list!.Items);
        Assert.Equal(Views[0].Header.Ref.Id, row.WorkflowExecutionId);
        // The engine does not count a run's activities or incidents, so its rows say so instead of reporting 0.
        Assert.Equal((null, null), (row.ActivityCount, row.IncidentCount));
        var attention = await client.GetFromJsonAsync<WorkflowInstanceListView>("/runtime/workflows/instances/page?needsAttention=true");
        Assert.Empty(attention!.Items);
        using var detail = await client.GetAsync("/runtime/workflows/instances/" + Views[0].Header.Ref.Id);
        Assert.Equal(HttpStatusCode.OK, detail.StatusCode);
        var instance = (await detail.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("instance");
        Assert.Equal(JsonValueKind.Null, instance.GetProperty("activityCount").ValueKind);
        Assert.Equal(JsonValueKind.Null, instance.GetProperty("incidentCount").ValueKind);
        client.DefaultRequestHeaders.Add("X-Fixture-Inspect-Values", "yes");
        var inspected = await client.GetFromJsonAsync<WorkflowRunInspectionDetails>(
            "/fixture/run-inspection/" + Views[0].Header.Ref.Id);
        Assert.NotNull(inspected);
        Assert.Equal(Views[0].Header.Ref.Id, inspected.Instance.WorkflowExecutionId);
        Assert.True(inspected.CanInspectValues);
        Assert.False(inspected.CanResolveValues);
        Assert.Equal(new WorkflowRunInspectionSelection("missing-activity", null, null), inspected.Selection);
        using var missingRun = await client.GetAsync("/runtime/workflows/instances/missing-run");
        Assert.Equal(HttpStatusCode.NotFound, missingRun.StatusCode);
        using var missingBrowse = await client.GetAsync("/runtime/workflows/instances/missing-run/activity-executions");
        Assert.Equal(HttpStatusCode.NotFound, missingBrowse.StatusCode);
        using var history = await client.GetAsync("/runtime/workflows/instances/missing-run/history/occurrences");
        Assert.Equal(HttpStatusCode.NotFound, history.StatusCode);
        using var legacy = await client.GetAsync("/runtime/workflows/diagnostics/settings");
        Assert.Equal(HttpStatusCode.NotFound, legacy.StatusCode);
        using var start = await client.PostAsJsonAsync("/runtime/workflows/executables/fixture/execute", new { });
        Assert.Equal(lateExecute ? HttpStatusCode.OK : HttpStatusCode.NotFound, start.StatusCode);
        if (lateExecute)
            Assert.Equal("fixture-run", (await start.Content.ReadFromJsonAsync<WorkflowExecutionStartDispatchView>())?.WorkflowExecutionId);
        using var inputs = await client.GetAsync("/runtime/workflows/executables/missing/source-references/missing/input-sources");
        Assert.Equal(publishingPermissions ? HttpStatusCode.Forbidden : HttpStatusCode.NotFound, inputs.StatusCode);
    }

    private sealed class FixtureStartService : IWorkflowExecutionStartService
    {
        public Task<WorkflowExecutionStartDispatchView> ExecuteAsync(ExecuteWorkflow request, CancellationToken cancellationToken) =>
            Task.FromResult(new WorkflowExecutionStartDispatchView("fixture-run", request.ArtifactId, "1.0.0", "fixture-integrity",
                nameof(WorkflowExecutionCommandDispatchStatus.Accepted), "fixture-envelope", null));
    }

    [Fact]
    public async Task Retained_api_selection_activates_a_shell_without_the_legacy_runner()
    {
        const string shellName = "retained-engine-api";
        var configuration = new ConfigurationBuilder().Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddCShells(shells => shells.WithAssemblies(
                typeof(RetainedEngineApiTestHost).Assembly,
                typeof(WorkflowsRuntimeApiFeature).Assembly,
                typeof(WorkflowsEngineFeature).Assembly,
                typeof(ApiCapabilitiesFeature).Assembly,
                typeof(WorkflowsPublishingFeature).Assembly,
                typeof(WorkflowDesignValidationsFeature).Assembly,
                typeof(EventsFeature).Assembly)
            .AddShell(shellName, shell => shell.WithFeature(RetainedEngineApiTestHost.Name)
                .WithFeature(WorkflowsRuntimeApiFeature.FeatureName)));

        await using var host = services.BuildServiceProvider(validateScopes: true);
        var shell = await host.GetRequiredService<IShellRegistry>().GetOrActivateAsync(shellName);
        await using var scope = shell.ServiceProvider.CreateAsyncScope();
        var runtime = scope.ServiceProvider;
        var features = runtime.GetRequiredService<ShellSettings>().EnabledFeatures;
        Assert.Contains(WorkflowsRuntimeApiFeature.FeatureName, features);
        Assert.Contains(WorkflowsEngineFeature.FeatureName, features);
        Assert.Contains("WorkflowsPublishing", features);
        Assert.DoesNotContain("WorkflowsRuntimeTriggers", features);
        Assert.IsType<EngineActivationCoordinator>(runtime.GetRequiredService<IWorkflowActivationCoordinator>());
        Assert.Single(runtime.GetServices<IWorkflowRunInspection>());
    }

    [ShellFeature(name: Name)]
    public sealed class RetainedEngineApiTestHost : IShellFeature
    {
        internal const string Name = "RetainedEngineApiTestHost";

        public void ConfigureServices(IServiceCollection services)
        {
            services.AddFoundationIdentityAbstractions();
            services.AddPersistenceCore();
            services.AddSingleton(new EngineServing());
            services.AddSingleton(new EngineRuns(Scope, _ => ValueTask.FromResult<IActorReads>(new Reads(Views[0]))));
            services.AddSingleton<IRuntimeDurableValueStorageDriverRegistry>(new RuntimeDurableValueStorageDriverRegistry([]));
        }
    }

    [Fact]
    public async Task Standard_history_pages_committed_structure_and_catches_up_without_reopening_the_snapshot()
    {
        const string node = "branch:leaf";
        var workflow = MapShipped(Executable(Sequence("parent", WriteLine(node, Literal("text", "line")))));
        var typed = await NativeTurn.StartAsync(workflow, new FixtureNativeOptions { UseStructuralJournal = true });
        var legacy = await NativeTurn.StartAsync(workflow, new FixtureNativeOptions());
        Assert.All(legacy.Recorded, entry => Assert.Equal(JsonValueKind.String, entry.ValueKind));
        var legacyStart = Assert.Single(legacy.Recorded, entry => entry.GetString() == "b:f2:branch:leaf:f1");
        var genuine = typed.Recorded.Where(entry => entry.ValueKind == JsonValueKind.Object &&
            entry.TryGetProperty("Node", out var path) && path.GetString() == node).ToArray();
        Assert.Equal(2, genuine.Length);
        // Other text in the journal is not history, even when it looks like a structural entry.
        string[] diagnostic =
        [
            JsonSerializer.Serialize("f:f2:private-diagnostic"),
            JsonSerializer.Serialize("""{"NativeStructure":1,"Kind":4,"At":1000,"Frame":"f2","Node":"private-diagnostic","Parent":"f1"}""")
        ];
        var reads = new SequencedReads(Views)
        {
            Journal = new Dictionary<string, JournalEntry[]>
            {
                ["run-1"] = [.. typed.Recorded.Select(entry => entry.GetRawText()).Concat(diagnostic).Select(entry => new JournalEntry(1, entry))]
            },
            Sequence =
            [
                new(1, 1, 0, "\"start\"", 1_200),
                new(2, 1, 1, diagnostic[0], 1_200),
                new(3, 1, 2, diagnostic[1], 1_200),
                new(4, 1, 3, legacyStart.GetRawText(), 1_200),
                new(5, 1, 4, genuine[0].GetRawText(), 1_200),
                new(6, 1, 5, "{\"value\":\"private\"}", 1_200)
            ]
        };
        var authorization = new InspectionAccess(structure: true, values: false);
        using var shell = Shell(reads, HostTenant, authorization);
        using var scope = shell.CreateScope();
        var service = scope.ServiceProvider.GetRequiredService<EngineRuntimeHistoryReader>();
        var endpoint = new Elsa.Workflows.Runtime.Api.Endpoints.History.Page.Endpoint(service);
        var request = new GetRuntimeHistory("run-1", Limit: 4, ActivityExecutionId: "f2");
        var first = await endpoint.HandleAsync(request, CancellationToken.None);
        Assert.Empty(first.Items);
        Assert.Equal(6, first.UpperSequence);
        Assert.NotNull(first.NextContinuationToken);
        Assert.NotNull(first.CatchUpToken);
        reads.Sequence!.Add(new(7, 2, 0, genuine[1].GetRawText(), 2_000));
        var frozen = await endpoint.HandleAsync(request with { Cursor = first.NextContinuationToken }, CancellationToken.None);
        var started = Assert.Single(frozen.Items);
        Assert.Equal(("ActivityStarted", node, "f1", 5L),
            (started.Name, started.ExecutableNodeId, started.ParentActivityExecutionId, started.Sequence));
        Assert.Equal(DateTimeOffset.FromUnixTimeMilliseconds(typed.Now), started.OccurredAt);
        Assert.Equal(DateTimeOffset.FromUnixTimeMilliseconds(1_200), started.RecordedAt);
        Assert.Equal(6, frozen.ScannedThroughSequence);
        Assert.Null(frozen.NextContinuationToken);
        var live = await endpoint.HandleAsync(request with { Cursor = first.CatchUpToken }, CancellationToken.None);
        var completed = Assert.Single(live.Items);
        Assert.Equal(("ActivityCompleted", 7L), (completed.Name, completed.Sequence));
        Assert.Equal(DateTimeOffset.FromUnixTimeMilliseconds(typed.Now), completed.OccurredAt);
        var liveAfterFrozen = await endpoint.HandleAsync(request with { Cursor = frozen.CatchUpToken }, CancellationToken.None);
        Assert.Equal(completed.HistoryEventId, Assert.Single(liveAfterFrozen.Items).HistoryEventId);
        await Assert.ThrowsAsync<ArgumentException>(() => endpoint.HandleAsync(
            request with { Cursor = first.CatchUpToken, ActivityExecutionId = "different" }, CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentException>(() => endpoint.HandleAsync(
            request with { Cursor = first.CatchUpToken, WorkflowExecutionId = "run-2" }, CancellationToken.None));
        foreach (var token in new[] { first.NextContinuationToken, first.CatchUpToken })
            await Assert.ThrowsAsync<ArgumentException>(() => endpoint.HandleAsync(
                request with { Cursor = token, Limit = 5 }, CancellationToken.None));

        using var foreign = Shell(reads, PersistenceAccessContext.Scoped(new PersistenceScope("foreign")));
        using var foreignScope = foreign.CreateScope();
        Assert.Null(await foreignScope.ServiceProvider.GetRequiredService<EngineRuntimeHistoryReader>().ReadAsync(request));
        Assert.Equal(4, reads.SequenceReads);

        var browse = scope.ServiceProvider.GetRequiredService<IActivityExecutionBrowseSource>();
        var run = (await browse.FindWorkflowAsync("run-1", CancellationToken.None))!;
        var timeline = (await run.BrowseAsync(new("run-1", 10), null, CancellationToken.None))!;
        Assert.Equal(2, timeline.Page.TotalCount);
        Assert.All(timeline.Page.Items, item => Assert.Equal(ActivityExecutionStatus.Completed, item.Execution.Status));
    }

    [Theory]
    [InlineData(ActorStatus.Faulted)]
    [InlineData(ActorStatus.Cancelled)]
    public async Task Selected_outcomes_follow_exact_frames_and_survive_a_sibling_termination(ActorStatus termination)
    {
        ExecutableActivityStructure Cases(params string[] matches) => Structure("elsa.switch.structure",
            new { cases = matches.Select(match => new { match, activity = (string?)null }), @default = (string?)null }, "2.0.0");
        var loop = Node("loop", Types.ForEach, [Literal("Collection", new[] { "Approved", "Audit" })], Structure("elsa.foreach.structure", new { body = "choice" }),
            [Slot("ForEach.Body", Node("choice", Types.Switch, [VariableRead("Value", "currentItem", scope: "loop")], Cases("Approved", "Audit")))]);
        var interrupted = termination == ActorStatus.Cancelled
            ? Node("interrupted", Types.Delay, [Literal("Duration", "00:00:01", "TimeSpan")])
            : Node("interrupted", Types.Fault, [Literal("Message", "Stopped", "String")]);
        var workflow = MapShipped(Executable(Sequence("root", loop, interrupted)));
        var model = new Native.NativeExecutionModel(new Native.WorkflowRegistry().Add(workflow), new FixtureNativeOptions { UseStructuralJournal = true });
        var first = await NativeTurn.StartAsync(model, workflow);
        var terminal = first;
        if (termination == ActorStatus.Cancelled)
        {
            Assert.Equal(ActorStatus.Running, first.Status);
            terminal = await first.DeliverAtAsync(model, first.Now + 100, new Message("cancel", Native.NativeKinds.Cancel));
        }
        Assert.Equal(termination, terminal.Status);
        var journal = first.Recorded.Select(row => new JournalEntry(1, row.GetRawText()));
        if (first != terminal)
            journal = journal.Concat(terminal.Recorded.Select(row => new JournalEntry(2, row.GetRawText())));
        using var shell = Shell(JournalReads(Run("run-1", termination, "orders@1", "orders", 1_000, 1_500), [.. journal]), HostTenant);
        using var scope = shell.CreateScope();
        var services = scope.ServiceProvider;
        var browse = services.GetRequiredService<IActivityExecutionBrowseSource>();
        var point = services.GetRequiredService<IActivityExecutionInspectionService>();
        var run = (await browse.FindWorkflowAsync("run-1", CancellationToken.None))!;
        var page = (await run.BrowseAsync(new("run-1", 20), null, CancellationToken.None))!.Page;
        var history = Assert.IsType<RuntimeHistoryPageView>(
            await services.GetRequiredService<EngineRuntimeHistoryReader>().ReadAsync(new("run-1", Limit: 100)));

        var choices = history.Items.Where(row => row.ExecutableNodeId == "choice" && row.Name == "ActivityCompleted").ToArray();
        Assert.Equal(2, choices.Length);
        Assert.NotEqual(choices[0].ActivityExecutionId, choices[1].ActivityExecutionId);
        string[] selected = ["Approved", "Audit"];
        for (var i = 0; i < selected.Length; i++)
        {
            var historyRow = choices[i];
            var activity = Assert.Single(page.Items, item => item.Execution.ActivityExecutionId == historyRow.ActivityExecutionId).Execution;
            Assert.Equal("choice", activity.ExecutableNodeId);
            Assert.Equal(ActivityExecutionStatus.Completed, activity.Status);
            Assert.Equal([selected[i]], activity.OutcomeNames);
            var detail = (await point.GetAsync(new("run-1", activity.ActivityExecutionId), CancellationToken.None))!;
            Assert.Equal((activity.ActivityExecutionId, "choice"), (detail.ActivityExecutionId, detail.ExecutableNodeId));
            Assert.Equal([selected[i]], detail.OutcomeNames);
            Assert.Equal(JsonSerializer.Serialize(new[] { selected[i] }), historyRow.Metadata["history.outcomeNames"]);
        }

        var rejected = Assert.Single(page.Items, item => item.Execution.ExecutableNodeId == "interrupted").Execution;
        Assert.Equal(termination.ToString(), rejected.Status.ToString());
        Assert.Empty(rejected.OutcomeNames);
        var rejectedDetail = (await point.GetAsync(new("run-1", rejected.ActivityExecutionId), CancellationToken.None))!;
        Assert.Equal(termination.ToString(), rejectedDetail.Status);
        Assert.Empty(rejectedDetail.OutcomeNames);
        var terminalRow = Assert.Single(history.Items, row => row.ActivityExecutionId == rejected.ActivityExecutionId &&
            row.Name != "ActivityStarted");
        Assert.Equal(("Activity" + termination, "interrupted"), (terminalRow.Name, terminalRow.ExecutableNodeId));
        Assert.DoesNotContain("history.outcomeNames", terminalRow.Metadata.Keys);
        var terminalKind = termination == ActorStatus.Cancelled ? Native.NativeJournalKind.Cancelled : Native.NativeJournalKind.Faulted;
        var recorded = Assert.Single(terminal.Recorded, entry =>
            Native.NativeStructuralJournal.Read(entry, out var row) && row is not null &&
            row.Frame == rejected.ActivityExecutionId && row.Kind == terminalKind);
        Assert.False(recorded.TryGetProperty(nameof(Native.NativeStructuralJournal.OutcomeNames), out _));
    }

    [Fact]
    public async Task Workflow_state_receipts_follow_each_loop_occurrence_and_exclude_graph_local_and_legacy_rows()
    {
        var graph = Node("graph", "Acme.Graph", slots: [Slot("activity-graph", SetOutput("graph-write", "local", Literal("value", 21, "Int32")))],
            descriptorType: "elsa.graph-activity", descriptor: new
            {
                entryNodeId = "graph-write",
                outputs = new[] { new { referenceKey = "local", type = new { alias = "Int32" } } },
                requiredOutputReferenceKeys = new[] { "local" }
            });
        var loop = Node("loop", Types.For, [Literal("Start", 0, "Int32"), Literal("End", 2, "Int32")], Structure("elsa.for.structure", new { body = "workflow-write" }),
            [Slot("For.Body", SetOutput("workflow-write", "workflow", Literal("value", 42, "Int32")))]);
        var typed = await NativeTurn.StartAsync(MapShipped(Executable(Sequence("root", graph, loop))), new FixtureNativeOptions { UseStructuralJournal = true });
        Assert.Equal(Elsa.Actors.Core.ActorStatus.Finished, typed.Status);
        Assert.Equal(21, (int?)typed.Native.Results["graph"]?["local"]);
        Assert.Equal(42, (int?)typed.Output?["workflow"]);

        const string oldStart = """{"NativeStructure":1,"Kind":2,"At":1000,"Frame":"old","Node":"old-node"}""";
        const string oldEnd = """{"NativeStructure":1,"Kind":3,"At":1200,"Frame":"old","Node":"old-node"}""";
        const string oldNullStart = """{"NativeStructure":1,"Kind":2,"At":1201,"Frame":"old-null","Node":"old-null-node"}""";
        const string oldNullEnd = """{"NativeStructure":1,"Kind":3,"At":1202,"Frame":"old-null","Node":"old-null-node","OutcomeNames":null}""";
        const string invalidStart = """{"NativeStructure":1,"Kind":2,"At":1300,"Frame":"invalid","Node":"invalid-node"}""";
        const string invalidEnd = """{"NativeStructure":1,"Kind":3,"At":1400,"Frame":"invalid","Node":"invalid-node","WorkflowStateReceipt":{"Attempt":0,"Kinds":128}}""";
        var reads = JournalReads(Views[0], [.. typed.Recorded.Select(entry => new JournalEntry(1, entry.GetRawText())),
            new(2, oldStart), new(2, oldEnd), new(2, oldNullStart), new(2, oldNullEnd), new(3, invalidStart), new(3, invalidEnd)]);
        using var shell = Shell(reads, HostTenant, new InspectionAccess(structure: true, values: false));
        using var scope = shell.CreateScope();
        var browse = scope.ServiceProvider.GetRequiredService<IActivityExecutionBrowseSource>();
        var run = (await browse.FindWorkflowAsync("run-1", CancellationToken.None))!;
        var timeline = (await run.BrowseAsync(new("run-1", 20), null, CancellationToken.None))!;
        var activities = timeline.Page.Items.Select(item => item.Execution).ToArray();
        var writes = activities.Where(activity => activity.ExecutableNodeId == "workflow-write").ToArray();
        Assert.Equal(2, writes.Length);
        Assert.Equal(2, writes.Select(activity => activity.ActivityExecutionId).Distinct(StringComparer.Ordinal).Count());
        foreach (var write in writes)
        {
            Assert.Equal(["outputs"], StepWorkflowStateEffects.Read(write.Metadata));
            var receipt = Assert.Single(StepWorkflowStateEffects.ReadReceipts(write.Metadata));
            Assert.Equal(write.ActivityExecutionId + ":attempt:0", receipt.AttemptId);
            Assert.Equal("Completion", receipt.Transition);
        }

        foreach (var node in new[] { "graph-write", "old-node", "old-null-node", "invalid-node" })
        {
            var activity = Assert.Single(activities, item => item.ExecutableNodeId == node);
            Assert.Equal(ActivityExecutionStatus.Completed, activity.Status);
            Assert.Empty(StepWorkflowStateEffects.Read(activity.Metadata));
            Assert.Empty(StepWorkflowStateEffects.ReadReceipts(activity.Metadata));
        }

        var point = scope.ServiceProvider.GetRequiredService<IActivityExecutionInspectionService>();
        var history = scope.ServiceProvider.GetRequiredService<EngineRuntimeHistoryReader>();
        foreach (var frame in new[] { "old", "old-null" })
        {
            Assert.Empty(Assert.Single(activities, item => item.ActivityExecutionId == frame).OutcomeNames);
            var detail = (await point.GetAsync(new("run-1", frame), CancellationToken.None))!;
            Assert.Equal("Completed", detail.Status);
            Assert.Empty(detail.OutcomeNames);
            var page = Assert.IsType<RuntimeHistoryPageView>(await history.ReadAsync(
                new("run-1", ActivityExecutionId: frame, Name: "ActivityCompleted")));
            var completion = Assert.Single(page.Items);
            Assert.Equal(frame, completion.ActivityExecutionId);
            Assert.DoesNotContain("history.outcomeNames", completion.Metadata.Keys);
        }
    }

    private static SequencedReads JournalReads(ActorView view, JournalEntry[] entries) => new(view)
    {
        Journal = new Dictionary<string, JournalEntry[]> { [view.Header.Ref.Id] = entries },
        Sequence = entries.GroupBy(entry => entry.Revision)
            .SelectMany(commit => commit.Select((entry, ordinal) => (entry, ordinal)))
            .Select((item, index) => new SequencedJournalEntry(index + 1, item.entry.Revision, item.ordinal, item.entry.Entry, 1_500))
            .ToList()
    };

    [Theory]
    [InlineData("""{"NativeStructure":2}""")]
    [InlineData("""{"NativeStructure":1,"Kind":2,"At":1000,"Frame":42,"Node":"branch"}""")]
    [InlineData("""{"NativeStructure":1,"Kind":0,"At":9223372036854775807}""")]
    public async Task Standard_history_stops_at_a_malformed_structural_marker_and_timeline_ignores_legacy_strings_in_its_turn(string marker)
    {
        var reads = new SequencedReads(Views)
        {
            Sequence = [new(1, 1, 0, HistoryStart, 1_200), new(2, 2, 0, marker, 2_000)],
            Journal = new Dictionary<string, JournalEntry[]>
            {
                ["run-1"] = [new(1, HistoryStart), new(2, marker), new(2, "\"t:2000\""), new(2, "\"b:f2:lookalike:f1\"")]
            }
        };
        using var shell = Shell(reads, HostTenant);
        using var scope = shell.CreateScope();
        var endpoint = new Elsa.Workflows.Runtime.Api.Endpoints.History.Page.Endpoint(
            scope.ServiceProvider.GetRequiredService<EngineRuntimeHistoryReader>());
        AssertInvalidHistoryPage(await endpoint.HandleAsync(new("run-1"), CancellationToken.None));

        var browse = scope.ServiceProvider.GetRequiredService<IActivityExecutionBrowseSource>();
        var run = (await browse.FindWorkflowAsync("run-1", CancellationToken.None))!;
        var timeline = (await run.BrowseAsync(new("run-1", 10), null, CancellationToken.None))!;
        Assert.Equal("f1", Assert.Single(timeline.Page.Items).Execution.ActivityExecutionId);
    }

    [Theory]
    [InlineData(1, 0)]
    [InlineData(1, 2)]
    [InlineData(2, 1)]
    public async Task Standard_history_requires_a_consecutive_commit_ordinal_on_a_frozen_page(long revision, int ordinal)
    {
        var reads = new SequencedReads(Views)
        {
            Sequence = [new(1, 1, 0, HistoryStart, 1_200), new(2, revision, ordinal, HistoryStart, 1_200)]
        };
        using var shell = Shell(reads, HostTenant);
        using var scope = shell.CreateScope();
        var history = scope.ServiceProvider.GetRequiredService<EngineRuntimeHistoryReader>();
        var request = new GetRuntimeHistory("run-1", Limit: 1);
        var first = Assert.IsType<RuntimeHistoryPageView>(await history.ReadAsync(request));
        Assert.Single(first.Items);
        Assert.NotNull(first.NextContinuationToken);
        AssertInvalidHistoryPage(Assert.IsType<RuntimeHistoryPageView>(
            await history.ReadAsync(request with { Cursor = first.NextContinuationToken })));
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(1, 1)]
    public async Task Standard_history_requires_a_valid_first_retained_sequence(long retainedFrom, int ordinal)
    {
        var reads = new SequencedReads(Views)
        {
            Sequence = [new(1, 1, ordinal, HistoryStart, 1_200)],
            SequencePage = page => page with { RetainedFromSequence = retainedFrom }
        };
        using var shell = Shell(reads, HostTenant);
        using var scope = shell.CreateScope();
        var history = scope.ServiceProvider.GetRequiredService<EngineRuntimeHistoryReader>();
        AssertInvalidHistoryPage(Assert.IsType<RuntimeHistoryPageView>(await history.ReadAsync(new("run-1"))));
    }

    [Theory]
    [InlineData(1, "complete")]
    [InlineData(3, "partial")]
    public async Task Standard_history_is_partial_only_when_its_start_was_removed(long retainedFrom, string state)
    {
        var reads = new SequencedReads(Views)
        {
            Sequence = [],
            SequencePage = page => page with
            {
                Items = [new(retainedFrom, 1, 0, HistoryStart, 1_200)], RetainedFromSequence = retainedFrom,
                UpperSequence = retainedFrom, ScannedThroughSequence = retainedFrom
            }
        };
        using var shell = Shell(reads, HostTenant);
        using var scope = shell.CreateScope();
        var history = scope.ServiceProvider.GetRequiredService<EngineRuntimeHistoryReader>();
        var page = Assert.IsType<RuntimeHistoryPageView>(await history.ReadAsync(new("run-1")));

        Assert.Single(page.Items);
        Assert.Equal(state, page.Coverage.State);
        Assert.Equal(state == "complete", page.Coverage.Limitation is null);
        Assert.Equal(retainedFrom - 1, page.Coverage.PurgedThroughSequence);
    }

    [Theory]
    [InlineData("\"end\"")]
    [InlineData("""{"Outcome":"terminated","Operation":"cancel","Cleared":0}""")]
    [InlineData("""{"Outcome":"protected","Disposition":"terminated","Operation":"cancel","Cleared":0}""")]
    public async Task Standard_history_ends_a_cancelled_run_with_its_cancellation(string ending)
    {
        const string completedStart = """{"NativeStructure":1,"Kind":2,"At":1000,"Frame":"f2","Node":"leaf","Parent":"f1"}""";
        const string completed = """{"NativeStructure":1,"Kind":3,"At":1100,"Frame":"f2","Node":"leaf","Parent":"f1"}""";
        const string lostStart = """{"NativeStructure":1,"Kind":2,"At":1000,"Frame":"f3","Node":"lost","Parent":"f1"}""";
        const string lost = """{"NativeStructure":1,"Kind":5,"At":1100,"Frame":"f3","Node":"lost","Parent":"f1"}""";
        string[] entries = [HistoryStart, completedStart, completed, lostStart, lost];
        var journal = new Dictionary<string, JournalEntry[]> { ["run-1"] = [.. entries.Select(entry => new JournalEntry(1, entry))] };
        var view = Run("run-1", ActorStatus.Running, "orders@1", "orders", 1_000);
        var reads = new SequencedReads(view)
        {
            PointResult = _ => view, Journal = journal,
            Sequence = [.. entries.Select((entry, index) => new SequencedJournalEntry(index + 1, 1, index, entry, 1_200))]
        };
        // The run is cancelled after the reader looked it up and before it reads the journal.
        reads.SequencePage = page =>
        {
            if (view.Header.Status == ActorStatus.Cancelled) return page;
            view = view with { Header = view.Header with { Status = ActorStatus.Cancelled, EndedAt = 1_300 } };
            reads.Cancellation = new JournalCancellation(2, 1_300);
            journal["run-1"] = [.. journal["run-1"], new(2, ending)];
            var end = new SequencedJournalEntry(6, 2, 0, ending, 1_310);
            reads.Sequence.Add(end);
            return page with { Items = [.. page.Items, end], UpperSequence = 6, ScannedThroughSequence = 6 };
        };
        using var shell = Shell(reads, HostTenant);
        using var scope = shell.CreateScope();
        var history = scope.ServiceProvider.GetRequiredService<EngineRuntimeHistoryReader>();

        var page = Assert.IsType<RuntimeHistoryPageView>(await history.ReadAsync(new("run-1")));
        var cancelled = page.Items[^1];
        Assert.Equal(["ActivityStarted", "ActivityStarted", "ActivityCompleted", "ActivityStarted", "ActivityCancelled", "RunCancelled"], page.Items.Select(item => item.Name));
        Assert.Equal((6L, null, null), (cancelled.Sequence, cancelled.ActivityExecutionId, cancelled.ExecutableNodeId));
        Assert.Equal(1_300L, cancelled.OccurredAt.ToUnixTimeMilliseconds());
        Assert.Contains("RunCancelled", page.Coverage.SupportedKinds);
        Assert.Equivalent(cancelled, (await history.ReadEventAsync("run-1", cancelled.HistoryEventId))!.Event, strict: true);

        // Only an activity that the cancellation stopped has it in its own journal.
        var stopped = (await history.ReadAsync(new("run-1", ActivityExecutionId: "f1")))!;
        Assert.Equal(["ActivityStarted", "RunCancelled"], stopped.Items.Select(item => item.Name));
        var finished = (await history.ReadAsync(new("run-1", ActivityExecutionId: "f2")))!;
        Assert.Equal(["ActivityStarted", "ActivityCompleted"], finished.Items.Select(item => item.Name));
        var cancelledEarlier = (await history.ReadAsync(new("run-1", ActivityExecutionId: "f3")))!;
        Assert.Equal(["ActivityStarted", "ActivityCancelled"], cancelledEarlier.Items.Select(item => item.Name));
    }

    [Fact]
    public async Task A_reader_that_follows_a_run_gets_its_cancellation()
    {
        var view = Run("run-1", ActorStatus.Running, "orders@1", "orders", 1_000);
        var reads = new SequencedReads(view) { PointResult = _ => view, Sequence = [new(1, 1, 0, HistoryStart, 1_200)] };
        using var shell = Shell(reads, HostTenant);
        using var scope = shell.CreateScope();
        var history = scope.ServiceProvider.GetRequiredService<EngineRuntimeHistoryReader>();
        var before = (await history.ReadAsync(new("run-1")))!;
        Assert.Equal("ActivityStarted", Assert.Single(before.Items).Name);

        view = view with { Header = view.Header with { Status = ActorStatus.Cancelled, EndedAt = 1_300 } };
        reads.Sequence.Add(new(2, 2, 0, "\"end\"", 1_310));

        var after = (await history.ReadAsync(new("run-1", Cursor: before.CatchUpToken)))!;
        Assert.Equal(("RunCancelled", 2L), (Assert.Single(after.Items).Name, after.Items[0].Sequence));
    }

    [Fact]
    public async Task Standard_history_shows_no_cancellation_for_a_run_that_finished()
    {
        var reads = new SequencedReads(Views) { Sequence = [new(1, 1, 0, HistoryStart, 1_200), new(2, 2, 0, "\"end\"", 1_500)] };
        using var shell = Shell(reads, HostTenant);
        using var scope = shell.CreateScope();
        var history = scope.ServiceProvider.GetRequiredService<EngineRuntimeHistoryReader>();

        Assert.Equal("ActivityStarted", Assert.Single((await history.ReadAsync(new("run-1")))!.Items).Name);
    }

    [Fact]
    public async Task Standard_history_refuses_an_unrepresentable_page_timestamp()
    {
        var reads = new SequencedReads(Views)
        {
            Sequence = [new(1, 1, 0, HistoryStart, 1_200)],
            SequencePage = page => page with { AsOf = long.MinValue }
        };
        using var shell = Shell(reads, HostTenant);
        using var scope = shell.CreateScope();
        var history = scope.ServiceProvider.GetRequiredService<EngineRuntimeHistoryReader>();
        AssertInvalidHistoryPage(Assert.IsType<RuntimeHistoryPageView>(await history.ReadAsync(new("run-1"))));
    }

    [Fact]
    public async Task Standard_history_normalizes_only_transient_provider_read_failures()
    {
        var reads = new SequencedReads(Views) { Sequence = [] };
        using var shell = Shell(reads, HostTenant);
        using var scope = shell.CreateScope();
        var history = scope.ServiceProvider.GetRequiredService<EngineRuntimeHistoryReader>();
        var request = new GetRuntimeHistory("run-1");

        foreach (var transient in new Exception[]
        {
            new TimeoutException(), new JournalDbException(transient: true),
            new InvalidOperationException("Entity Framework wraps a transient failure.", new JournalDbException(transient: true))
        })
        {
            reads.SequencePage = _ => throw transient;
            var unavailable = await Assert.ThrowsAsync<RuntimeHistoryUnavailableException>(() => history.ReadAsync(request));
            Assert.Same(transient, unavailable.InnerException);
        }

        reads.SequencePage = _ => throw new JournalDbException(transient: false);
        await Assert.ThrowsAsync<JournalDbException>(() => history.ReadAsync(request));
        reads.SequencePage = _ => throw new ArgumentOutOfRangeException("afterSequence");
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => history.ReadAsync(request));
        reads.SequencePage = _ => throw new OperationCanceledException();
        await Assert.ThrowsAsync<OperationCanceledException>(() => history.ReadAsync(request));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task Standard_history_normalizes_transient_run_lookup_failures_before_and_after_reading(int failingLookup)
    {
        Exception failure = failingLookup == 1 ? new TimeoutException() : new JournalDbException(transient: true);
        var lookupCount = 0;
        var reads = new SequencedReads(Views)
        {
            Sequence = [new(1, 1, 0, HistoryStart, 1_200)],
            PointResult = _ => ++lookupCount == failingLookup ? throw failure : Views[0]
        };
        using var shell = Shell(reads, HostTenant);
        using var scope = shell.CreateScope();
        var history = scope.ServiceProvider.GetRequiredService<EngineRuntimeHistoryReader>();

        var unavailable = await Assert.ThrowsAsync<RuntimeHistoryUnavailableException>(() => history.ReadAsync(new("run-1")));
        Assert.Same(failure, unavailable.InnerException);
        Assert.Equal("read-run", unavailable.Operation);
        Assert.Equal(failingLookup, lookupCount);
        Assert.Equal(failingLookup - 1, reads.SequenceReads);
    }

    [Fact]
    public async Task Exact_history_event_is_read_by_its_id_from_any_position_in_a_commit()
    {
        const string completed = """{"NativeStructure":1,"Kind":3,"At":1100,"Frame":"f1","Node":"branch"}""";
        var reads = new SequencedReads(Views)
        {
            Sequence = [new(1, 1, 0, HistoryStart, 1_200), new(2, 1, 1, completed, 1_200), new(3, 2, 0, HistoryStart, 2_000)]
        };
        using var shell = Shell(reads, HostTenant);
        using var scope = shell.CreateScope();
        var history = scope.ServiceProvider.GetRequiredService<EngineRuntimeHistoryReader>();
        var page = Assert.IsType<RuntimeHistoryPageView>(await history.ReadAsync(new("run-1")));
        Assert.Equal(3, page.Items.Count);

        foreach (var item in page.Items)
        {
            var details = Assert.IsType<RuntimeHistoryEventDetailsView>(await history.ReadEventAsync("run-1", item.HistoryEventId));
            Assert.Equivalent(item, details.Event, strict: true);
            Assert.Equivalent(page.Coverage, details.Coverage, strict: true);
        }

        var second = page.Items[1].HistoryEventId;
        Assert.Null(await history.ReadEventAsync("run-2", second));
        Assert.Null(await history.ReadEventAsync("run-1", "3" + second[1..]));
        Assert.Null(await history.ReadEventAsync("run-1", "9" + second[1..]));
        foreach (var unknown in new[] { "", ":", "event", "0:history:x", "-1:history:x" })
            Assert.Null(await history.ReadEventAsync("run-1", unknown));

        using var foreign = Shell(reads, PersistenceAccessContext.Scoped(new PersistenceScope("foreign")));
        using var foreignScope = foreign.CreateScope();
        Assert.Null(await foreignScope.ServiceProvider.GetRequiredService<EngineRuntimeHistoryReader>().ReadEventAsync("run-1", second));
    }

    [Fact]
    public async Task Exact_history_event_that_can_no_longer_be_read_is_missing_or_invalid()
    {
        var reads = new SequencedReads(Views) { Sequence = [new(1, 1, 0, HistoryStart, 1_200)] };
        using var shell = Shell(reads, HostTenant);
        using var scope = shell.CreateScope();
        var history = scope.ServiceProvider.GetRequiredService<EngineRuntimeHistoryReader>();
        var id = Assert.IsType<RuntimeHistoryPageView>(await history.ReadAsync(new("run-1"))).Items[0].HistoryEventId;

        reads.SequencePage = page => page with { Items = [page.Items[0] with { Entry = null }] };
        Assert.Null(await history.ReadEventAsync("run-1", id));
        reads.SequencePage = page => page with { Items = [page.Items[0] with { Entry = """{"NativeStructure":2}""" }] };
        await Assert.ThrowsAsync<RuntimeHistoryIntegrityException>(() => history.ReadEventAsync("run-1", id));
    }

    private const string HistoryStart = """{"NativeStructure":1,"Kind":2,"At":1000,"Frame":"f1","Node":"branch"}""";

    private static void AssertInvalidHistoryPage(RuntimeHistoryPageView page)
    {
        Assert.Equal("invalid", page.Coverage.State);
        Assert.Empty(page.Items);
        Assert.Equal(0, page.ScannedThroughSequence);
        Assert.Null(page.NextContinuationToken);
        Assert.Null(page.CatchUpToken);
    }

    private sealed class JournalDbException(bool transient) : DbException
    {
        public override bool IsTransient => transient;
    }

    [Fact]
    public async Task Details_read_one_committed_run_and_preserve_its_summary_and_permissions()
    {
        var reads = new Reads(Views);
        var authorization = new InspectionAccess(structure: true, values: false);
        using var shell = Shell(reads, HostTenant, authorization);
        var executables = (InMemoryWorkflowExecutableStore)shell.GetRequiredService<IWorkflowExecutableStore>();
        var executable = Compiled.ExecutableOf("orders@1", "orders", Compiled.Sequence("root", Compiled.WriteLine("w", Compiled.Literal("text", "hi"))));
        await executables.SaveAsync(executable);
        using var request = shell.CreateScope();
        var details = request.ServiceProvider.GetRequiredService<IWorkflowInstanceDetailsService>();

        var view = Assert.IsType<Elsa.Workflows.Runtime.Api.Models.WorkflowInstanceDetailsView>(
            await details.GetAsync(new("run-1"), CancellationToken.None));

        // Once for the run, and once after its journal was read, to see that it still exists.
        Assert.Equal([(Scope, new ActorRef("run-1")), (Scope, new ActorRef("run-1"))], reads.Gets);
        Assert.Empty(reads.Queries);
        // This host reads no committed state, which would rule an incident out, so the journal is read for one.
        Assert.Equal((Scope, new ActorRef("run-1")), Assert.Single(reads.Tails));
        Assert.Equal(("run-1", "Completed", executable.Identity.ArtifactHash, Tenant),
            (view.Instance.WorkflowExecutionId, view.Instance.Status, view.Instance.ArtifactHash, view.Instance.TenantId));
        Assert.Equal(DateTimeOffset.FromUnixTimeMilliseconds(1_000), view.Instance.StartedAt);
        Assert.Equal(DateTimeOffset.FromUnixTimeMilliseconds(1_500), view.Instance.CompletedAt);
        Assert.Empty(view.Activities);
        Assert.True(view.ActivitiesDeferred);
        Assert.Empty(view.Incidents);
        Assert.Empty(view.Outputs);
        Assert.Null(view.ActivityNextContinuationToken);
        Assert.Null(view.PersistenceMode);
        Assert.Null(view.InspectionGranularity);
        Assert.False(view.Permissions!.CanManage);
        Assert.False(view.Permissions.CanInspectValues);
        Assert.Equal(["run-1"], authorization.StructureChecks);
        Assert.Equal(["run-1"], authorization.ValueChecks);
    }

    [Fact]
    public async Task Details_make_missing_wrong_scope_wrong_identity_and_hidden_runs_indistinguishable()
    {
        var run = Views[0];
        var reads = new Reads { PointResult = reference => reference.Id switch
        {
            "wrong-id" => run,
            "wrong-tenant" => run with { Header = run.Header with { Ref = reference, Tenant = "other" } },
            "wrong-type" => run with { Header = run.Header with { Ref = reference, Type = "schedule" } },
            "run-1" => run,
            _ => null
        } };
        var authorization = new InspectionAccess(structure: false, values: true);
        using var shell = Shell(reads, HostTenant, authorization);
        using var request = shell.CreateScope();
        var details = request.ServiceProvider.GetRequiredService<IWorkflowInstanceDetailsService>();
        foreach (var id in new[] { "missing", "wrong-id", "wrong-tenant", "wrong-type", "run-1" })
            Assert.Null(await details.GetAsync(new(id), CancellationToken.None));
        Assert.Equal(["run-1"], authorization.StructureChecks);
        Assert.Empty(authorization.ValueChecks);
        Assert.Empty(reads.Tails);

        reads.Gets.Clear();
        using var other = Shell(reads, PersistenceAccessContext.Scoped(new PersistenceScope("other")));
        using var across = Shell(reads, PersistenceAccessContext.PrivilegedAcrossScopes(new PersistenceAccessPurpose("engine-run-detail-test")));
        foreach (var denied in new[] { other, across })
        {
            using var deniedRequest = denied.CreateScope();
            Assert.Null(await deniedRequest.ServiceProvider.GetRequiredService<IWorkflowInstanceDetailsService>()
                .GetAsync(new("run-1"), CancellationToken.None));
        }
        Assert.Empty(reads.Gets);
    }

    /// <summary>A background activity is scheduled when its job is saved, and started when a host runs it.</summary>
    [Theory]
    [InlineData(4_000L, 4_000L)]
    [InlineData(500L, 1_000L)]
    [InlineData(9_000L, 5_000L)]
    public async Task A_run_shows_how_long_a_background_job_waited_for_a_host(long hostClock, long started)
    {
        var journal = new Dictionary<string, JournalEntry[]>
        {
            ["run-1"] =
            [
                new(1, Entry(new(1, Native.NativeJournalKind.Started, 1_000, "f1", "call", null))),
                new(2, Entry(new(1, Native.NativeJournalKind.Completed, 5_000, "f1", "call", null) { StartedAt = hostClock }))
            ]
        };
        var reads = new Reads(Run("run-1", ActorStatus.Finished, "orders@1", "orders", 1_000)) { Journal = journal };
        using var shell = Shell(reads, HostTenant);
        using var scope = shell.CreateScope();

        var activity = (await scope.ServiceProvider.GetRequiredService<IActivityExecutionInspectionService>()
            .GetAsync(new("run-1", "f1"), CancellationToken.None))!;

        Assert.Equal((1_000L, started, 5_000L), (activity.ScheduledAt.ToUnixTimeMilliseconds(),
            activity.StartedAt!.Value.ToUnixTimeMilliseconds(), activity.CompletedAt!.Value.ToUnixTimeMilliseconds()));

        static string Entry(Native.NativeStructuralJournal entry) => System.Text.Json.JsonSerializer.Serialize(entry);
    }

    [Fact]
    public async Task Browse_and_point_project_one_exact_native_timeline_across_journal_pages()
    {
        var entries = new JournalEntry[]
        {
            new(1, "\"c:old:before-upgrade\""),
            new(2, "\"t:1000\""),
            new(2, "\"b:f1:root:\""),
            new(2, "\"a:f2:1\""),
            new(3, "\"t:1100\""),
            new(3, "\"b:f2:child:with-colon:f1\""),
            new(4, "\"t:900\""),
            new(4, "\"b:f3:other:f1\""),
            new(5, "\"t:1300\""),
            new(5, "\"f:f2:child:with-colon\""),
            new(5, "\"x:f3:other\""),
            new(5, "\"c:f1:root\"")
        };
        var journal = new Dictionary<string, JournalEntry[]> { ["run-1"] = entries, ["minimal"] = entries };
        var reads = new Reads(Run("run-1", ActorStatus.Running, "orders@1", "orders", 1_000),
            Run("minimal", ActorStatus.Finished, "orders@1", "orders", 1_000, 1_500,
            history: Elsa.Actors.Core.History.Minimal))
        {
            Journal = journal
        };
        using var shell = Shell(reads, HostTenant);
        using var scope = shell.CreateScope();
        var services = scope.ServiceProvider;
        var browse = services.GetRequiredService<IActivityExecutionBrowseSource>();
        var run = (await browse.FindWorkflowAsync("run-1", CancellationToken.None))!;
        // A later turn commits between the first and second physical reads; it must not enter the first browse or its cursor pages.
        reads.ReadTail = () =>
        {
            journal["run-1"] = [.. entries, new(6, "\"t:1400\""), new(6, "\"b:f4:later:f1\"")];
            reads.ReadTail = null;
        };
        var first = (await run.BrowseAsync(new("run-1", 1, offset: 0), null, CancellationToken.None))!;
        Assert.Equal(5, first.JournalHeadRevision);
        Assert.Equal(3, first.Page.TotalCount);
        Assert.Equal("f1", Assert.Single(first.Page.Items).Execution.ActivityExecutionId);
        var next = (await run.BrowseAsync(new("run-1", 2, offset: 1), first.JournalHeadRevision, CancellationToken.None))!;
        Assert.Equal(3, next.Page.TotalCount);
        Assert.Equal(["f2", "f3"], next.Page.Items.Select(item => item.Execution.ActivityExecutionId));
        var refreshed = (await run.BrowseAsync(new("run-1", 10), null, CancellationToken.None))!;
        Assert.Equal(6, refreshed.JournalHeadRevision);
        Assert.Equal(4, refreshed.Page.TotalCount);
        Assert.All(refreshed.Page.Items, item => Assert.Empty(item.Execution.OutcomeNames));

        var children = (await run.BrowseAsync(new("run-1", 10, ancestorActivityExecutionId: "f1"), first.JournalHeadRevision,
            CancellationToken.None))!.Page;
        Assert.Equal(["f2", "f3"], children.Items.Select(item => item.Execution.ActivityExecutionId));
        Assert.Equal(["Faulted", "Cancelled"], children.Items.Select(item => item.Execution.Status.ToString()));
        Assert.Equal(900L, children.Items[1].Execution.StartedAt!.Value.ToUnixTimeMilliseconds());
        Assert.All(children.Items, item => Assert.Equal("f1", item.Execution.ParentActivityExecutionId));
        Assert.Null(await run.BrowseAsync(new("other-run", 10), null, CancellationToken.None));

        var point = services.GetRequiredService<IActivityExecutionInspectionService>();
        reads.Tails.Clear();
        var child = (await point.GetAsync(new("run-1", "f2"), CancellationToken.None))!;
        Assert.Equal("child:with-colon", child.ExecutableNodeId);
        Assert.Equal((1_000L, 1_100L, 1_300L), (child.ScheduledAt.ToUnixTimeMilliseconds(),
            child.StartedAt!.Value.ToUnixTimeMilliseconds(), child.CompletedAt!.Value.ToUnixTimeMilliseconds()));
        // f2 faulted, so its turn is read to the end, where an incident it raised would be (#6727): two pages more.
        Assert.Equal(7, reads.Tails.Count);
        Assert.Empty(child.OutcomeNames);
        var root = (await point.GetAsync(new("run-1", "f1"), CancellationToken.None))!;
        Assert.Equal("Completed", root.Status);
        Assert.Empty(root.OutcomeNames);
        Assert.Null(await point.GetAsync(new("run-1", "old"), CancellationToken.None));
        var minimal = (await browse.FindWorkflowAsync("minimal", CancellationToken.None))!;
        Assert.Empty((await minimal.BrowseAsync(new("minimal", 10), null, CancellationToken.None))!.Page.Items);
        Assert.All(reads.Tails, tail => Assert.Equal((Scope, new ActorRef("run-1")), tail));
    }

    [Theory]
    [InlineData("orders@1", true, "Node 'Greet the customer' (greet), input 'text': VF-SEL-001: The field 'name' of the result of 'Look up the customer' (lookup) cannot be read.")]
    [InlineData("orders@1", false, "Node 'greet', input 'text': VF-SEL-001: The field 'name' of the result of 'lookup' cannot be read.")]
    // A run a Test Run started as a child carries its parent's reference: those names are not this run's steps.
    [InlineData("parent@1", true, "Node 'greet', input 'text': VF-SEL-001: The field 'name' of the result of 'lookup' cannot be read.")]
    public async Task A_step_read_names_the_steps_in_its_messages_as_their_author_did(string referenceArtifact, bool named, string expected)
    {
        // #6959: the engine names a step by its node id, and the journal keeps that. The names are frozen on the run's
        // source reference, so the read adds them. A run without names reads as stored.
        static JournalEntry Record(string json) => new(1, json);
        const string stored = "Node 'greet', input 'text': VF-SEL-001: The field 'name' of the result of 'lookup' cannot be read.";
        var journal = new Dictionary<string, JournalEntry[]>
        {
            ["run-1"] =
            [
                Record("""{"NativeStructure":1,"Kind":0,"At":1000}"""),
                Record("""{"NativeStructure":1,"Kind":2,"At":1000,"Frame":"f1","Node":"root"}"""),
                Record("""{"NativeStructure":1,"Kind":7,"At":1005,"Frame":"f1","Node":"root","Code":"VF-VAR-001","Message":"Variable 'total' was written on version 1, which another step ('lookup') replaced with version 2 before this write.","Severity":"Warning"}"""),
                Record("""{"NativeStructure":1,"Kind":1,"At":1010,"Frame":"f2"}"""),
                Record("""{"NativeStructure":1,"Kind":4,"At":1020,"Frame":"f2","Node":"greet","Parent":"f1"}"""),
                Record($$"""{"NativeStructure":1,"Kind":6,"At":1020,"Frame":"f2","Node":"greet","Parent":"f1","Code":"VF-SEL-001","Message":"{{stored}}"}"""),
                // A container faults with its child's fault and records it as its own incident.
                Record("""{"NativeStructure":1,"Kind":4,"At":1030,"Frame":"f1","Node":"root"}"""),
                Record($$"""{"NativeStructure":1,"Kind":6,"At":1030,"Frame":"f1","Node":"root","Code":"VF-SEL-001","Message":"{{stored}}"}""")
            ]
        };
        var published = new Elsa.Workflows.Engine.Model.WorkflowActors.WorkflowPublishedStart("reference-1", "definition", "orders", "1", "orders-v1", "1", "activation-1",
            "slot-1", "default", 1, "digest", null);
        var references = new InMemoryWorkflowExecutableSourceReferenceStore();
        var now = DateTimeOffset.UtcNow;
        await references.SaveAsync(new WorkflowExecutableSourceReference("reference-1", referenceArtifact, "definition", "orders", "1", "orders", "orders-v1", "1",
            now, now, WorkflowExecutableReferenceScope.Published, ActivationId: "activation-1", SlotId: "slot-1", TenantId: Tenant,
            ActivityPresentation: named
                ? [new("greet", "Greet the customer"), new("lookup", "Look up the customer"), new("root", "  "), new(null!, "No step")]
                : []));
        var reads = new Reads(Run("run-1", ActorStatus.Faulted, "orders@1", "orders", 1_000, 1_100, published: published)) { Journal = journal };
        using var shell = Shell(reads, HostTenant, references: references);
        using var scope = shell.CreateScope();
        var point = scope.ServiceProvider.GetRequiredService<IActivityExecutionInspectionService>();

        var step = (await point.GetAsync(new("run-1", "f2"), CancellationToken.None))!;
        var container = (await point.GetAsync(new("run-1", "f1"), CancellationToken.None))!;

        Assert.Equal("greet", step.ExecutableNodeId);
        Assert.Equal(expected, Assert.Single(step.Incidents).Message);
        // The container shows its child's fault as the child does.
        Assert.Equal("root", container.ExecutableNodeId);
        Assert.Equal(expected, Assert.Single(container.Incidents).Message);
        // The run's own incidents (#6963) read as the steps' do.
        var run = (await scope.ServiceProvider.GetRequiredService<IWorkflowInstanceDetailsService>().GetAsync(new("run-1"), CancellationToken.None))!;
        Assert.Equal([("f2:incident:1", "f2", "greet", expected), ("f1:incident:1", "f1", "root", expected)],
            run.Incidents.Select(incident => (incident.IncidentId, incident.ActivityExecutionId!, incident.ExecutableNodeId!, incident.Message)));
        Assert.Contains(expected.Contains("Look up", StringComparison.Ordinal) ? "another step ('Look up the customer' (lookup))" : "another step ('lookup')",
            Assert.Single(container.Warnings!).Message, StringComparison.Ordinal);
    }

    private const string RefusedText = "Input 'text' refused 'hunter2'.";

    // A step refused before it started, and the container that faults with it; then a second step's fault, which this
    // container does not repeat.
    private static JournalEntry[] FaultedJournal(bool open = false)
    {
        var left = open ? ",\"Open\":true" : "";
        return
        [
            new(1, """{"NativeStructure":1,"Kind":0,"At":1000}"""),
            new(1, """{"NativeStructure":1,"Kind":2,"At":1000,"Frame":"f1","Node":"root"}"""),
            new(1, """{"NativeStructure":1,"Kind":1,"At":1010,"Frame":"f2"}"""),
            new(2, """{"NativeStructure":1,"Kind":0,"At":1020}"""),
            new(2, """{"NativeStructure":1,"Kind":4,"At":1020,"Frame":"f2","Node":"greet","Parent":"f1"}"""),
            new(2, $$"""{"NativeStructure":1,"Kind":6,"At":1020,"Frame":"f2","Node":"greet","Parent":"f1","Code":"input.refused","Message":"{{RefusedText}}"{{left}}}"""),
            new(2, """{"NativeStructure":1,"Kind":4,"At":1030,"Frame":"f1","Node":"root"}"""),
            new(2, $$"""{"NativeStructure":1,"Kind":6,"At":1030,"Frame":"f1","Node":"root","Code":"input.refused","Message":"{{RefusedText}}"{{left}}}""")
        ];
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Details_list_the_incidents_the_activity_timeline_records(bool values)
    {
        // #6963: the run listed none while its steps reported them.
        var reads = new Reads(Run("run-1", ActorStatus.Faulted, "orders@1", "orders", 1_000, 1_100))
            { Journal = new Dictionary<string, JournalEntry[]> { ["run-1"] = FaultedJournal() } };
        using var shell = Shell(reads, HostTenant, new InspectionAccess(structure: true, values));
        using var scope = shell.CreateScope();
        var services = scope.ServiceProvider;

        var incidents = (await services.GetRequiredService<IWorkflowInstanceDetailsService>().GetAsync(new("run-1"), CancellationToken.None))!.Incidents;

        Assert.Equal([("f2:incident:1", "f2", "greet", 1_020L), ("f1:incident:1", "f1", "root", 1_030L)], incidents.Select(incident =>
            (incident.IncidentId, incident.ActivityExecutionId!, incident.ExecutableNodeId!, incident.CreatedAt.ToUnixTimeMilliseconds())));
        Assert.All(incidents, incident => Assert.Equal(("run-1", "Error", "Blocking", true, "input.refused", null),
            (incident.WorkflowExecutionId, incident.Severity, incident.Status, incident.IsBlocking, incident.FailureType, incident.ResolvedAt)));
        Assert.All(incidents, incident => Assert.Equal(values ? RefusedText : "Incident details are redacted.", incident.Message));

        // Each step's own read shows the same incident.
        var point = services.GetRequiredService<IActivityExecutionInspectionService>();
        foreach (var incident in incidents)
        {
            var own = Assert.Single((await point.GetAsync(new("run-1", incident.ActivityExecutionId!), CancellationToken.None))!.Incidents);
            Assert.Equal((incident.IncidentId, incident.Status, incident.FailureType, incident.Message, incident.CreatedAt),
                (own.IncidentId, own.Status, own.FailureType, own.Message, own.CreatedAt));
            Assert.Equal(incident.Metadata, own.Metadata);
            // The container names the child that made it fault, also where it alone is read.
            Assert.Equal(own.IncidentId == "f1:incident:1" ? new("f2:incident:1", "f2", "greet", "child-fault") : (ActivityExecutionIncidentCausationView?)null,
                own.Causation);
        }
    }

    [Fact]
    public async Task An_incident_the_workflow_continues_with_is_open_and_names_no_child_as_its_cause()
    {
        var reads = new Reads(Run("run-1", ActorStatus.Finished, "orders@1", "orders", 1_000, 1_100))
            { Journal = new Dictionary<string, JournalEntry[]> { ["run-1"] = FaultedJournal(open: true) } };
        using var shell = Shell(reads, HostTenant);
        using var scope = shell.CreateScope();

        var details = (await scope.ServiceProvider.GetRequiredService<IWorkflowInstanceDetailsService>().GetAsync(new("run-1"), CancellationToken.None))!;

        Assert.Equal(2, details.Incidents.Count);
        Assert.All(details.Incidents, incident =>
        {
            Assert.Equal(("Open", false), (incident.Status, incident.IsBlocking));
            Assert.Empty(incident.Metadata);
        });
    }

    [Fact]
    public async Task Each_retry_resolves_the_incident_it_was_for_and_numbers_its_attempt()
    {
        static string Row(int kind, int at, string rest) => $$"""{"NativeStructure":1,"Kind":{{kind}},"At":{{at}},"Node":"greet",{{rest}}}""";
        static JournalEntry[] Fail(int revision, string frame) =>
        [
            new(revision, Row(2, revision * 100, $"\"Frame\":\"{frame}\"")),
            new(revision, Row(4, revision * 100 + 1, $"\"Frame\":\"{frame}\"")),
            new(revision, Row(6, revision * 100 + 1, $"\"Frame\":\"{frame}\",\"Code\":\"order.refused\",\"Message\":\"No stock.\",\"Open\":true")),
            new(revision, $"\"intervention:{frame}:i{revision}\"")
        ];
        static JournalEntry Retry(int revision, string frame, string successor) =>
            new(revision, Row(8, revision * 100, $"\"Frame\":\"{frame}\",\"Successor\":\"{successor}\",\"Reason\":\"Stock came in.\""));
        var reads = new Reads(Run("run-1", ActorStatus.Running, "orders@1", "orders", 1_000))
        {
            Journal = new Dictionary<string, JournalEntry[]>
                { ["run-1"] = [.. Fail(1, "f1"), Retry(2, "f1", "f2"), .. Fail(3, "f2"), Retry(4, "f2", "f3"), .. Fail(5, "f3")] }
        };
        using var shell = Shell(reads, HostTenant);
        using var scope = shell.CreateScope();

        var details = (await scope.ServiceProvider.GetRequiredService<IWorkflowInstanceDetailsService>().GetAsync(new("run-1"), CancellationToken.None))!;

        Assert.Equal([("f1", "Resolved", 200L), ("f2", "Resolved", 400L), ("f3", "Open", null)], details.Incidents.Select(incident =>
            (incident.ActivityExecutionId!, incident.Status, incident.ResolvedAt?.ToUnixTimeMilliseconds())));
        var point = scope.ServiceProvider.GetRequiredService<IActivityExecutionInspectionService>();
        ActivityExecutionRetryView?[] retries = [null, new(2, "f1", "Stock came in."), new(3, "f2", "Stock came in.")];
        for (var attempt = 0; attempt < retries.Length; attempt++)
        {
            var step = (await point.GetAsync(new("run-1", "f" + (attempt + 1)), CancellationToken.None))!;
            Assert.Equal(retries[attempt], step.Retry);
            Assert.Equal(details.Incidents.ElementAt(attempt).Status, Assert.Single(step.Incidents).Status);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_containers_incident_is_withheld_when_the_child_it_repeats_has_a_sensitive_input(bool sensitive)
    {
        var reads = new Reads(Run("run-1", ActorStatus.Faulted, "orders@1", "orders", 1_000, 1_100))
            { Journal = new Dictionary<string, JournalEntry[]> { ["run-1"] = FaultedJournal() } };
        var audit = new CapturedAudit();
        using var shell = Shell(reads, HostTenant, references: new InMemoryWorkflowExecutableSourceReferenceStore(), audit: audit);
        await ((InMemoryWorkflowExecutableStore)shell.GetRequiredService<IWorkflowExecutableStore>()).SaveAsync(Compiled.ExecutableOf("orders@1", "orders",
            Compiled.Sequence("root", Compiled.WriteLine("greet", Compiled.VariableRead("text", "v-token",
                policy: new(DurableValueLifecycle.Instance, DurableValueStorage.Inline, isSensitive: sensitive))))));
        using var scope = shell.CreateScope();
        var inspection = scope.ServiceProvider.GetRequiredService<IWorkflowRunInspection>();

        var run = (await inspection.GetAsync(new("run-1", ActivityExecutionId: "f1"), CancellationToken.None))!;

        Assert.Equal(["f2", "f1"], run.Incidents.Select(incident => incident.ActivityExecutionId));
        Assert.All(run.Incidents.Concat(run.Selection!.Execution!.Incidents), incident =>
        {
            Assert.Equal(sensitive, incident.SensitiveInputs);
            Assert.Equal(sensitive, !(incident.Message ?? "").Contains("hunter2", StringComparison.Ordinal));
        });
        // The other step was only read to decide what to withhold.
        Assert.Equal(["workflow-values.run", "workflow-values.step"], audit.Items.Select(item => item.Action));
        Assert.Equal("f1", audit.Items[1].Detail["ActivityExecutionId"]);
        // The container's incident is on the container, in the run's list and on the selected step.
        Assert.Equal(["greet", "root"], run.Incidents.Select(incident => incident.ExecutableNodeId));
        Assert.Equal("root", Assert.Single(run.Selection.Execution.Incidents).ExecutableNodeId);
    }

    [Fact]
    public async Task A_page_that_shows_correlation_ids_and_an_opened_step_are_each_audited_once()
    {
        var correlated = Views.Select(view => view.Header.Ref.Id is "run-1" or "run-4" ? view with
        {
            Header = view.Header with
            {
                Labels = new Dictionary<string, string>(view.Header.Labels) { [Native.NativeLabels.CorrelationId] = "private-canary" }
            }
        } : view).ToArray();
        var reads = new Reads(correlated) { Journal = new Dictionary<string, JournalEntry[]> { ["run-4"] = FaultedJournal() } };
        var audit = new CapturedAudit();
        using var shell = Shell(reads, HostTenant, audit: audit);
        using var scope = shell.CreateScope();

        await ListAsync(shell, new ListWorkflowInstances(null, null, null, 25));
        Assert.NotNull(await scope.ServiceProvider.GetRequiredService<IActivityExecutionInspectionService>().GetAsync(new("run-4", "f2"), CancellationToken.None));

        Assert.Equal([("workflow-values.list", "workflow-runs"), ("workflow-values.step", "run-4")], audit.Items.Select(item => (item.Action, item.Target)));
        Assert.Equal("run-4,run-1", audit.Items[0].Detail["WorkflowExecutionIds"]);
        Assert.Equal("f2", audit.Items[1].Detail["ActivityExecutionId"]);
        Assert.DoesNotContain("private-canary", JsonSerializer.Serialize(audit.Items), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_container_names_no_child_whose_fault_it_was_not_told_of()
    {
        // An item held for an operator's retry leaves an open incident; the container faults on its own later.
        var reads = new Reads(Run("run-1", ActorStatus.Faulted, "orders@1", "orders", 1_000, 1_100))
        {
            Journal = new Dictionary<string, JournalEntry[]>
            {
                ["run-1"] =
                [
                    .. FaultedJournal(open: true)[..6],
                    new(3, """{"NativeStructure":1,"Kind":0,"At":1040}"""),
                    new(3, """{"NativeStructure":1,"Kind":4,"At":1040,"Frame":"f1","Node":"root"}"""),
                    new(3, """{"NativeStructure":1,"Kind":6,"At":1040,"Frame":"f1","Node":"root","Code":"items.refused","Message":"No items."}""")
                ]
            }
        };
        using var shell = Shell(reads, HostTenant);
        using var scope = shell.CreateScope();

        var details = (await scope.ServiceProvider.GetRequiredService<IWorkflowInstanceDetailsService>().GetAsync(new("run-1"), CancellationToken.None))!;

        Assert.Equal([("f2:incident:1", "Open"), ("f1:incident:1", "Blocking")], details.Incidents.Select(incident => (incident.IncidentId, incident.Status)));
        Assert.All(details.Incidents, incident => Assert.Empty(incident.Metadata));
    }

    [Fact]
    public async Task Details_of_a_run_retired_while_its_incidents_are_read_are_not_found()
    {
        var retired = false;
        var reads = new Reads
        {
            PointResult = _ => retired ? null : Views[0],
            Journal = new Dictionary<string, JournalEntry[]> { ["run-1"] = FaultedJournal() },
            ReadTail = () => retired = true
        };
        using var shell = Shell(reads, HostTenant);
        using var scope = shell.CreateScope();

        Assert.Null(await scope.ServiceProvider.GetRequiredService<IWorkflowInstanceDetailsService>().GetAsync(new("run-1"), CancellationToken.None));
    }

    [Theory]
    // A step the message opens with, whichever step is read.
    [InlineData("Node 'a': the expression threw.", "Node 'Step A' (a): the expression threw.")]
    [InlineData("Node 'b', input 'x': no value.", "Node 'Step B' (b), input 'x': no value.")]
    [InlineData("Finish node 'a' computed 7, which is not one outcome name.", "Finish node 'Step A' (a) computed 7, which is not one outcome name.")]
    [InlineData("Complete node 'a' has no enclosing GraphActivity.", "Complete node 'Step A' (a) has no enclosing GraphActivity.")]
    [InlineData("Complete node a computed 7, which names 'x', an outcome graph activity 'b' does not declare. It declares 'a'.",
        "Complete node 'Step A' (a) computed 7, which names 'x', an outcome graph activity 'Step B' (b) does not declare. It declares 'a'.")]
    [InlineData("Set Output 'a' names 'total', which GraphActivity 'b' does not declare as an output to assign.",
        "Set Output 'Step A' (a) names 'total', which GraphActivity 'Step B' (b) does not declare as an output to assign.")]
    [InlineData("Script 'a' names 'b', which GraphActivity 'c' does not declare as an output to assign.",
        "Script 'Step A' (a) names 'b', which GraphActivity 'c' does not declare as an output to assign.")]
    [InlineData("'a' sets the correlation id to a value that is not a string.", "'Step A' (a) sets the correlation id to a value that is not a string.")]
    [InlineData("The body of GraphActivity 'a' ended on 'b', which no outcome mapping covers.", "The body of GraphActivity 'Step A' (a) ended on 'b', which no outcome mapping covers.")]
    // A step named further on.
    [InlineData("Required input 'a' of GraphActivity 'a' has no value.", "Required input 'a' of GraphActivity 'Step A' (a) has no value.")]
    [InlineData("A Complete names outcome 'a', which GraphActivity 'b' does not declare.", "A Complete names outcome 'a', which GraphActivity 'Step B' (b) does not declare.")]
    [InlineData("Node 'a', input 'x': the result of 'b' has no field 'a'.", "Node 'Step A' (a), input 'x': the result of 'Step B' (b) has no field 'a'.")]
    [InlineData("Node 'c', input 'x': 'p.q' in the result of 'b' is null.", "Node 'c', input 'x': 'p.q' in the result of 'Step B' (b) is null.")]
    [InlineData("Variable 'a' was written on version 1, which another step ('b') replaced with version 2 before this write.",
        "Variable 'a' was written on version 1, which another step ('Step B' (b)) replaced with version 2 before this write.")]
    // Anything else in quotes is no step: an input, a field, a variable, an outcome or a record that shares a step's id.
    [InlineData("Node 'c', input 'a': the variable 'b' is not set.", "Node 'c', input 'a': the variable 'b' is not set.")]
    [InlineData("Activity output 'a' does not accept null.", "Activity output 'a' does not accept null.")]
    [InlineData("Input 'a' does not hold a value of type String.", "Input 'a' does not hold a value of type String.")]
    [InlineData("Definition 'a' is published in several channels.", "Definition 'a' is published in several channels.")]
    [InlineData("Order 'a' was not found.", "Order 'a' was not found.")]
    [InlineData("'a' is not a number, and 'b' sets nothing.", "'a' is not a number, and 'b' sets nothing.")]
    [InlineData("Complete node ab computed 7.", "Complete node ab computed 7.")]
    [InlineData("the result of 'b", "the result of 'b")]
    [InlineData("Node '", "Node '")]
    [InlineData("", "")]
    public void A_message_shows_a_named_step_by_name_and_id(string stored, string shown)
    {
        var names = new Dictionary<string, string> { ["a"] = "Step A", ["b"] = "Step B" };

        Assert.Equal(shown, IncidentStepNames.Show(stored, names));
    }

    [Fact]
    public void A_name_that_reads_like_a_step_reference_is_not_read_again()
    {
        var names = new Dictionary<string, string> { ["a"] = "the result of 'b'", ["b"] = "Node 'a'" };

        Assert.Equal("Node 'the result of 'b'' (a): the result of 'Node 'a'' (b) is null.",
            IncidentStepNames.Show("Node 'a': the result of 'b' is null.", names));
    }

    [Fact]
    public void An_id_that_holds_a_quote_is_read_whole()
    {
        var names = new Dictionary<string, string> { ["a"] = "Step A", ["a'b"] = "Step AB" };

        Assert.Equal("Node 'Step AB' (a'b): the result of 'Step A' (a) is null.", IncidentStepNames.Show("Node 'a'b': the result of 'a' is null.", names));
    }

    [Theory]
    [InlineData("Node 'a'b': failed", "Node 'a'b': failed")]
    [InlineData("Node 'a'b': the result of 'a' is null.", "Node 'a'b': the result of 'Step A' (a) is null.")]
    [InlineData("Node 'a': the result of 'a'b' is null.", "Node 'Step A' (a): the result of 'a'b' is null.")]
    [InlineData("'a'b' sets the correlation id to a value that is not a string.", "'a'b' sets the correlation id to a value that is not a string.")]
    [InlineData("Complete node a'b computed 7.", "Complete node a'b computed 7.")]
    [InlineData("Complete node a computed 7.", "Complete node 'Step A' (a) computed 7.")]
    public void A_named_id_is_not_read_inside_a_longer_id_that_has_no_name(string stored, string shown)
    {
        // #6980: the whole id is read first, among every step's; only then is its name looked up.
        var names = new Dictionary<string, string> { ["a"] = "Step A" };

        Assert.Equal(shown, IncidentStepNames.Show(stored, names, ["a", "a'b", "root"]));
    }

    [Fact]
    public void Engine_wording_inside_an_id_that_was_read_is_not_read_again()
    {
        // #6980: the id "the result of 'a" holds the words before another step's id. Once read whole, nothing inside it
        // is read as a step, whether it has a name or not.
        const string stored = "Node 'the result of 'a': failed.";
        string[] steps = ["a", "the result of 'a"];

        Assert.Equal(stored, IncidentStepNames.Show(stored, new Dictionary<string, string> { ["a"] = "Step A" }, steps));
        Assert.Equal("Node 'R' (the result of 'a): failed.",
            IncidentStepNames.Show(stored, new Dictionary<string, string> { ["a"] = "Step A", ["the result of 'a"] = "R" }, steps));
        // The closing quote of an id that was read opens no step either.
        Assert.Equal("Script 'X' (my GraphActivity ) names 'b', which GraphActivity 'Step C' (c) does not declare as an output to assign.",
            IncidentStepNames.Show("Script 'my GraphActivity ' names 'b', which GraphActivity 'c' does not declare as an output to assign.",
                new Dictionary<string, string> { ["my GraphActivity "] = "X", [" names "] = "N", ["c"] = "Step C" }, ["b"]));
    }

    [Theory]
    [InlineData("missing", "orders@1")]
    [InlineData("whitespace", "orders@1")]
    [InlineData("id", "orders@1")]
    [InlineData("named", "orders@1")]
    // The guards still hold: a child run a Test Run started carries its parent's reference.
    [InlineData("named", "parent@1")]
    public async Task A_step_read_reads_a_step_id_whole_before_it_names_it(string longer, string referenceArtifact)
    {
        // #6980: 'a' is named. 'a'b' is a step of the executable whose name is missing, blank or its own id, so a message
        // that names 'a'b' reads as stored, while 'a' in the same message is still named.
        static JournalEntry Record(string json) => new(1, json);
        const string incident = "Node 'a'b': the result of 'a' is null.";
        const string warning = "Variable 'total' was written on version 1, which another step ('a'b') replaced with version 2 before this write.";
        var journal = new Dictionary<string, JournalEntry[]>
        {
            ["run-1"] =
            [
                Record("""{"NativeStructure":1,"Kind":0,"At":1000}"""),
                Record("""{"NativeStructure":1,"Kind":2,"At":1000,"Frame":"f1","Node":"root"}"""),
                Record("""{"NativeStructure":1,"Kind":1,"At":1010,"Frame":"f2"}"""),
                Record("""{"NativeStructure":1,"Kind":2,"At":1015,"Frame":"f2","Node":"a'b","Parent":"f1"}"""),
                Record($$"""{"NativeStructure":1,"Kind":7,"At":1018,"Frame":"f2","Node":"a'b","Parent":"f1","Code":"VF-VAR-001","Message":"{{warning}}","Severity":"Warning"}"""),
                Record("""{"NativeStructure":1,"Kind":4,"At":1020,"Frame":"f2","Node":"a'b","Parent":"f1"}"""),
                Record($$"""{"NativeStructure":1,"Kind":6,"At":1020,"Frame":"f2","Node":"a'b","Parent":"f1","Code":"VF-SEL-001","Message":"{{incident}}"}""")
            ]
        };
        var published = new Elsa.Workflows.Engine.Model.WorkflowActors.WorkflowPublishedStart("reference-1", "definition", "orders", "1", "orders-v1", "1", "activation-1",
            "slot-1", "default", 1, "digest", null);
        var references = new InMemoryWorkflowExecutableSourceReferenceStore();
        var now = DateTimeOffset.UtcNow;
        WorkflowExecutableActivityPresentationRecord[] presentation = longer switch
        {
            "missing" => [new("a", "Step A")],
            "whitespace" => [new("a", "Step A"), new("a'b", " ")],
            "id" => [new("a", "Step A"), new("a'b", "a'b")],
            _ => [new("a", "Step A"), new("a'b", "Step AB")]
        };
        await references.SaveAsync(new WorkflowExecutableSourceReference("reference-1", referenceArtifact, "definition", "orders", "1", "orders", "orders-v1", "1",
            now, now, WorkflowExecutableReferenceScope.Published, ActivationId: "activation-1", SlotId: "slot-1", TenantId: Tenant,
            ActivityPresentation: presentation));
        var reads = new Reads(Run("run-1", ActorStatus.Faulted, "orders@1", "orders", 1_000, 1_100, published: published)) { Journal = journal };
        using var shell = Shell(reads, HostTenant, references: references);
        await ((InMemoryWorkflowExecutableStore)shell.GetRequiredService<IWorkflowExecutableStore>()).SaveAsync(Compiled.ExecutableOf("orders@1", "orders",
            Compiled.Sequence("root", Compiled.WriteLine("a", Compiled.Literal("text", "hi")), Compiled.WriteLine("a'b", Compiled.Literal("text", "hi")))));
        using var scope = shell.CreateScope();
        var point = scope.ServiceProvider.GetRequiredService<IActivityExecutionInspectionService>();

        var step = (await point.GetAsync(new("run-1", "f2"), CancellationToken.None))!;

        Assert.Equal("a'b", step.ExecutableNodeId);
        var (shownIncident, shownWarning) = (longer, referenceArtifact) switch
        {
            (_, "parent@1") => (incident, warning),
            ("named", _) => ("Node 'Step AB' (a'b): the result of 'Step A' (a) is null.",
                "Variable 'total' was written on version 1, which another step ('Step AB' (a'b)) replaced with version 2 before this write."),
            _ => ("Node 'a'b': the result of 'Step A' (a) is null.", warning)
        };
        Assert.Equal(shownIncident, Assert.Single(step.Incidents).Message);
        Assert.Equal(shownWarning, Assert.Single(step.Warnings!).Message);
    }

    [Fact]
    public async Task A_step_read_returns_its_warnings_and_a_step_refused_before_it_started_has_no_start()
    {
        // #6795: a warning a step raised, also one raised while its inputs were evaluated (before its start), is on its
        // execution. #6794: a step whose inputs were refused faults with no start.
        static JournalEntry Record(string json) => new(1, json);
        var journal = new Dictionary<string, JournalEntry[]>
        {
            ["run-1"] =
            [
                Record("""{"NativeStructure":1,"Kind":0,"At":1000}"""),
                Record("""{"NativeStructure":1,"Kind":2,"At":1000,"Frame":"f1","Node":"root"}"""),
                Record("""{"NativeStructure":1,"Kind":1,"At":1010,"Frame":"f2"}"""),
                Record("""{"NativeStructure":1,"Kind":7,"At":1020,"Frame":"f2","Node":"child","Parent":"f1","Code":"VF-NULL-001","Message":"Variable 'count' used its type default because DefaultOnNull is enabled.","Severity":"Information"}"""),
                Record("""{"NativeStructure":1,"Kind":2,"At":1030,"Frame":"f2","Node":"child","Parent":"f1"}"""),
                Record("""{"NativeStructure":1,"Kind":7,"At":1040,"Frame":"f2","Node":"child","Parent":"f1","Code":"VF-READ-001","Message":"No variable named 'missing' is visible.","Severity":"Warning","Details":{"variable":"missing"}}"""),
                Record("""{"NativeStructure":1,"Kind":3,"At":1050,"Frame":"f2","Node":"child","Parent":"f1"}"""),
                Record("""{"NativeStructure":1,"Kind":1,"At":1060,"Frame":"f3"}"""),
                Record("""{"NativeStructure":1,"Kind":4,"At":1070,"Frame":"f3","Node":"other","Parent":"f1"}"""),
                Record("""{"NativeStructure":1,"Kind":3,"At":1080,"Frame":"f1","Node":"root"}""")
            ]
        };
        var reads = new Reads(Run("run-1", ActorStatus.Finished, "orders@1", "orders", 1_000, 1_100)) { Journal = journal };
        using var shell = Shell(reads, HostTenant);
        using var scope = shell.CreateScope();
        var point = scope.ServiceProvider.GetRequiredService<IActivityExecutionInspectionService>();

        var child = (await point.GetAsync(new("run-1", "f2"), CancellationToken.None))!;
        Assert.Equal(["VF-NULL-001|Information|step|", "VF-READ-001|Warning|step|variable=missing"], child.Warnings!.Select(warning =>
            $"{warning.Code}|{warning.Severity}|{warning.Source}|{string.Join(';', warning.Details.Select(pair => pair.Key + '=' + pair.Value))}"));
        Assert.All(child.Warnings!, warning => Assert.Equal(("child", "f2"), (warning.ExecutableNodeId, warning.ActivityExecutionId)));
        Assert.Null((await point.GetAsync(new("run-1", "f1"), CancellationToken.None))!.Warnings);

        var refused = (await point.GetAsync(new("run-1", "f3"), CancellationToken.None))!;
        Assert.Equal("Faulted", refused.Status);
        Assert.Null(refused.StartedAt);
        Assert.Equal(1_060L, refused.ScheduledAt.ToUnixTimeMilliseconds());

        var browse = scope.ServiceProvider.GetRequiredService<IActivityExecutionBrowseSource>();
        var page = (await (await browse.FindWorkflowAsync("run-1", CancellationToken.None))!.BrowseAsync(new("run-1", 10), null, CancellationToken.None))!.Page;
        Assert.Equal(["f1", "f2", "f3"], page.Items.Select(item => item.Execution.ActivityExecutionId));
    }

    [Fact]
    public async Task Browse_discards_a_journal_when_its_actor_is_retired_between_pages()
    {
        var retired = false;
        var reads = new Reads
        {
            PointResult = _ => retired ? null : Views[0],
            Journal = new Dictionary<string, JournalEntry[]> { ["run-1"] = [new(1, "\"t:1000\""), new(1, "\"b:f1:root:\"")] },
            ReadTail = () => retired = true
        };
        using var shell = Shell(reads, HostTenant);
        using var request = shell.CreateScope();
        var browse = request.ServiceProvider.GetRequiredService<IActivityExecutionBrowseSource>();
        var run = (await browse.FindWorkflowAsync("run-1", CancellationToken.None))!;
        Assert.Null(await run.BrowseAsync(new("run-1", 10), null, CancellationToken.None));
        Assert.Equal(2, reads.Gets.Count);
    }

    [Fact]
    public async Task A_retained_operator_cancellation_closes_only_the_running_frames_in_its_snapshot()
    {
        var journal = new Dictionary<string, JournalEntry[]>
        {
            ["run-1"] = [
                new(1, "\"t:1000\""), new(1, "\"b:f1:root:\""), new(1, "\"b:f2:completed:f1\""), new(1, "\"c:f2:completed\""),
                new(2, """{"Outcome":"parked"}""")]
        };
        var view = Run("run-1", ActorStatus.Faulted, "orders@1", "orders", 1_000);
        var reads = new Reads { PointResult = _ => view, Journal = journal };
        using var shell = Shell(reads, HostTenant);
        using var scope = shell.CreateScope();
        var browse = scope.ServiceProvider.GetRequiredService<IActivityExecutionBrowseSource>();
        var first = (await browse.FindWorkflowAsync("run-1", CancellationToken.None))!;
        var before = (await first.BrowseAsync(new("run-1", 1, offset: 0), null, CancellationToken.None))!;
        Assert.Equal(2, before.JournalHeadRevision);
        Assert.Equal(ActivityExecutionStatus.Running, Assert.Single(before.Page.Items).Execution.Status);

        journal["run-1"] = [.. journal["run-1"], new(3, """{"Outcome":"protected","Disposition":"terminated","Operation":"fixture","Cleared":1}""")];
        view = view with { Header = view.Header with { Status = ActorStatus.Cancelled, EndedAt = 1_300 } };
        reads.Cancellation = new JournalCancellation(3, 1_300);
        var retained = (await browse.FindWorkflowAsync("run-1", CancellationToken.None))!;
        var previous = (await retained.BrowseAsync(new("run-1", 1, offset: 0), before.JournalHeadRevision, CancellationToken.None))!;
        Assert.Equal(ActivityExecutionStatus.Running, Assert.Single(previous.Page.Items).Execution.Status);
        var current = (await retained.BrowseAsync(new("run-1", 10), null, CancellationToken.None))!;
        Assert.Equal(3, current.JournalHeadRevision);
        Assert.Collection(current.Page.Items, root =>
        {
            Assert.Equal(ActivityExecutionStatus.Cancelled, root.Execution.Status);
            Assert.Equal(1_300L, root.Execution.CompletedAt!.Value.ToUnixTimeMilliseconds());
        }, child =>
        {
            Assert.Equal(ActivityExecutionStatus.Completed, child.Execution.Status);
            Assert.Equal(1_000L, child.Execution.CompletedAt!.Value.ToUnixTimeMilliseconds());
        });
    }

    [Fact]
    public async Task The_list_shows_the_engines_runs_with_their_status_times_and_workflow()
    {
        using var shell = Shell(new Reads(Views), HostTenant);

        var page = await ListAsync(shell, new ListWorkflowInstances(null, null, null, 25));

        Assert.Equal(["run-5", "run-4", "run-3", "run-2", "run-1"], page.Items.Select(item => item.WorkflowExecutionId));
        var byId = page.Items.ToDictionary(item => item.WorkflowExecutionId);
        Assert.Equal(("Completed", "orders", "orders@1"), (byId["run-1"].Status, byId["run-1"].DefinitionId, byId["run-1"].ArtifactId));
        Assert.Equal(DateTimeOffset.FromUnixTimeMilliseconds(1_000), byId["run-1"].CreatedAt);
        Assert.Equal(DateTimeOffset.FromUnixTimeMilliseconds(1_500), byId["run-1"].CompletedAt);
        Assert.Equal("Running", byId["run-2"].Status);
        Assert.Null(byId["run-2"].CompletedAt);
        Assert.Equal("Suspended", byId["run-3"].Status);
        Assert.Equal(("Faulted", "native.burst.limit"), (byId["run-4"].Status, byId["run-4"].SubStatus));
        Assert.Equal("Cancelled", byId["run-5"].Status);
        Assert.Equal(5, page.Count);
    }

    [Fact]
    public async Task The_list_reads_no_more_runs_than_the_page_needs()
    {
        var reads = new Reads(Views);
        using var shell = Shell(reads, HostTenant);

        // The store's pages hold two runs here, so a third run takes a second page and leaves its neighbour for the next request.
        var first = await ListAsync(shell, new ListWorkflowInstances(null, null, null, 3));
        Assert.Equal(["run-5", "run-4", "run-3"], first.Items.Select(item => item.WorkflowExecutionId));
        Assert.True(first.HasNext);
        Assert.Equal(2, reads.Queries.Count);

        var rest = await ListAsync(shell, new ListWorkflowInstances(null, null, null, 3, first.NextCursor));
        Assert.Equal(["run-2", "run-1"], rest.Items.Select(item => item.WorkflowExecutionId));
        Assert.Equal((false, null), (rest.HasNext, rest.NextCursor));
        Assert.All(reads.Queries, query => Assert.Equal(ActorListOrder.NewestFirst, query.Order));
    }

    [Fact]
    public async Task A_filter_that_only_the_host_can_test_stops_after_a_bounded_read_and_continues_from_there()
    {
        var views = Enumerable.Range(1, 60).Select(id => Run($"run-{id:00}", ActorStatus.Finished, id == 1 ? "orders@1" : "orders@2", "orders", id * 1_000, id * 1_000 + 500));
        var reads = new Reads([.. views]);
        using var shell = Shell(reads, HostTenant);
        var request = new ListWorkflowInstances(null, null, null, 25, ArtifactId: "orders@1");

        var first = await ListAsync(shell, request);
        Assert.Empty(first.Items);
        Assert.True(first.HasNext);
        Assert.Equal(20, reads.Queries.Count);

        var second = await ListAsync(shell, request with { Cursor = first.NextCursor });
        Assert.Equal(["run-01"], second.Items.Select(item => item.WorkflowExecutionId));
        Assert.False(second.HasNext);
    }

    [Fact]
    public async Task The_array_route_reads_to_the_end_because_it_returns_no_cursor()
    {
        var views = Enumerable.Range(1, 60).Select(id => Run($"run-{id:00}", ActorStatus.Finished, id == 1 ? "orders@1" : "orders@2", "orders", id * 1_000, id * 1_000 + 500));
        using var shell = Shell(new Reads([.. views]), HostTenant);

        var runs = await ListAsync(shell, new ListWorkflowInstances(null, null, null, 25, ArtifactId: "orders@1").ForLegacyArray());

        Assert.Equal(["run-01"], runs.Items.Select(item => item.WorkflowExecutionId));
    }

    [Fact]
    public async Task A_cursor_continues_only_the_list_it_came_from()
    {
        using var shell = Shell(new Reads(Views), HostTenant);
        var request = new ListWorkflowInstances("Suspended", null, null, 1);
        var first = await ListAsync(shell, request);
        Assert.NotNull(first.NextCursor);

        // The page size may change between requests. The filters may not, also those the store does not know.
        await ListAsync(shell, request with { Take = 5, Cursor = first.NextCursor });
        ListWorkflowInstances[] others =
        [
            request with { Status = "Running" }, request with { ArtifactId = "invoices@2" }, request with { RunKind = "PublishedRun" },
            request with { NeedsAttention = true }
        ];
        foreach (var other in others)
            await Assert.ThrowsAsync<ArgumentException>(() => ListAsync(shell, other with { Cursor = first.NextCursor }));
        var filters = first.NextCursor[..(first.NextCursor.IndexOf('.') + 1)];
        foreach (var cursor in new[] { "2", filters, filters + "soon~2", filters + "5000~2~2" })
            await Assert.ThrowsAsync<ArgumentException>(() => ListAsync(shell, request with { Cursor = cursor }));
    }

    [Fact]
    public async Task Runs_the_caller_may_not_inspect_take_no_place_on_the_page()
    {
        using var shell = Shell(new Reads(Views), HostTenant, new HidesRuns("run-5", "run-3"));

        var first = await ListAsync(shell, new ListWorkflowInstances(null, null, null, 2));
        Assert.Equal(["run-4", "run-2"], first.Items.Select(item => item.WorkflowExecutionId));

        var second = await ListAsync(shell, new ListWorkflowInstances(null, null, null, 2, first.NextCursor));
        Assert.Equal(["run-1"], second.Items.Select(item => item.WorkflowExecutionId));
        Assert.False(second.HasNext);
    }

    private static ListWorkflowInstances Attention(int take) => new(null, null, null, take, NeedsAttention: true);

    private static ActorView AwaitingRetry(string id, long startedAt)
    {
        var view = Run(id, ActorStatus.Running, "orders@1", "orders", startedAt);
        return view with { Header = view.Header with { Labels = new Dictionary<string, string>(view.Header.Labels) { [Native.NativeLabels.AwaitsRetry] = Native.NativeLabels.Yes } } };
    }

    [Fact]
    public async Task The_runs_that_need_attention_are_the_faulted_ones_and_those_that_wait_for_a_retry_newest_first()
    {
        var reads = new Reads(Run("faulted-1", ActorStatus.Faulted, "orders@1", "orders", 500, 1_000), AwaitingRetry("waiting-2", 2_000),
            Run("faulted-3", ActorStatus.Faulted, "invoices@2", "invoices", 500, 3_000), Run("faulted-4", ActorStatus.Faulted, "orders@1", "orders", 500, 4_000),
            AwaitingRetry("waiting-5", 5_000), Run("running", ActorStatus.Running, "orders@1", "orders", 6_000), Run("completed", ActorStatus.Finished, "orders@1", "orders", 500, 7_000));
        using var shell = Shell(reads, HostTenant);

        var all = await ListAsync(shell, Attention(25));
        Assert.Equal(["waiting-5", "faulted-4", "faulted-3", "waiting-2", "faulted-1"], all.Items.Select(item => item.WorkflowExecutionId));
        Assert.All(all.Items, item => Assert.True(item.NeedsAttention));
        // The store finds a label only quickly among the runs that have not ended.
        Assert.All(reads.Queries, query => Assert.True(query.Status == ActorStatus.Faulted || query is { Status: ActorStatus.Running, Labels.Count: 1 }));

        var paged = new List<string>();
        for (var request = Attention(2); ;)
        {
            var page = await ListAsync(shell, request);
            Assert.True(page.Items.Count <= 2);
            paged.AddRange(page.Items.Select(item => item.WorkflowExecutionId));
            if (page.NextCursor is null) break;
            request = request with { Cursor = page.NextCursor };
        }
        Assert.Equal(all.Items.Select(item => item.WorkflowExecutionId), paged);
    }

    [Fact]
    public async Task A_run_that_faults_after_the_first_page_does_not_come_back_on_the_next()
    {
        ActorView[] views = [AwaitingRetry("waiting-5", 5_000), AwaitingRetry("waiting-4", 4_000), Run("faulted-1", ActorStatus.Faulted, "orders@1", "orders", 500, 1_000)];
        using var shell = Shell(new Reads(views), HostTenant);
        var first = await ListAsync(shell, Attention(2));
        Assert.Equal(["waiting-5", "waiting-4"], first.Items.Select(item => item.WorkflowExecutionId));

        views[0] = Run("waiting-5", ActorStatus.Faulted, "orders@1", "orders", 5_000, 6_000);
        var second = await ListAsync(shell, Attention(2) with { Cursor = first.NextCursor });

        Assert.Equal(["faulted-1"], second.Items.Select(item => item.WorkflowExecutionId));
    }

    [Fact]
    public async Task The_two_lists_of_runs_that_need_attention_share_one_bound_on_the_reads()
    {
        ActorView[] views = [.. Enumerable.Range(1, 60).SelectMany(id => new[]
        {
            Run($"faulted-{id:00}", ActorStatus.Faulted, "orders@2", "orders", 500, id * 1_000), AwaitingRetry($"waiting-{id:00}", id * 1_000 + 500)
        })];
        var reads = new Reads(views);
        using var shell = Shell(reads, HostTenant, new HidesRuns([.. views.Select(view => view.Header.Ref.Id).Where(id => id != "faulted-01")]));

        var found = new List<string>();
        var request = Attention(25);
        var requests = 0;
        do
        {
            var page = await ListAsync(shell, request);
            found.AddRange(page.Items.Select(item => item.WorkflowExecutionId));
            Assert.True(reads.Queries.Count <= ++requests * 20);
            request = request with { Cursor = page.NextCursor };
        } while (request.Cursor is not null);

        Assert.Equal(["faulted-01"], found);
        Assert.True(requests > 1);
    }

    [Fact]
    public async Task The_filter_for_attention_combines_with_the_other_filters()
    {
        using var shell = Shell(new Reads(Run("faulted", ActorStatus.Faulted, "invoices@2", "invoices", 500, 1_000), AwaitingRetry("waiting", 2_000),
            Run("running", ActorStatus.Running, "orders@1", "orders", 3_000)), HostTenant);

        Assert.Equal(["faulted"], await IdsAsync(Attention(25) with { Status = "Faulted" }));
        Assert.Equal(["waiting"], await IdsAsync(Attention(25) with { Status = "Running" }));
        Assert.Empty(await IdsAsync(Attention(25) with { Status = "Completed" }));
        Assert.Equal(["waiting"], await IdsAsync(Attention(25) with { DefinitionId = "orders" }));
        Assert.Equal(["waiting"], await IdsAsync(Attention(25) with { WorkflowExecutionId = "waiting" }));
        Assert.Empty(await IdsAsync(Attention(25) with { WorkflowExecutionId = "running" }));

        async Task<string[]> IdsAsync(ListWorkflowInstances request) =>
            [.. (await ListAsync(shell, request)).Items.Select(item => item.WorkflowExecutionId)];
    }

    private sealed class HidesRuns(params string[] hidden) : IActivityInspectionContextAsync
    {
        public string TenantScope => Tenant;
        public string AuditSubject => "";
        public string RequestCorrelationId => "";
        public ValueTask<string> GetAuthorizationProfileAsync(CancellationToken cancellationToken) => new("hides-runs");
        public ValueTask<bool> CanInspectStructureAsync(WorkflowExecutionState state, CancellationToken cancellationToken) =>
            new(!hidden.Contains(state.WorkflowExecutionId));
        public ValueTask<bool> CanInspectSensitiveValuesAsync(WorkflowExecutionState state, CancellationToken cancellationToken) => new(true);
        public ValueTask<bool> CanResolveSensitiveValuePayloadsAsync(WorkflowExecutionState state, CancellationToken cancellationToken) => new(true);
    }

    [Fact]
    public async Task Definition_status_and_dates_filter_and_the_cursor_pages_as_the_runtime_list_does()
    {
        var reads = new Reads(Views);
        using var shell = Shell(reads, HostTenant);

        var orders = await ListAsync(shell, new ListWorkflowInstances(null, "orders", null, 25));
        // The definition filter reaches the foundation's read.
        Assert.Equal("orders", reads.Queries[^1].Labels!["definition"]);
        Assert.Equal(["run-3", "run-2", "run-1"], orders.Items.Select(item => item.WorkflowExecutionId));

        var completed = await ListAsync(shell, new ListWorkflowInstances("Completed", null, null, 25));
        Assert.Equal(["run-1"], completed.Items.Select(item => item.WorkflowExecutionId));

        var window = await ListAsync(shell, new ListWorkflowInstances(null, null, null, 25,
            From: DateTimeOffset.FromUnixTimeMilliseconds(2_000), To: DateTimeOffset.FromUnixTimeMilliseconds(4_000)));
        // Both ends are inclusive, on the run's end or, while it runs, its start.
        Assert.Equal(["run-3", "run-2"], window.Items.Select(item => item.WorkflowExecutionId));

        var first = await ListAsync(shell, new ListWorkflowInstances(null, null, null, 2));
        Assert.True(first.HasNext);
        var second = await ListAsync(shell, new ListWorkflowInstances(null, null, null, 2, first.NextCursor));
        Assert.Equal(["run-5", "run-4", "run-3", "run-2"], first.Items.Concat(second.Items).Select(item => item.WorkflowExecutionId));

        var unknown = await ListAsync(shell, new ListWorkflowInstances("NotAStatus", null, null, 25));
        Assert.Empty(unknown.Items);

        // The rest of what Studio sends: an artifact, an execution id, and a run kind (every engine run is a published run).
        Assert.Equal(["run-5", "run-4"], (await ListAsync(shell, new ListWorkflowInstances(null, null, null, 25, ArtifactId: "invoices@2")))
            .Items.Select(item => item.WorkflowExecutionId));
        Assert.Equal(["run-2"], (await ListAsync(shell, new ListWorkflowInstances(null, null, null, 25, WorkflowExecutionId: "run-2")))
            .Items.Select(item => item.WorkflowExecutionId));
        Assert.Equal(5, (await ListAsync(shell, new ListWorkflowInstances(null, null, null, 25, RunKind: "PublishedRun"))).Items.Count);
        Assert.Empty((await ListAsync(shell, new ListWorkflowInstances(null, null, null, 25, RunKind: "TestRun"))).Items);
        await Assert.ThrowsAsync<ArgumentException>(() => ListAsync(shell, new ListWorkflowInstances(null, null, null, 25, RunKind: "Nonsense")));
    }

    [Fact]
    public async Task A_caller_of_another_tenant_or_across_tenants_sees_no_engine_run()
    {
        using var other = Shell(new Reads(Views), PersistenceAccessContext.Scoped(new PersistenceScope("acme")));
        using var across = Shell(new Reads(Views), PersistenceAccessContext.PrivilegedAcrossScopes(new PersistenceAccessPurpose("engine-run-list-test")));

        Assert.Empty((await ListAsync(other, new ListWorkflowInstances(null, null, null, 25))).Items);
        Assert.Empty((await ListAsync(across, new ListWorkflowInstances(null, null, null, 25))).Items);
    }

    [Fact]
    public async Task A_published_artifact_pins_its_executable_identity()
    {
        var reads = new Reads(Run("run-9", ActorStatus.Finished, "orders@1", "orders", 9_000, 9_100));
        using var shell = Shell(reads, HostTenant);
        var executables = (InMemoryWorkflowExecutableStore)shell.GetRequiredService<IWorkflowExecutableStore>();
        var executable = Compiled.ExecutableOf("orders@1", "orders", Compiled.Sequence("root", Compiled.WriteLine("w", Compiled.Literal("text", "hi"))));
        await executables.SaveAsync(executable);

        var item = Assert.Single((await ListAsync(shell, new ListWorkflowInstances(null, null, null, 25))).Items);

        Assert.Equal((executable.Identity.DefinitionVersionId, executable.Identity.ArtifactVersion, executable.Identity.ArtifactHash),
            (item.DefinitionVersionId, item.ArtifactVersion, item.ArtifactHash));
    }

    [Fact]
    public async Task A_run_without_a_kept_start_has_a_stable_unknown_start_and_an_unheld_artifact_no_version()
    {
        using var shell = Shell(new Reads(Run("run-old", ActorStatus.Running, "gone@3", "gone", startedAt: null)), HostTenant);

        var first = Assert.Single((await ListAsync(shell, new ListWorkflowInstances(null, null, null, 25))).Items);
        var again = Assert.Single((await ListAsync(shell, new ListWorkflowInstances(null, null, null, 25))).Items);

        Assert.Equal((DateTimeOffset.UnixEpoch, (DateTimeOffset?)null), (first.CreatedAt, first.StartedAt));
        Assert.Equal(first.CreatedAt, again.CreatedAt);
        Assert.Equal(("gone@3", "gone", "", "", ""), (first.ArtifactId, first.DefinitionId, first.DefinitionVersionId, first.ArtifactVersion, first.ArtifactHash));
    }

    [Fact]
    public async Task A_run_parked_before_its_first_turn_was_stored_dates_from_the_park()
    {
        var parked = Run("run-parked", ActorStatus.Faulted, "large@1", "large", startedAt: null) with { Park = new(5_000, null) };
        using var shell = Shell(new Reads(parked), HostTenant);

        var item = Assert.Single((await ListAsync(shell, new ListWorkflowInstances(null, null, null, 25))).Items);

        Assert.Equal((DateTimeOffset.FromUnixTimeMilliseconds(5_000), (DateTimeOffset?)null), (item.CreatedAt, item.StartedAt));
    }

    [Fact]
    public void The_feature_needs_the_hosts_engine_runs() =>
        Assert.Throws<InvalidOperationException>(() => new WorkflowsRuntimeApiFeature().PostConfigureServices(new ServiceCollection()));

    private sealed class InspectionAccess(bool structure, bool values) : IActivityInspectionContextAsync
    {
        public List<string> StructureChecks { get; } = [];
        public List<string> ValueChecks { get; } = [];
        public string TenantScope => Tenant;
        public string AuditSubject => "reader";
        public string RequestCorrelationId => "request";
        public ValueTask<string> GetAuthorizationProfileAsync(CancellationToken cancellationToken = default) => ValueTask.FromResult("test");

        public ValueTask<bool> CanInspectStructureAsync(WorkflowExecutionState workflowExecution, CancellationToken cancellationToken = default)
        {
            StructureChecks.Add(workflowExecution.WorkflowExecutionId);
            return ValueTask.FromResult(structure);
        }

        public ValueTask<bool> CanInspectSensitiveValuesAsync(WorkflowExecutionState workflowExecution, CancellationToken cancellationToken = default)
        {
            ValueChecks.Add(workflowExecution.WorkflowExecutionId);
            return ValueTask.FromResult(values);
        }

        public ValueTask<bool> CanResolveSensitiveValuePayloadsAsync(WorkflowExecutionState workflowExecution, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(values);
    }

}
