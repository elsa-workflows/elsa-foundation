using Elsa.Actors.Core;
using Elsa.Actors.Counter;
using Elsa.Workflows.Engine.Actors;
using Elsa.Workflows.Engine.Contracts;
using Elsa.Workflows.Engine.Model.WorkflowActors;
using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore;
using Elsa.Workflows.Engine.Persistence.Sqlite;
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
            InlineStarts = new(EmbeddedTenant.Bind("default"), workflow.Type, (_, _) => false, Protect)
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

    private sealed class Fixture : IDisposable
    {
        private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("actor-registration-");
        public CountingLogs Logs { get; } = new();

        public async Task<(IEngineStore Store, EngineOwnerSettings Settings)> InstallAsync(IActorType actor, string schedule)
        {
            var provider = new SqliteEngineStoreProvider(Path.Join(_folder.FullName, "engine.db"),
                (connection, token) => EngineMigrations.ApplyAsync("Sqlite", connection, new(), cancellationToken: token));
            var tenant = EmbeddedTenant.Bind("default");
            var store = provider.Create(new("owner", actor.Type, schedule, null, 1000));
            await store.InstallAsync(Protect, CancellationToken.None);
            return (store, new EngineOwnerSettings(actor, null, (_, _) => throw new InvalidOperationException(),
                new(tenant, actor.Type, (_, _) => false, Protect), Fail, Logs,
                new(new NoJobs(), [tenant], [Durable.JobPool.Default], [], 2, 1, _ => { })));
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
        public ValueTask TurnAsync(IActorTurn turn, CancellationToken cancellationToken) => throw new InvalidOperationException();
        public bool Withholds(ActorHeader header) => false;
        public long TerminalGrowth(ActorHeader header, string state) => 0;
        public bool ProtectsDeletion(ActorHeader header, string state, long now) => false;
        public RestorePlan RestoreWaits(ActorHeader header, string state) => throw new InvalidOperationException();
        public ValueTask<object?> ExecuteJobAsync(IJob job, CancellationToken cancellationToken) => throw new InvalidOperationException();
    }
}
