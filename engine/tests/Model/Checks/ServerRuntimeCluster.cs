using Elsa.Actors.Persistence.EntityFrameworkCore.Commits;
using System.Diagnostics;
using System.Globalization;
using Elsa.Workflows.Engine.Testing;
using Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;
using Elsa.Actors.Nodes;
using Microsoft.EntityFrameworkCore;

namespace Elsa.Workflows.Engine.Model.Checks;

internal static class ServerRuntimeCluster
{
    internal const int DefaultPartitions = 8;
    private const string Definition = "two-stage-cluster-workflow";
    private sealed record OwnershipRow(int Id, string? Owner, long Epoch, bool Died, string Transaction);

    internal static async Task<int> RunAsync(int partitions, bool wake)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        var token = deadline.Token;
        var factory = Database();
        await using (var db = factory())
        {
            if (!await ServerDatabase.IsEmptyAsync(db, token))
            {
                Console.Error.WriteLine("Choose an empty database dedicated to this fixture.");
                return 2;
            }
        }

        var store = StoreFixture.Create(factory);
        var ingress = new ActorStore(store, factory);
        await ProductStore.PrepareAsync(factory, token, partitions);
        var a = CreateMember(factory, partitions, wake);
        await using var first = a.Node;
        await a.StartAsync(token);
        var alone = await WaitForOwners(rows => rows.All(p => p.Owner == first.Node));
        Console.WriteLine($"first PID {Environment.ProcessId} owns {alone.Length} partitions");

