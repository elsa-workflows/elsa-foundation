using System.Reflection;
using Kernel.Durable;
using Kernel.EntityFramework;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Contract = Kernel.Foundation.Contracts;

namespace Kernel.Native.Run;

/// <summary>Starts a second job while the first is live, and checks that the writer refuses a commit whose tickets do not follow the
/// stored ones.</summary>
internal static class RootJobWriterChecks
{
    private const string Tenant = "job-writer";
    private const string First = "A";
    private const string Second = "B";
    private const string AdmitSecond = "admit-b";

    internal static async Task<int> RunAsync(bool postgres, bool fenceInBatch)
    {
        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(75));
        var token = budget.Token;
        var directory = Directory.CreateTempSubdirectory("root-job-writer-");
        try
        {
            var options = new DbContextOptionsBuilder<KernelDb>();
            if (postgres)
                options.UseNpgsql(Environment.GetEnvironmentVariable("KERNEL_PREVIEW_POSTGRES")
                    ?? throw new InvalidOperationException("Use an empty PostgreSQL database."));
            else
                options.UseSqlite(new SqliteConnectionStringBuilder
                {
                    DataSource = Path.Combine(directory.FullName, "jobs.db"), ForeignKeys = true
                }.ConnectionString);
            KernelDb Open() => KernelDb.ForRoots(options.Options, new(JobStarter.ActorType, false));
            await ProductStore.PrepareAsync(Open, token);

            var store = new EfStore(Open, postgres, fenceInBatch) { CommitSql = CommitSql.Owned };
            var postgresAdmission = new PostgresRootAdmission(Open, TimeSpan.Zero);
            var sqliteAdmission = new SqliteRootAdmission(Open, TimeSpan.Zero);
            var spec = new StartSpec(JobStarter.ActorType, "root");
            var reference = postgres
                ? (await postgresAdmission.AdmitAsync(Tenant, "root", spec, cancellationToken: token)).Reference
                : (await sqliteAdmission.StartAsync(Tenant, "root", spec, null, null, token)).Actor!.Value.Id;

            IReadOnlyList<Message>? firstStart = null;
            var refusals = 0;
            var transport = DispatchProxy.Create<IKernelStore, PostgresRootParkOpeningChecks.ObservedCommit>();
            var observed = (PostgresRootParkOpeningChecks.ObservedCommit)(object)transport;
            observed.Store = store;
            observed.Write = async (batch, ct) =>
            {
                foreach (var turn in batch.Turns.Where(turn => turn.Sent.Any(message => message.Kind == Kinds.Job)))
                    if (firstStart is null) firstStart = turn.Sent;
                    else await RefuseChangedStartsAsync(batch, turn, firstStart, ct);
                return await store.CommitAsync(batch, ct);
            };

            await store.PrepareOwnerAsync(token);
            var actor = new JobStarter();
            var scope = postgres ? store.BindWorkerNode(actor.Withholds) : store.BindSqliteWorkerNode(actor.Withholds);
            await using var worker = new Worker("owner", 0, transport, ProductStore.Adapter(store, scope, actor),
                new WorkerOptions { Lease = TimeSpan.FromMinutes(1), PassTurnBudget = 1 });
            Check(await new DurableHost([worker]).ActivateAsync(0, token) == worker, "the worker owns the partition");

            var initial = await JobsAsync(1);
            Check(initial is [{ Key: First, Generation: 1 }], "a job withdrawn before the first commit leaves a gap and no rows");
            Check(postgres
                ? await postgresAdmission.AdmitDirectAsync(Tenant, reference, AdmitSecond, AdmitSecond, cancellationToken: token) == true
                : (await sqliteAdmission.SendAsync(Tenant, new(reference), AdmitSecond, AdmitSecond, null, null, null, token))
                    .Outcome == Contract.AdmissionOutcome.Accepted, "the running actor takes the command that starts the second job");
            var both = await JobsAsync(2);
            Check(both is [var first, { Key: Second, Generation: 2 }] && first == initial[0],
                "the second job takes the next generation and leaves the first job's rows as they were");
            Check(refusals == 6, "the writer refused every changed start");
            return 0;

            async Task<Job[]> JobsAsync(long revision)
            {
                while (true)
                {
                    if (await store.ReadFirstRootAsync(Tenant, reference, token) is { } image && image.Revision == revision)
                    {
                        await using var db = Open();
                        var rows = await db.Messages.AsNoTracking().Where(row => row.Target == image.Actor.Id && !row.Done &&
                            row.InboxScope == EfStore.RootTimedJobScope).ToArrayAsync(token);
                        var jobs = JobRegistry.Read(image.Jobs);
                        Check(rows.Length == jobs.Count * 2, $"each of the {jobs.Count} live jobs has one ticket and one deadline");
                        return [.. jobs.OrderBy(job => job.Generation).Select(job =>
                        {
                            var ticket = rows.Single(row => row.Kind == Kinds.Job && row.JobGeneration == job.Generation);
                            var deadline = rows.Single(row => row.Kind == Kinds.JobDeadline && row.JobGeneration == job.Generation);
                            Check(Json.Read<JobTicket>(ticket.Payload!) is var payload && payload.Key == job.Key && payload.Deadline == deadline.Due,
                                $"the ticket and deadline of job {job.Key} agree");
                            return new Job(job.Key, job.Generation, ticket.Id, ticket.Seq, deadline.Id, deadline.Due);
                        })];
                    }
                    await worker.WokenAsync(null, token);
                    await worker.RunAsync(token);
                    if (!worker.Owns) throw new InvalidOperationException("The worker lost its partition.");
                }
            }

            async Task RefuseChangedStartsAsync(CommitBatch batch, TurnCommit start, IReadOnlyList<Message> old, CancellationToken ct)
            {
                if (start.Sent is not [var deadline, var ticket]) throw new InvalidOperationException("The second job sends one ticket and one deadline.");
                var row = start.Row!;
                await RefuseAsync([deadline with { Due = deadline.Due + 1 }, ticket], "a deadline that differs from its ticket");
                await RefuseAsync([deadline, ticket, deadline, ticket], "the same ticket twice");
                await RefuseAsync([.. old, deadline, ticket], "a job generation that is already stored");
                foreach (var next in new long?[] { row.NextJobGeneration - 1, 0, null })
                    await RefuseAsync([deadline, ticket], $"job counter {next?.ToString() ?? "none"} after {row.NextJobGeneration}",
                        row with { NextJobGeneration = next });

                async Task RefuseAsync(Message[] sends, string label, InstanceRow? changedRow = null)
                {
                    var changed = batch with
                    {
                        Turns = [.. batch.Turns.Select(turn => turn == start ? turn with { Sent = sends, Row = changedRow ?? turn.Row } : turn)]
                    };
                    try { Check(!(await store.CommitAsync(changed, ct)).Landed, $"the writer refuses {label}"); }
                    catch (StoreShapeRefusal) { Console.WriteLine($"ok the writer refuses {label}"); }
                    refusals++;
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
