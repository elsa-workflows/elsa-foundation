using Elsa.Actors.Hosting;
using System.Collections.Concurrent;
using System.Diagnostics;
using Elsa.Actors.Core;
using Elsa.Actors.Counter;
using Elsa.Workflows.Engine.Actors;
using Elsa.Workflows.Engine.Core;
using Elsa.Workflows.Engine.Model.WorkflowActors;
using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore;
using Elsa.Workflows.Engine.Persistence.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using Durable = Elsa.Workflows.Engine.Durable;

namespace Elsa.Workflows.Engine.Hosting.Tests;

public sealed class ActorRegistrationTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Embedded_registration_rejects_an_unsupported_declaration_before_starting_the_owner(bool auxiliary)
    {
        var counter = new CounterActor();
        var value = typeof(ActorValueRecord);
        foreach (var types in new Type[][] { [], [typeof(string)], [value, value] })
        {
            var invalid = new Contributor(types);
            IActorType primary = auxiliary ? counter : invalid;
            var store = new SqliteEmbeddedFoundation("unused.db", "owner", primary.Type);
            Assert.Throws<NotSupportedException>(() => store.CreateHostedService(primary, Fail, auxiliaryActor: auxiliary ? invalid : null));
        }
    }

    [Fact]
    public async Task Store_registration_checks_the_actor_keys_and_keeps_workflow_bindings_off_the_schedule_actor()
    {
        var counter = new CounterActor();
        var workflow = new WorkflowActor([]);
        using var fixture = new Fixture();
        var (store, settings) = await fixture.InstallAsync(counter, workflow.Type);
        Assert.Throws<ArgumentException>(() => store.CreateOwner(settings with { Actor = workflow }));
        Assert.Throws<ArgumentException>(() => store.CreateOwner(settings with
        {
            InlineStarts = new(EmbeddedActorTenant.Bind("default"), workflow.Type, (_, _) => false, Protect)
        }));
        Assert.Throws<ArgumentException>(() => store.CreateOwner(settings with { Schedule = new ScheduleActor() }));
        Assert.Throws<NotSupportedException>(() => store.CreateOwner(settings with { Schedule = workflow }));
        await using var owner = store.CreateOwner(settings);
    }

    [Fact]
    public async Task The_schedule_key_is_reserved_for_job_routing_even_when_no_schedule_actor_runs()
    {
        var counter = new CounterActor();
        using var fixture = new Fixture();
        var (store, settings) = await fixture.InstallAsync(counter, counter.Type);
        Assert.Throws<ArgumentException>(() => store.CreateOwner(settings));
        Assert.Equal(0, fixture.Logs.Created);
    }

    [Fact]
    public async Task An_unsupported_primary_is_rejected_before_provider_setup()
    {
        using var fixture = new Fixture();
        var (store, settings) = await fixture.InstallAsync(new Contributor([typeof(string)]), ScheduleActor.ActorType);
        Assert.Throws<NotSupportedException>(() => store.CreateOwner(settings));
        Assert.Equal(0, fixture.Logs.Created);
    }

    [Theory]
    [InlineData("input")]
    [InlineData("output")]
    public async Task Either_contribution_alone_requires_fallback_from_the_restricted_shared_commit(string kind)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        using var fixture = new Fixture();
        var actor = new Contributor([kind == "input" ? typeof(ActorValueRecord) : typeof(WorkflowOutputProjection)]);
        var (store, settings) = await fixture.InstallAsync(actor, ScheduleActor.ActorType);
        var access = await store.OpenAsync(token);
        var tenant = EmbeddedActorTenant.Bind("default");
        var sharedAttempts = 0;
        var inline = new InlineRootRequests(tenant, actor.Type, (_, _) => true, (_, _) => ValueTask.FromResult(true))
        {
            AtomicPrimaryProtection = (_, _, _, _) =>
            {
                Interlocked.Increment(ref sharedAttempts);
                return ValueTask.FromResult(false);
            }
        };
        await using var owner = store.CreateOwner(settings with { InlineStarts = inline });
        await owner.StartAsync(token);

        // A terminal control reaches shared protection. Either contribution must refuse before that callback.
        await ExpectRefusalAsync(new(actor.Type, "control"));
        Assert.Equal(1, sharedAttempts);
        var start = new StartSpec(actor.Type, kind);
        await ExpectRefusalAsync(start);
        Assert.Equal(1, sharedAttempts);

        using var saves = new ValueSaves(fixture.DatabasePath);
        var admitted = await AdmitAsync();
        Assert.Equal(AdmissionOutcome.Accepted, admitted.Outcome);
        var run = Assert.IsType<ActorRef>(admitted.Actor);
        while (await access.Reads.GetAsync(tenant, run, token) is not { Header.Status: ActorStatus.Finished })
            await Task.Delay(20, token);
        var retry = await AdmitAsync();
        Assert.Equal(AdmissionOutcome.Duplicate, retry.Outcome);
        Assert.Equal(run, retry.Actor);
        if (kind == "input")
        {
            var values = Assert.IsAssignableFrom<IActorRecordedValues>(access.Reads);
            var value = Assert.Single(await values.ListRecordedValuesAsync(tenant, run, "step", token));
            Assert.Equal((1L, 1, ActorRecordedValueKind.Input, "count"), (value.Revision, value.Ordinal, value.Kind, value.Key));
            var payload = await values.ReadRecordedValueAsync(tenant, run, "step", 1, 1, "tester", "request", token);
            Assert.Equal("1"u8.ToArray(), payload!.Payload);
        }
        else
        {
            var outputs = Assert.IsAssignableFrom<IActorTerminalOutputReads>(access.Reads);
            var ended = (await access.Reads.GetAsync(tenant, run, token))!.Header.EndedAt!.Value;
            var output = await outputs.ReadTerminalOutputAsync(tenant, run, ended, true, token);
            Assert.Equal("""{"count":1}"""u8.ToArray(), output!.Values);
            Assert.Equal(((EntityState?)EntityState.Added, false), Assert.Single(saves.OutputChanges));
        }
        await owner.StopAsync(token);

        async Task ExpectRefusalAsync(StartSpec spec)
        {
            InlineStartOutcome result;
            while ((result = await inline.StartCommittedAsync(spec.TypeData, spec, new object(), token)).Disposition == InlineStartDisposition.Unavailable)
                await Task.Delay(20, token);
            Assert.Equal(InlineStartDisposition.Refused, result.Disposition);
            Assert.Null(result.RefusalReason);
        }

        ValueTask<Admission> AdmitAsync() =>
            access.Ingress.SendAsync(tenant, new Target.Start(start), kind, Kinds.Start, cancellationToken: token);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Each_turn_saves_its_recorded_value_with_the_actor_row(bool promote)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        using var fixture = new Fixture();
        var actor = new Contributor([typeof(ActorValueRecord), typeof(WorkflowOutputProjection)]);
        var (store, settings) = await fixture.InstallAsync(actor, ScheduleActor.ActorType);
        var access = await store.OpenAsync(token);
        var tenant = EmbeddedActorTenant.Bind("default");
        var inline = new InlineRootRequests(tenant, actor.Type, (_, _) => true, (_, _) => ValueTask.FromResult(true));
        await using var owner = store.CreateOwner(settings with { InlineStarts = inline });
        await owner.StartAsync(token);
        using var saves = new ValueSaves(fixture.DatabasePath);
        var start = new StartSpec(actor.Type, "two-turns", Ephemeral: promote);
        ActorRef run;
        if (promote)
        {
            InlineStartOutcome result;
            while ((result = await inline.StartAsync("start", start, new object(), token)).Disposition == InlineStartDisposition.Unavailable)
                await Task.Delay(20, token);
            Assert.Equal(InlineStartDisposition.Committed, result.Disposition);
            run = Assert.IsType<ActorRef>(result.Actor);
        }
        else
        {
            var admitted = await access.Ingress.SendAsync(tenant, new Target.Start(start), "start", Kinds.Start, cancellationToken: token);
            Assert.Equal(AdmissionOutcome.Accepted, admitted.Outcome);
            run = Assert.IsType<ActorRef>(admitted.Actor);
        }

        var values = Assert.IsAssignableFrom<IActorRecordedValues>(access.Reads);
        while ((await values.ListRecordedValuesAsync(tenant, run, "step", token)).Count == 0)
            await Task.Delay(20, token);
        var followUp = await access.Ingress.SendAsync(tenant, new Target.Ref(run), "next", "finish", cancellationToken: token);
        Assert.Equal(AdmissionOutcome.Accepted, followUp.Outcome);
        while (await access.Reads.GetAsync(tenant, run, token) is not { Header.Status: ActorStatus.Finished })
            await Task.Delay(20, token);
        await owner.StopAsync(token);

        var rows = await values.ListRecordedValuesAsync(tenant, run, "step", token);
        Assert.Equal([(1L, 1), (2L, 1)], rows.Select(row => (row.Revision, row.Ordinal)));
        Assert.Equal([EntityState.Added, EntityState.Modified], saves.ActorChanges);
        Assert.Equal(((EntityState?)EntityState.Modified, true), Assert.Single(saves.OutputChanges));
    }

    // Observe only this fixture's saves. A second SaveChanges inside the same transaction would pass a read-back test.
    private sealed class ValueSaves : IObserver<DiagnosticListener>, IObserver<KeyValuePair<string, object?>>, IDisposable
    {
        private readonly string _fileName;
        private readonly IDisposable _all;
        private readonly List<IDisposable> _listeners = [];
        internal ConcurrentQueue<EntityState?> ActorChanges { get; } = new();
        internal ConcurrentQueue<(EntityState? Actor, bool HasValue)> OutputChanges { get; } = new();

        internal ValueSaves(string path)
        {
            _fileName = Path.GetFileName(path);
            _all = DiagnosticListener.AllListeners.Subscribe(this);
        }

        public void OnNext(DiagnosticListener listener)
        {
            if (listener.Name == "Microsoft.EntityFrameworkCore")
                lock (_listeners) _listeners.Add(listener.Subscribe(this, name => name == CoreEventId.SaveChangesStarting.Name));
        }

        public void OnNext(KeyValuePair<string, object?> entry)
        {
            if (entry.Value is not DbContextEventData { Context: EngineDbContext engine } ||
                Path.GetFileName(engine.Database.GetDbConnection().DataSource) != _fileName) return;
            var rows = engine.ChangeTracker.Entries().ToArray();
            var actor = rows.SingleOrDefault(row => row.Metadata.GetTableName() == "elsa_engine_actor")?.State;
            var hasValue = rows.Any(row => row.State == EntityState.Added && row.Metadata.GetTableName() == "elsa_engine_recorded_value");
            if (hasValue) ActorChanges.Enqueue(actor);
            if (rows.Any(row => row.State == EntityState.Added && row.Metadata.GetTableName() == "elsa_engine_workflow_output"))
                OutputChanges.Enqueue((actor, hasValue));
        }

        public void OnCompleted() { }
        public void OnError(Exception error) { }
        public void Dispose()
        {
            _all.Dispose();
            lock (_listeners)
                foreach (var listener in _listeners) listener.Dispose();
        }
    }

    private sealed class Fixture : IDisposable
    {
        private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("actor-registration-");
        private readonly string _fileName = $"{Guid.NewGuid():N}.db";
        internal string DatabasePath => Path.Join(_folder.FullName, _fileName);
        public CountingLogs Logs { get; } = new();

        public async Task<(IEngineStore Store, EngineOwnerSettings Settings)> InstallAsync(IActorType actor, string schedule)
        {
            var provider = new SqliteEngineStoreProvider(DatabasePath,
                (connection, token) => EngineMigrations.ApplyAsync("Sqlite", connection, new(), cancellationToken: token));
            var tenant = EmbeddedActorTenant.Bind("default");
            var store = provider.Create(new("owner", actor.Type, schedule, null, 1000));
            await store.InstallAsync(Protect, CancellationToken.None);
            return (store, new EngineOwnerSettings(actor, null, (_, _) => throw new InvalidOperationException(),
                new(tenant, actor.Type, (_, _) => false, Protect), Fail, Logs,
                new(new NoJobs(), [tenant], [Elsa.Actors.Durable.JobPool.Default], [], 2, 1, _ => { }, TimeSpan.FromSeconds(10))));
        }

        public void Dispose()
        {
            Logs.Dispose();
            _folder.Delete(recursive: true);
        }
    }

    private sealed class CountingLogs : ILoggerFactory
    {
        public int Created { get; private set; }

        public ILogger CreateLogger(string categoryName)
        {
            Created++;
            return NullLogger.Instance;
        }

        public void AddProvider(ILoggerProvider provider) => throw new InvalidOperationException();
        public void Dispose() { }
    }

    private static ValueTask<bool> Protect(PendingRootStart start, CancellationToken token) => throw new InvalidOperationException();
    private static void Fail(string reason) => throw new InvalidOperationException(reason);

    private sealed class NoJobs : Durable.IJobHandlers
    {
        public ValueTask<Durable.JobHandler?> FindAsync(Durable.WaitingJob job, CancellationToken token) => throw new InvalidOperationException();
        public bool CarriesWorkForItsStarter(string actorType, string typeData) => false;
    }

    private sealed class Contributor(IReadOnlyList<Type> types) : IActorType, IActorContributions
    {
        public string Type => "contributor";
        public IReadOnlyList<Type> ContributionTypes => types;
        public ValueTask TurnAsync(IActorTurn turn, CancellationToken cancellationToken)
        {
            if (turn.Header.TypeData is "input" or "two-turns")
                ((IActorContributionSink)turn).Add(new ActorValueRecord(ActorRecordedValueKind.Input, "count", "step",
                    ActorRecordedValueStatus.Recorded, 1, "1"u8.ToArray(), null));
            if (turn.Header.TypeData == "two-turns" && turn.State is null)
                turn.State = "waiting";
            else
            {
                if (turn.Header.TypeData is "output" or "two-turns")
                    ((IActorContributionSink)turn).Add(new WorkflowOutputProjection("""["count"]""", """{"count":1}"""u8.ToArray()));
                turn.End(ActorStatus.Finished);
            }
            return default;
        }

        public bool Withholds(ActorHeader header) => false;
        public long TerminalGrowth(ActorHeader header, string state) => 0;
        public bool ProtectsDeletion(ActorHeader header, string state, long now) => false;
        public RestorePlan RestoreWaits(ActorHeader header, string state) => throw new InvalidOperationException();
        public ValueTask<object?> ExecuteJobAsync(IJob job, CancellationToken cancellationToken) => throw new InvalidOperationException();
    }
}