        var start = new ProcessStartInfo("dotnet") { UseShellExecute = false, RedirectStandardInput = true };
        start.ArgumentList.Add(typeof(ServerRuntimeCluster).Assembly.Location);
        start.ArgumentList.Add("server-runtime-cluster-member");
        start.ArgumentList.Add(partitions.ToString(CultureInfo.InvariantCulture));
        if (wake) start.ArgumentList.Add("wake");
        using var second = Process.Start(start) ?? throw new InvalidOperationException("Cannot start the second runtime.");
        try
        {
            var b = NodeName(second.Id);
            var joined = await WaitForOwners(rows => rows.Count(p => p.Owner == first.Node) == partitions / 2 &&
                rows.Count(p => p.Owner == b) == partitions / 2 && !a.Releases.IsEmpty);
            foreach (var p in joined)
                Check(!p.Died && (p.Owner == first.Node ? p.Epoch == alone[p.Id].Epoch : p.Epoch == alone[p.Id].Epoch + 1),
                    "the join moves only the surplus partitions through orderly give-up");
            var target = joined.First(p => p.Owner == b);
            var moved = joined.Where(p => p.Owner == b).ToArray();
            Check(a.Releases.ToArray() is [var released] && released.SequenceEqual(moved.Select(p => p.Id)),
                "the first runtime gave up all and only the moved partitions in one set call");
            Check(moved.Select(p => p.Transaction).Distinct(StringComparer.Ordinal).Count() == 1,
                "one transaction took the successor's entire set");
            Console.WriteLine($"second PID {second.Id} joined: {partitions / 2} partitions each, one set give-up and one take transaction; target {target.Id} at epoch {target.Epoch}");
            if (wake)
            {
                await using var db = factory();
                while (await db.Database.SqlQuery<int>($"""
                    SELECT COUNT(*)::int AS "Value" FROM pg_stat_activity
                    WHERE datname = current_database() AND application_name = 'elsa-engine-wake-listener'
                      AND state = 'idle' AND query = 'LISTEN elsa_engine_wake'
                    """).SingleAsync(token) != 2)
                    await Task.Delay(50, token);
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    SELECT pg_notify('elsa_engine_wake', 'invalid'), pg_notify('elsa_engine_wake', '-1'),
                           pg_notify('elsa_engine_wake', {partitions.ToString(CultureInfo.InvariantCulture)})
                    """, token);
            }

            var actor = InstanceRef.In(target.Id, "cluster-approval");
            await ingress.AddAsync(new Message("cluster-start", actor, Kinds.Start, Start: NativeModel.Spec(Definition)), token);
            if (wake) await first.WakeAsync(actor, token);
            await WaitForState(1, InstanceStatus.Running);
            await Publish("first", "approval-1", "Ada");
            if (wake) await first.WakeAsync(actor, token);
            var atSecondWait = await WaitForState(2, InstanceStatus.Running);
            Check(atSecondWait.Variables["first"]!.GetValue<string>() == "Ada", "first approval survived the second wait");
            var beforeLeave = await store.ReadJournalOfAsync(target.Id, actor.Id, 0, token);
            Check(beforeLeave.Select(x => x.Revision).SequenceEqual([1L, 2L]), "journal records the first two revisions");
            Console.WriteLine("revision 2 on the second runtime: Ada recorded, waiting for Grace");

            await second.StandardInput.WriteLineAsync("leave");
            second.StandardInput.Close();
            await second.WaitForExitAsync(token);
            Check(second.ExitCode == 0, "second runtime exited after its graceful stop");
            var reunited = await WaitForOwners(rows => rows.All(p => p.Owner == first.Node));
            foreach (var p in reunited)
                Check(!p.Died && (joined[p.Id].Owner == first.Node ? p.Epoch == joined[p.Id].Epoch : p.Epoch == joined[p.Id].Epoch + 1),
                    "departure returns each moved partition through an orderly give-up");
            Console.WriteLine($"second runtime left: first owns all {partitions}; target advanced to epoch {reunited[target.Id].Epoch}");

            await Publish("second", "approval-2", "Grace");
            var finished = await WaitForState(3, InstanceStatus.Finished);
            if (wake) Console.WriteLine("Grace finished by polling with no second-approval hint");
            var journal = await store.ReadJournalOfAsync(target.Id, actor.Id, 0, token);
            Check(finished.Variables["first"]!.GetValue<string>() == "Ada" && finished.Variables["second"]!.GetValue<string>() == "Grace",
                "the final Native checkpoint contains both approvals");
            Check(journal.Take(2).SequenceEqual(beforeLeave) && journal.Select(x => x.Revision).SequenceEqual([1L, 2L, 3L]) &&
                journal.Select(x => x.Position).SequenceEqual([1L, 2L, 3L]), "one gapless journal continues across node departure");
            Check(a.Turns.ToArray() is [var home] && home == actor.Id, "the survivor ran the final model turn once");
            await first.StopAsync(token);
            Check(first.Errors == 0 && first.Heartbeats.Renewed > 0, "first runtime renewed its lease and reported zero loop errors");
            var stopped = await WaitForOwners(rows => rows.All(p => p.Owner is null));
            Console.WriteLine($"revision 3: Ada and Grace; journal positions 1,2,3; all {stopped.Length} partitions released");
            return 0;

            async Task Publish(string stage, string id, string approver) =>
                await ingress.AddAsync(new Message(id, actor, NativeKinds.Resume, Json.Write(new ResumeStimulus(stage, approver))), token);

            async Task<NativeState> WaitForState(long revision, InstanceStatus status)
            {
                while (true)
                {
                    var row = (await ingress.LoadAsync([actor.Id], token)).SingleOrDefault();
                    if (row?.Revision == revision && row.Status == status) return Json.Read<NativeState>(row.State);
                    if (row is { Status: InstanceStatus.Faulted } || row?.Revision > revision)
                        throw new InvalidOperationException($"Unexpected workflow status {row.Status} at revision {row.Revision}: {row.Fault}");
                    await Task.Delay(75, token);
                }
            }
        }
        finally
        {
            if (!second.HasExited)
            {
                second.StandardInput.Close();
                using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                try { await second.WaitForExitAsync(limit.Token); }
                catch (OperationCanceledException) { second.Kill(); await second.WaitForExitAsync(); }
            }
        }

        async Task<OwnershipRow[]> WaitForOwners(Func<OwnershipRow[], bool> complete)
        {
            await using var db = factory();
            while (true)
            {
                var rows = await db.Database.SqlQueryRaw<OwnershipRow>("""
                    SELECT "Id", "Owner", "Epoch", "Died", xmin::text AS "Transaction" FROM "elsa_engine_partition"
                    """).OrderBy(p => p.Id).ToArrayAsync(token);
                if (rows.Length == partitions && complete(rows)) return rows;
                await Task.Delay(75, token);
            }
        }
    }

    internal static async Task<int> MemberAsync(int partitions, bool wake)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        var member = CreateMember(Database(), partitions, wake);
        await using var node = member.Node;
        await member.StartAsync(limit.Token);
        if (await Console.In.ReadLineAsync(limit.Token) != "leave") return 1;
        if (wake)
        {
            var wait = Stopwatch.StartNew();
            while ((member.Hints.Count < 2 || member.Forwarded.Count < 2) && wait.Elapsed < TimeSpan.FromSeconds(5))
                await Task.Delay(25, limit.Token);
        }
        await node.StopAsync(limit.Token);
        var turns = member.Turns.ToArray();
        Check(node.Errors == 0 && node.Heartbeats.Renewed > 0, "departing runtime renewed its lease and reported zero loop errors");
        Check(turns is [var start, var approval] && start == approval, "the departing runtime ran both earlier turns on the same actor");
        if (wake)
        {
            var partition = new InstanceRef(turns[0]).Partition;
            Check(member.Hints.ToArray().SequenceEqual([partition, partition]), "the remote listener received two hints for its partition");
            Console.WriteLine($"second runtime received two wake hints for partition {partition}");
            Check(member.Forwarded.ToArray().SequenceEqual([(partition, partition), (partition, partition)]),
                "the active scope forwarded both matching hints to its durable worker");
            Console.WriteLine($"both hints reached the durable worker through activation {partition}");
        }
        Console.WriteLine($"second runtime stopped gracefully after two model turns for {turns[0]}");
        return 0;
    }

    private static string Connection() => ServerDatabase.Connection;

    private static Func<EngineDb> Database()
    {
        var options = new DbContextOptionsBuilder<EngineDb>().UseServer(Connection()).Options;
        return () => new EngineDb(options, publicEventHost: new("workflow"));
    }

    private static string NodeName(int pid) => $"cluster-fixture-{pid}";

    private static ClusterMember CreateMember(Func<EngineDb> factory, int partitions, bool wake)
    {
        var store = new ActorStore(StoreFixture.Create(factory), factory);
        var workflow = Wf.Workflow(Definition, TestWf.Sequence("root", TestWf.Event("hear1", "first"), Wf.Set("record1", "first", Binding.Result("hear1", "Payload")),
            TestWf.Event("hear2", "second"), Wf.Set("record2", "second", Binding.Result("hear2", "Payload"))));
        var signal = wake ? new PostgresWakeSignal(Connection(), partitions) : null;
        return new ClusterMember(NodeName(Environment.ProcessId), store, new NativeModel(new WorkflowRegistry().Add(workflow)),
            partitions, signal, signal is null ? null : signal.RunAsync);
    }

    private static void Check(bool result, string expectation)
    {
        if (!result) throw new InvalidOperationException(expectation);
    }
}
