using Elsa.Actors.Core;
using Elsa.Actors.Counter;
using Elsa.Workflows.Engine.Actors;
using Elsa.Workflows.Engine.Contracts;
using Elsa.Workflows.Engine.Model.WorkflowActors;
using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore;
using Elsa.Workflows.Engine.Persistence.Sqlite;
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
        var folder = Directory.CreateTempSubdirectory("actor-registration-");
        try
        {
            var provider = new SqliteEngineStoreProvider(Path.Join(folder.FullName, "engine.db"),
                (connection, token) => EngineMigrations.ApplyAsync("Sqlite", connection, new(), cancellationToken: token));
            var counter = new CounterActor();
            var workflow = new WorkflowActor([]);
            var tenant = EmbeddedTenant.Bind("default");
            var store = provider.Create(new("owner", counter.Type, workflow.Type, null, 1000));
            await store.InstallAsync(Protect, CancellationToken.None);
            var settings = new EngineOwnerSettings(counter, null, (_, _) => throw new InvalidOperationException(),
                new(tenant, counter.Type, (_, _) => false, Protect), Fail, NullLoggerFactory.Instance,
                new(new NoJobs(), [tenant], [Durable.JobPool.Default], [], 2, 1, _ => { }));
            Assert.Throws<ArgumentException>(() => store.CreateOwner(settings with { Actor = workflow }));
            Assert.Throws<ArgumentException>(() => store.CreateOwner(settings with
            {
                InlineStarts = new(tenant, workflow.Type, (_, _) => false, Protect)
            }));
            Assert.Throws<ArgumentException>(() => store.CreateOwner(settings with { Schedule = new ScheduleActor() }));
            Assert.Throws<NotSupportedException>(() => store.CreateOwner(settings with { Schedule = workflow }));
            await using var owner = store.CreateOwner(settings);
        }
        finally { folder.Delete(recursive: true); }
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
