using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Elsa.ActorFoundation.TestSupport;
using Kernel.Durable;
using Kernel.EntityFramework;
using Kernel.Foundation.Hosting;
using Kernel.Native;
using Microsoft.EntityFrameworkCore;
using Contract = Kernel.Foundation.Contracts;
using PublicActor = Kernel.WorkflowActor.WorkflowActor;

namespace Kernel.Native.Run;

/// <summary>Isolates first-turn promotion from HTTP, publication, and Runtime executable-pin overhead.</summary>
internal static class PostgresBalancedInlinePerformance
{
    internal static async Task<int> RunAsync()
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var token = limit.Token;
        var connection = Environment.GetEnvironmentVariable("KERNEL_PREVIEW_POSTGRES")
            ?? throw new InvalidOperationException("Supply a clean PostgreSQL qualification database.");
        var options = new DbContextOptionsBuilder<KernelDb>().UseNpgsql(connection).Options;
        KernelDb Open() => KernelDb.ForPostgresRootInlinePromotionQualification(options);
        await using var db = Open();
        Require(await PostgresFixtureDatabase.IsEmptyAsync(db, token), "Use an empty qualification database.");
        var store = new EfStore(Open, true, true) { CommitSql = CommitSql.Owned, AdmissionPressure = RootAdmissionPressure.CreateDefault() };
        await store.CreateAsync(8);
        await store.InstallPreviewRootSchemaAsync(token);
        await store.EnableRootSelfSendsAsync(token);
        await store.EnableRootJobsAsync(token);
        await store.EnableRootChildrenAsync(token);

        var nodes = Enumerable.Range(1, 10).Select(i => Wf.WriteLine($"write-{i}", $"line-{i}")).ToArray();
        var workflow = new Workflow("balanced-first-turn", Wf.Sequence("root", nodes)) { ExecutableSelection = "exact-local-first-turn" };
        var authoring = new WorkflowRegistry().Add(workflow);
        using var output = new Lines();
        var model = new NativeExecutionModel(authoring, new NativeExecutionOptions { ConsoleOutput = output, UseStructuralJournal = true });
        var actor = new PublicActor([model]);
        var scope = ContractScopes.Bind("balanced-promotion");
        var spec = PublicActor.Start(NativeExecutionModel.Start(workflow, Modes.Balanced));
        Require(!spec.Ephemeral && spec.History == Contract.History.Full, "The model must be configured for Balanced/Full.");
        var capture = model.CaptureInlineMaterial(workflow);
        var inline = new InlineRootRequests(scope, actor.Type, (candidate, material) => candidate.TypeData == spec.TypeData &&
            model.MatchesInlineMaterial(material, workflow.Id, workflow.Definition, workflow.ExecutableSelection), ProtectAsync);
        await inline.PrepareAsync(store, token);
        var bound = store.BindWorkerNode(ActorAdapter.RootWithholding(actor, null));
        // This private qualification edge always needs a checkpoint. The ephemeral outer envelope selects
        // the producer-free inline path. The actor's persisted TypeData and Native mode remain Balanced.
        bound.AllowsWriteFreeInlineCompletion = (_, _) => false;
        var adapter = new ActorAdapter(store.WorkerHeaders(bound), actor, store.RootSelfIssuer, store.RootJobHandle,
            rootTimedJobClock: store.ReadRootTimedJobPublicationTimeAsync);
        await using var owner = Worker.ForNode("balanced-first-turn-owner", store, adapter,
            new WorkerOptions { PollWokenPartitions = true, Lease = TimeSpan.FromMinutes(3) });
        await owner.GainSetAsync([.. Enumerable.Range(0, 8)], token);
        using var signal = new SemaphoreSlim(0, 1);
        inline.Attach(store, owner, _ => Wake());
        var postgres = new PostgresRootAdmission(Open, TimeSpan.FromHours(1));
        var durable = new BoundProtectedRootStarts(actor.Type, (operation, start, budget, caller) =>
            postgres.AdmitProtectedRootStartAsync(scope.Tenant, operation, start, ProtectAsync, budget, caller, target =>
            {
                if (!owner.WakeCommittedCreator(target)) throw new InvalidOperationException("The fixture exhausted its exact wake queue.");
                Wake();
            }));

