using System.Reflection;
using Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Contract = Elsa.Actors.Core;

namespace Elsa.Workflows.Engine.Model.Checks;

/// <summary>Starts a second job while the first is live, and checks what the store then holds for both.</summary>
internal static class RootJobWriterChecks
{
    private const string Tenant = "job-writer";
    private const string First = "A";
    private const string Second = "B";
    private const string AdmitSecond = "admit-b";

    internal static async Task<int> RunAsync(bool server)
    {
        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(75));
        var token = budget.Token;
        var directory = Directory.CreateTempSubdirectory("root-job-writer-");
        try
        {
            var options = new DbContextOptionsBuilder<EngineDb>();
            if (server)
                options.UseServer(ServerDatabase.Connection);
            else
                options.UseSqlite(new SqliteConnectionStringBuilder
                {
                    DataSource = Path.Combine(directory.FullName, "jobs.db")
                }.ConnectionString);
            EngineDb Open() => new EngineDb(options.Options, new(JobStarter.ActorType));
            await ProductStore.PrepareAsync(Open, token);

            var store = new ComposedStore(Open);
            var admission = new RootAdmission(Open, TimeSpan.Zero);
            var spec = new StartSpec(JobStarter.ActorType, "root");
            var reference = (await admission.AdmitAsync(Tenant, "root", spec, cancellationToken: token)).Reference;

            await store.PrepareOwnerAsync(token);
            var actor = new JobStarter();
            var scope = store.BindWorkerNode();
            await using var worker = new OwnerDriver("owner", 0, store.WorkerStore, ProductStore.Adapter(store, scope, actor),
                new DriverOptions { Lease = TimeSpan.FromMinutes(1), PassTurnBudget = 1 });
            Check(await new OwnerHost([worker]).ActivateAsync(0, token) == worker, "the worker owns the partition");

            var initial = await JobsAsync(1);
            Check(initial is [{ Key: First, Generation: 1 }], "a job withdrawn before the first commit leaves a gap and no rows");
            Check(await admission.AdmitDirectAsync(Tenant, reference, AdmitSecond, AdmitSecond, cancellationToken: token) == true,
                "the running actor takes the command that starts the second job");
            var both = await JobsAsync(2);
            Check(both is [var first, { Key: Second, Generation: 2 }] && first == initial[0],
                "the second job takes the next generation and leaves the first job's rows as they were");
            return 0;

            async Task<Job[]> JobsAsync(long revision)
            {
                while (true)
                {
                    if (await store.ReadFirstRootAsync(Tenant, reference, token) is { } image && image.Revision == revision)
                    {
                        await using var db = Open();
                        var rows = await db.Messages.AsNoTracking().Where(row => row.Target == image.Actor.Id && !row.Done &&
                            row.InboxScope == StoreProbe.RootTimedJobScope).ToArrayAsync(token);
                        var jobs = StateFamilyFixture.ReadJobs(image.Jobs);
                        Check(rows.Length == jobs.Length * 2, $"each of the {jobs.Length} live jobs has one ticket and one deadline");
                        return [.. jobs.OrderBy(job => job.Generation).Select(job =>
                        {
                            var ticket = rows.Single(row => row.Kind == Kinds.Job && row.JobGeneration == job.Generation);
                            var deadline = rows.Single(row => row.Kind == ParkedOperatorRows.JobDeadline && row.JobGeneration == job.Generation);
                            Check(JobWitness.ReadTicket(ticket.Payload!) is var payload && payload.Key == job.Key && payload.Deadline == deadline.Due,
                                $"the ticket and deadline of job {job.Key} agree");
                            return new Job(job.Key, job.Generation, ticket.Id, ticket.Seq, deadline.Id, deadline.Due);
                        })];
                    }
                    await worker.WokenAsync(null, token);
                    await worker.RunAsync(token);
                    if (!worker.Owns) throw new InvalidOperationException("The worker lost its partition.");
                }
            }
        }
        finally { directory.Delete(recursive: true); }
    }

    private sealed record Job(string Key, long Generation, string Ticket, long Sequence, string Timer, long Deadline);

    private sealed class JobStarter : Contract.IActorType
    {
        internal const string ActorType = "job-starter";
        public string Type => ActorType;
        public bool Withholds(Contract.ActorHeader header) => false;
        public Contract.RestorePlan RestoreWaits(Contract.ActorHeader header, string state) => new([], [], []);
        public long TerminalGrowth(Contract.ActorHeader header, string state) => 0;
        public bool ProtectsDeletion(Contract.ActorHeader header, string state, long now) => false;
        public ValueTask<object?> ExecuteJobAsync(Contract.IJob job, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("No job worker runs in this check.");

        public ValueTask TurnAsync(Contract.IActorTurn turn, CancellationToken cancellationToken)
        {
            foreach (var input in turn.Inbox)
                if (input.Kind == Contract.Kinds.Start)
                {
                    turn.StartJob("withdrawn", timeout: TimeSpan.FromSeconds(45));
                    turn.StartJob(First, timeout: TimeSpan.FromSeconds(50));
                    turn.CancelJob("withdrawn");
                }
                else if (input.Kind == AdmitSecond) turn.StartJob(Second, timeout: TimeSpan.FromSeconds(55));
            turn.State = "[]";
            return ValueTask.CompletedTask;
        }
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
        Console.WriteLine("ok " + message);
    }
}