        using var workerStop = CancellationTokenSource.CreateLinkedTokenSource(token);
        var drive = DriveAsync();
        List<Observation> measured = [];
        try
        {
            foreach (var clients in new[] { 1, 8 })
            for (var replicate = 1; replicate <= 3; replicate++)
            foreach (var sync in replicate == 2 ? new[] { true, false } : new[] { false, true })
            {
                await BatchAsync(clients == 1 ? 16 : 32, clients, sync);
                var start = Stopwatch.GetTimestamp();
                var rows = await BatchAsync(clients == 1 ? 64 : 128, clients, sync);
                var seconds = Stopwatch.GetElapsedTime(start).TotalSeconds;
                measured.AddRange(rows);
                Console.WriteLine(JsonSerializer.Serialize(new { Clients = clients, Sync = sync, Replicate = replicate,
                    CompletionsPerSecond = rows.Length / seconds, Seconds = seconds, Observations = rows }));
            }
        }
        finally
        {
            workerStop.Cancel();
            try { await drive; }
            catch (OperationCanceledException) when (workerStop.IsCancellationRequested) { }
        }
        Require(measured.Select(row => row.Reference).Distinct().Count() == measured.Count, "Each timed admission must name a distinct actor.");
        foreach (var row in measured)
        {
            var state = await store.ReadFirstRootAsync(scope.Tenant, row.Reference, token);
            Require(state is { Revision: 1, Status: InstanceStatus.Finished, State: { } retained } &&
                JsonSerializer.Deserialize<NativeState>(retained)?.Mode == Modes.Balanced, "Missing a committed Balanced terminal run.");
            var history = await store.ReadRootSequencedJournalAsync(scope.Tenant, row.Reference, 0, null, 100, token);
            Require(history is { CapturedFromStart: true, RetainedFromSequence: 1 } &&
                history.Items.Count >= 12 && history.Items.All(entry => entry.Revision == 1), "The first turn did not retain Full history.");
        }
        Require(output.Writes.Count == (measured.Count + (16 + 32) * 6) * 10,
            "The fixture did not execute all ten actual WriteLine activities exactly once.");
        Console.WriteLine($"Verified {measured.Count} committed Balanced/Full workflow completions using both private Native entry points.");
        return 0;

        ValueTask<bool> ProtectAsync(PendingRootStart offer, CancellationToken _) =>
            ValueTask.FromResult(offer.TypeData == spec.TypeData);

        void Wake()
        {
            try { signal.Release(); }
            catch (SemaphoreFullException) { }
        }

        async Task DriveAsync()
        {
            var ct = workerStop.Token;
            await owner.WokenAsync(null, ct);
            while (!ct.IsCancellationRequested)
            {
                var next = await owner.RunAsync(ct) ?? throw new InvalidOperationException("The isolated owner lost its lease.");
                if (next > TimeSpan.Zero && !await signal.WaitAsync(TimeSpan.FromMilliseconds(100), ct))
                    await owner.WokenAsync(null, ct);
            }
        }

        async Task<Observation[]> BatchAsync(int count, int clients, bool sync)
        {
            var samples = new Observation[count];
            await System.Threading.Tasks.Parallel.ForEachAsync(Enumerable.Range(0, count), new ParallelOptions
            {
                MaxDegreeOfParallelism = clients,
                CancellationToken = token
            }, async (index, ct) =>
            {
                var started = Stopwatch.GetTimestamp();
                var operation = Guid.NewGuid().ToString("N");
                string reference;
                if (sync)
                {
                    var result = await inline.StartAsync(operation, spec with { Ephemeral = true }, capture, ct);
                    Require(result is { Disposition: InlineStartDisposition.Committed, Status: Contract.ActorStatus.Finished, Actor: not null },
                        $"A synchronous first turn ended as {result}.");
                    reference = result.Actor!.Value.Id;
                }
                else
                {
                    var result = await durable.StartAsync(operation, spec, ct);
                    Require(result is { Outcome: Contract.AdmissionOutcome.Accepted, Actor: not null }, $"An asynchronous start ended as {result}.");
                    reference = result.Actor!.Value.Id;
                    while (await store.ReadFirstRootAsync(scope.Tenant, reference, ct) is not { Status: InstanceStatus.Finished })
                        await Task.Delay(TimeSpan.FromMilliseconds(10), ct);
                }
                samples[index] = new(reference, Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            });
            return samples;
        }

        static void Require(bool condition, string error)
        {
            if (!condition) throw new InvalidOperationException(error);
        }
    }

    private sealed record Observation(string Reference, double LatencyMilliseconds);
    private sealed class Lines : TextWriter
    {
        public override Encoding Encoding => Encoding.UTF8;
        public ConcurrentQueue<string?> Writes { get; } = new();
        public override void WriteLine(string? value) => Writes.Enqueue(value);
    }
}
