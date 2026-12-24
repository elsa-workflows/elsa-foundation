using Kernel.Foundation.Hosting;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Kernel.EntityFramework;
using Kernel.Foundation.InMemory;
using Kernel.Foundation.Postgres;
using Kernel.Native;
using Kernel.Native.Preview;
using Kernel.Runtime.Hosting;
using Kernel.WorkflowActor;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using Contract = Kernel.Foundation.Contracts;

namespace Kernel.Native.Run;

/// <summary>
/// How the store writes a run's state: the prefix names its encoding, the body goes to the wire column, and a run's jobs count
/// toward the content budget. Seeded rows cover rows of a foreign encoding, and a real owner writes up to and one byte over the budget.
/// </summary>
internal static class PostgresRootStateFamilyChecks
{
    private const string FamilyPrefix = "!kernel-state/13:public-root-composed:timed-jobs+stable-body+replies:";
    private const string JobsSchema = "state_family_jobs";
    private const string Tenant = "state-family";
    private const string Model = "composed";
    private const string Definition = "definition-a";
    private const string Node = "family-edge";
    private const string WriterDefinition = "family-approval";

    private sealed record PhysicalJobRow(long Revision, int Status, string State, string Header, byte[] Wire, string? Jobs);
    private sealed record Header(string Model, string Definition, string TypeData, KeyValuePair<string, string>[] Labels, bool EscapedState);

    internal static async Task<int> RunAsync(bool inBatch)
    {
        var connection = Environment.GetEnvironmentVariable("KERNEL_PREVIEW_POSTGRES")
            ?? throw new InvalidOperationException("Use an empty dedicated PostgreSQL database.");
        var options = new DbContextOptionsBuilder<KernelDb>().UseNpgsql(connection).Options;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(240));
        var ct = timeout.Token;
        KernelDb Open() => ProductStore.OpenPostgres(options);
        await using var db = Open();
        Check(await PostgresFixtureDatabase.IsEmptyAsync(db, ct), "the state-family fixture uses an empty PostgreSQL database");
        await RunSetAsync(options, inBatch, ct);
        await BudgetAsync(db, ct);

        // A real owner writes in its own schema, apart from the seeded rows.
        await db.Database.ExecuteSqlRawAsync("CREATE SCHEMA " + JobsSchema, ct);
        var jobbed = new DbContextOptionsBuilder<KernelDb>()
            .UseNpgsql(new NpgsqlConnectionStringBuilder(connection) { SearchPath = JobsSchema }.ConnectionString).Options;
        await DriveJobWritersAsync(() => ProductStore.OpenPostgres(jobbed), inBatch, ct);
        return 0;
    }

    private static async Task RunSetAsync(DbContextOptions<KernelDb> options, bool inBatch, CancellationToken ct)
    {
        KernelDb Open() => ProductStore.OpenPostgres(options);
        var store = new EfStore(Open, postgres: true, fenceInBatch: inBatch) { CommitSql = CommitSql.Owned };
        await using var db = Open();
        var family = db.RootStateFamily;
        Check(family.Prefix == FamilyPrefix, $"the store writes one state encoding: {family.Prefix}");
        await ProductStore.PrepareAsync(Open, ct);
        var admission = new PostgresRootAdmission(Open, TimeSpan.FromHours(1));

        // A running timed-job root reads back through the composed prefix with its jobs.
        var jobs = JobRegistry.Write([new("timer/approval", 0)]);
        var timed = await Seed(db, "timed", family.Prefix, """{"step":"timed"}""", jobs, 1, ct);
        Check(await store.ReadFirstRootAsync(Tenant, timed.Reference, ct) is { Status: InstanceStatus.Running, State: """{"step":"timed"}""",
                Revision: 1, NextJobGeneration: 1, TerminalRevision: null } read && read.Jobs == jobs &&
            JobRegistry.Read(read.Jobs).SequenceEqual([new("timer/approval", 0)]) && read.Model == Model && read.Definition == Definition,
            $"a timed-job root reads back its state, jobs and next generation under the composed family");
        Check(await store.ReadRootActorAsync(Tenant, timed.Reference, ct) is ({ Status: InstanceStatus.Running, SupportsSelection: true }, > 0),
            $"the timed-job root lists as running and selectable");

        // Cancelled and Faulted roots of the composed family are terminal for the worker lock and for admission. Park opening
        // ends every Faulted root at admission, so only Cancelled reaches the family prefix there.
        foreach (var status in new[] { InstanceStatus.Cancelled, InstanceStatus.Faulted })
        {
            var name = status.ToString().ToLowerInvariant();
            var root = await Seed(db, name, family.Prefix, """{"step":"ending"}""", null, null, ct);
            Check(await admission.AdmitDirectResultAsync(Tenant, root.Reference, "probe-" + name, "signal") == PostgresRootAdmission.DirectResult.Accepted,
                $"the running {name} root admits a direct input and keeps its receipt");
            await End(db, root.Actor, status, ct);
            Check(await RootWorkerStatements.For(db).ReadTerminalAsync(db, root, ct) is [2], $"the worker's terminal lock finds the {name} root at revision 2");
            var path = status == InstanceStatus.Faulted ? "through Park opening" : "by the family prefix";
            Check(await admission.AdmitDirectResultAsync(Tenant, root.Reference, "probe-" + name, "signal") == PostgresRootAdmission.DirectResult.Duplicate,
                $"admission treats the {name} root as terminal {path} and answers its receipt as a duplicate");
            Check(await admission.AdmitDirectResultAsync(Tenant, root.Reference, "late-" + name, "signal") == PostgresRootAdmission.DirectResult.Refused,
                $"a new input to the {name} root is refused");
            Check(await store.ReadFirstRootAsync(Tenant, root.Reference, ct) is { TerminalRevision: 2, TerminalAt: > 0 } ended && ended.Status == status,
                $"the {name} root reads back with its terminal mark");
        }

        // Rows under a component's own shipped prefix are not of this family: they are neither terminal nor readable, and
        // admission does not answer their receipts as duplicates. The crossed pairs are what the exclusive selection wrote
        // against what the other status sought; the legacy pairs are the component prefixes the old checks accepted.
        foreach (var (status, prefix, kind) in new[]
                 {
                     (InstanceStatus.Cancelled, RootStateFamily.TimedJobs, "crossed"), (InstanceStatus.Faulted, RootStateFamily.StableBody, "crossed"),
                     (InstanceStatus.Faulted, RootStateFamily.TimedJobs, "legacy"), (InstanceStatus.Cancelled, RootStateFamily.StableBody, "legacy")
                 })
        {
            var name = kind + "-" + status.ToString().ToLowerInvariant();
            var root = await Seed(db, name, prefix, """{"step":"foreign"}""", null, null, ct);
            Check(await admission.AdmitDirectResultAsync(Tenant, root.Reference, "probe-" + name, "signal") == PostgresRootAdmission.DirectResult.Accepted,
                $"the running {kind} {status} root admits a direct input");
            await End(db, root.Actor, status, ct);
            Check(await RootWorkerStatements.For(db).ReadTerminalAsync(db, root, ct) is [],
                $"the worker's terminal lock does not end a {kind} {status} root under {prefix}");
            try
            {
                await store.ReadFirstRootAsync(Tenant, root.Reference, ct);
                throw new InvalidOperationException("A foreign state family was read.");
            }
            catch (StoreException error) when (error.Failure == Failure.Definite) { Check(true, $"the point read refuses a {kind} {status} root under {prefix}"); }
            if (status == InstanceStatus.Faulted) continue;
            Check(await admission.AdmitDirectResultAsync(Tenant, root.Reference, "probe-" + name, "signal") == PostgresRootAdmission.DirectResult.Refused,
                $"admission refuses the receipt of a {kind} {status} root under {prefix} and does not answer it as a duplicate");
        }

        // A direct held reply and a held operator reply wait on the same running root.
        var held = await Seed(db, "held", family.Prefix, """{"step":"held"}""", null, null, ct);
        var now = await admission.ReadReplyTimeAsync(ct);
        var requests = new Requests();
        var request = requests.OpenBound("approve", now + 60_000, Tenant, null);
        Check(await admission.AdmitDirectRequestAsync(Tenant, held.Reference, "signal", "\"Ada\"", Node, request, false, ct)
            == PostgresRootAdmission.DirectResult.Accepted, $"the store admits a direct held request");
        var reads = new RootReads(store, await admission.OpenJournalCursorAsync(ct), 8);
        var selection = (await reads.GetAsync(EmbeddedTenant.Bind(Tenant), new Contract.ActorRef(held.Reference), ct))?.Selection;
        var deadline = now + 60_000;
        var route = ReplyTo.Of(Node, "stop", deadline);
        Check(await admission.AdmitRootOperatorAsync(Tenant, held.Reference, "stop", Kinds.Terminate, null, null, ct, selection,
            reply: new(route, deadline)) is { Duplicate: false }, $"the store admits a held Terminate on the same root");
        Check(await admission.AdmitDirectRequestAsync(Tenant, held.Reference, "signal", "\"Ada\"", Node, request, false, ct)
            == PostgresRootAdmission.DirectResult.Duplicate, $"the held request stays deduplicated beside the held operator");
        var rows = await db.Messages.AsNoTracking().Where(m => m.Target == held.Actor && m.InboxScope == InboxKey.FoundationOccurrenceScope)
            .OrderBy(m => m.Seq).ToListAsync(ct);
        Check(rows is [{ ReplyTo: not null }, { ReplyTo: not null }], $"both occurrences carry their reply routes");
        var direct = (await admission.ReadPendingDirectAsync(Tenant, held.Reference, ct)).Single();
        var command = PostgresRootAdmission.DecodeOperator(db, rows[1], held.Reference);
        Check(direct is { Id: "approve", Payload: "\"Ada\"" } && direct.ReplyTo == request.ReplyAddress(Node) &&
            command is { Kind: Kinds.Terminate, Operator.RootHeldReply: true } && command.ReplyTo == route,
            $"the direct request decodes with its route and the operator decodes as a held Terminate");
        Check(PostgresRootAdmission.InspectDirectHeader(db, rows[0].Start, held.Reference, rows[0].Id, rows[0].Kind, rows[0].Due, true).Id == "approve" &&
            PostgresRootAdmission.InspectOperatorHeader(db, rows[1].Start, held.Reference, rows[1].Id, rows[1].Kind, rows[1].Due, true).Id == "stop",
            $"inspection reads both held headers");
        Refused(() => PostgresRootAdmission.DecodeDirect(rows[0], held.Reference, replies: false), $"a profile without direct replies refuses the held request");
    }

    // Timed jobs written by the store's own first-root bind and root turn. One workflow issues its job
    // in its first turn, the other after one direct input; the job waits for cancellation, so the row keeps it. Each writer is
    // probed once, then written once exactly at the content budget with its job and once one byte over it, where the job bytes
    // alone push the row over the budget. The adapter's own envelope refuses a running row about 200 KB before the store's
    // budget, so the worker's prepared-checkpoint hook pads the issuing checkpoint after the adapter and before the store.
    private static async Task DriveJobWritersAsync(Func<KernelDb> open, bool inBatch, CancellationToken ct)
    {
        var store = new EfStore(open, postgres: true, fenceInBatch: inBatch) { CommitSql = CommitSql.Owned };
        await ProductStore.PrepareAsync(open, ct);
        var admission = new PostgresRootAdmission(open, TimeSpan.FromHours(1));
        var scope = EmbeddedTenant.Bind(Tenant);
        var api = new PostgresPreviewFoundation(admission, new(store, await admission.OpenJournalCursorAsync(ct), 16),
            WorkflowActor.WorkflowActor.ActorType);
        var runtime = new WorkflowRuntime(api, api);
        Node Work() => TestWf.AsBackground(new Node("work", typeof(DirectApprovalWorkflow.WaitForCancellation)) { JobTimeout = TimeSpan.FromMinutes(10) });
        var registry = new WorkflowRegistry()
            .Add(Wf.Workflow(FirstJob, TestWf.Sequence("flow", Wf.Set("fill", "pad", ""), Work()), ("pad", "")))
            .Add(Wf.Workflow(TurnJob, TestWf.Sequence("flow", Wf.Set("fill", "pad", ""),
                Wf.Node<PostgresHeldDirectChecks.ApprovalSignal>("approve"), Work()), ("pad", "")));
        var pads = new Dictionary<string, int>();
        var padded = new HashSet<string>();
        await ProductStore.EnableOwnerAsync(store, ct);
        var (roots, count) = await store.BindWorkerPartitionAsync(0, ct);
        var worker = new Worker("family-jobs", 0, store, PostgresNativeRootOwner.Adapter(store, roots, registry),
            new WorkerOptions { Partitions = count, OnPreparedCheckpoint = (turn, _, _) => Pad(turn) });
        var host = new DurableHost([worker]);
        await host.HeartbeatAsync(worker.Lease, ct);
        Check(await host.ActivateAsync(0, ct) == worker, "the job writer owns the partition");
        await using var db = open();
        var prefix = db.RootStateFamily.Prefix;
        var budget = (long)EfStore.RootContentBytes;

        // The first-root bind issues the job.
        var probe = await Measure(await Birth(FirstJob, 0), 1, "the first-root bind");
        var firstEdge = checked((int)(budget - probe.With));
        var edge = await Measure(await Birth(FirstJob, firstEdge), 1, "the padded first-root bind");
        Check(edge.With == budget, $"the first-root bind accepts a row of exactly {budget} content bytes with its {edge.JobBytes} job bytes");

        // The root turn issues the job after one direct input.
        var turnProbe = await Measure(await Turn(0), 2, "the root turn");
        var turnEdge = checked((int)(budget - turnProbe.With));
        var turned = await Measure(await Turn(turnEdge), 2, "the padded root turn");
        Check(turned.With == budget, $"the root turn accepts a row of exactly {budget} content bytes with its {turned.JobBytes} job bytes");

        // One byte over the budget and under it without the job bytes: each writer refuses the row, and the run parks without its job.
        var overTurn = await Turn(turnEdge + 1);
        await Parks(overTurn, 2, $"the root turn refuses a row one byte over the budget whose content without its {turned.JobBytes} job bytes is under it");
        var overFirst = await Birth(FirstJob, firstEdge + 1);
        await Parks(overFirst, 1, $"the first-root bind refuses a row one byte over the budget whose content without its {edge.JobBytes} job bytes is under it");
        await worker.DisposeAsync();
        return;

        // Pads the pad variable of each checkpoint that issues the root's job.
        void Pad(TurnCommit turn)
        {
            if (turn.Row is not { Jobs: not null, Status: InstanceStatus.Running, FoundationDispatchHeader.Reference: var reference } row ||
                !pads.TryGetValue(reference, out var pad) || pad == 0) return;
            padded.Add(reference);
            var empty = "\"pad\":\"\"";
            if (row.State.Split(empty).Length != 2) throw new InvalidOperationException("The issuing checkpoint carries no single empty pad variable.");
            typeof(TurnCommit).GetProperty(nameof(TurnCommit.Row))!.SetValue(turn,
                row with { State = row.State.Replace(empty, "\"pad\":\"" + new string('p', pad) + "\"", StringComparison.Ordinal) });
        }

        async Task<string> Turn(int pad)
        {
            var reference = await Birth(TurnJob, pad);
            Check(await Drive(reference, 1) is { Jobs: null }, $"the first turn of {TurnJob} issues no job");
            var state = (await store.ReadFirstRootAsync(Tenant, reference, ct))!.State!;
            var frame = Json.Read<NativeState>(state).Frames.Values.Single(f => f.Node == "approve").Id;
            Check(await admission.AdmitDirectResultAsync(Tenant, reference, "approve", CompositeSignal.Kind,
                    Json.Write(new CompositeSignal(frame, "approve", "Ada"))) == PostgresRootAdmission.DirectResult.Accepted,
                $"the store admits the approval of {TurnJob}");
            return reference;
        }

        async Task<string> Birth(string definition, int pad)
        {
            var started = await runtime.StartAsync(scope, definition + "-" + pads.Count, NativeExecutionModel.Start(definition), cancellationToken: ct);
            Check(started.Outcome == Contract.AdmissionOutcome.Accepted, $"the store admits a public start of {definition}");
            pads.Add(started.Actor!.Value.Id, pad);
            return started.Actor!.Value.Id;
        }

        // The physical row carries the composed prefix, the body in the wire column and the issued job. Its content is
        // recomputed through the writers' own helper, with the terminal header reserve and no terminal growth.
        async Task<(long With, long Without, int JobBytes)> Measure(string reference, long revision, string writer)
        {
            var image = await Drive(reference, revision);
            var row = await db.Database.SqlQuery<PhysicalJobRow>($"""
                SELECT "Revision", "Status", "State", "FoundationHeader" AS "Header", "FoundationStateWire" AS "Wire", "Jobs"
                FROM "Instances" WHERE "FoundationReference" = {reference}
                """).SingleAsync(ct);
            Check(row is { Status: (int)InstanceStatus.Running, Jobs: not null } && row.Revision == revision && row.State == prefix + "wire" &&
                image.Jobs == row.Jobs && JobRegistry.Read(row.Jobs) is [{ Generation: 0 }],
                $"{writer} stores {prefix}wire with one issued job at revision {revision}");
            var state = Json.Read<NativeState>(RootSelfContent.Decode(row.Wire));
            Check(state.Inboxes is null or { Count: 0 } && state.Waits.Values.Single().Kind == "job",
                $"{writer} waits only on its job and has no inbox to grow at termination");
            var header = DurableKeyJson.Read<Header>(row.Header);
            var reserve = Math.Max(0, TerminalHeaderBytes(header.Model, header.Definition) - Encoding.UTF8.GetByteCount(row.Header));
            var with = EfStore.StableContentBytes(prefix, row.State[prefix.Length..], row.Header, row.Wire, row.Jobs, reserve, 0);
            var without = EfStore.StableContentBytes(prefix, row.State[prefix.Length..], row.Header, row.Wire, null, reserve, 0);
            var jobBytes = Encoding.UTF8.GetByteCount(row.Jobs!);
            Check(with <= budget && with - without == jobBytes && jobBytes > 1,
                $"{writer} was accepted at {with} of {budget} content bytes, {jobBytes} of them job bytes");
            return (with, without, jobBytes);
        }

        async Task<EfStore.RootImage> Drive(string reference, long revision)
        {
            for (var pass = 0; pass < 40; pass++)
            {
                await worker.WokenAsync(null, ct);
                await worker.RunAsync(ct);
                if (!worker.Owns) throw new InvalidOperationException("The job writer lost its fence.");
                if (await store.ReadFirstRootAsync(Tenant, reference, ct) is { } image && image.Revision >= revision) return image;
                await Task.Delay(10, ct);
            }
            throw new InvalidOperationException($"The job writer did not commit revision {revision}.");
        }

        async Task Parks(string reference, long revision, string label)
        {
            var parked = await Drive(reference, revision);
            Check(padded.Contains(reference) && parked is { Status: InstanceStatus.Faulted, Jobs: null, TerminalRevision: null } && parked.Revision == revision &&
                await store.ReadRootActorAsync(Tenant, reference, ct) is ({ ParkAt: > 0 }, _), label + ": " + (parked.Status, parked.Revision, parked.Jobs));
        }
    }

    private const string FirstJob = "family-first-job";
    private const string TurnJob = "family-turns-job";
    private static readonly Func<string, string, int> TerminalHeaderBytes = typeof(EfStore)
        .GetMethod("RootTerminalHeaderBytes", BindingFlags.NonPublic | BindingFlags.Static)!.CreateDelegate<Func<string, string, int>>();

    // The stable-body budget charges jobs as the general measure does: a composed row that its jobs push over the content
    // budget is refused by both measures, and the same row without jobs is accepted by both.
    private static async Task BudgetAsync(KernelDb db, CancellationToken ct)
    {
        var prefix = db.RootStateFamily.Prefix;
        var header = DurableKeyJson.Write(new Header(Model, Definition, "{}", [new("definition", Definition)], false));
        var jobs = JobRegistry.Write([new("timer/approval", 0), new("timer/reminder", 1)])!;
        var jobBytes = Encoding.UTF8.GetByteCount(jobs);
        var body = new string('a', EfStore.RootContentBytes - prefix.Length - "wire".Length - Encoding.UTF8.GetByteCount(header) - jobBytes / 2);
        var wire = RootSelfContent.Encode(body);
        var stableWith = EfStore.StableContentBytes(prefix, "wire", header, wire, jobs, 0, 0);
        var stableWithout = EfStore.StableContentBytes(prefix, "wire", header, wire, null, 0, 0);
        var measureWith = await EfStore.MeasureRootContentAsync(db, prefix.Length, body, header, jobs, ct);
        var measureWithout = await EfStore.MeasureRootContentAsync(db, prefix.Length, body, header, null, ct);
        Check(stableWith > EfStore.RootContentBytes && measureWith > EfStore.RootContentBytes &&
            stableWithout <= EfStore.RootContentBytes && measureWithout <= EfStore.RootContentBytes &&
            stableWith - stableWithout == jobBytes && measureWith - measureWithout == jobBytes,
            $"a composed stable-body row near the budget is refused by both measures with its {jobBytes} job bytes and accepted by both without them");
    }

    // A first checkpoint written as the qualified first-root bind writes it: the family prefix before the stable-body marker,
    // the state in the wire column and the model in the header.
    private static async Task<EfStore.WorkerRoot> Seed(KernelDb db, string name, string prefix, string state, string? jobs, long? nextJobGeneration,
        CancellationToken ct)
    {
        var actor = "0/" + name;
        var reference = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("s3/" + name)));
        var header = DurableKeyJson.Write(new Header(Model, Definition, "{}", [new("definition", Definition)], false));
        db.Instances.Add(new InstanceEntity { Id = actor, Partition = 0, Model = "", Definition = "", Status = InstanceStatus.Running, State = "wire" });
        await db.SaveChangesAsync(ct);
        db.ChangeTracker.Clear();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "FoundationRootBirths" ("Reference", "Tenant", "Actor", "Partition", "Creation", "Creator", "Fingerprint")
            VALUES ({reference}, {Tenant}, {actor}, 0, 1, {"creator-" + name}, 'seed');
            UPDATE "Instances" SET "FoundationReference" = {reference}, "FoundationTenant" = {Tenant}, "FoundationHeader" = {header},
                "State" = {prefix} || "State", "FoundationStateWire" = {RootSelfContent.Encode(state)}, "Jobs" = {jobs},
                "NextJobGeneration" = {nextJobGeneration}, "Revision" = 1, "FoundationWriteRevision" = 1
            WHERE "Id" = {actor};
            """, ct);
        await EfStore.WriteRootListAsync(db, actor, header, ct);
        return new(Tenant, reference, actor, 0, "seed");
    }

    private static async Task End(KernelDb db, string actor, InstanceStatus status, CancellationToken ct)
    {
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE "Instances" SET "Status" = {(int)status}, "Revision" = 2, "FoundationWriteRevision" = 2,
                "FoundationTerminalRevision" = 2, "FoundationTerminalAt" = floor(extract(epoch from clock_timestamp()) * 1000)::bigint
            WHERE "Id" = {actor}
            """, ct);
        await EfStore.WriteRootListAsync(db, actor, null, ct);
    }

    private static void Refused(Action decode, string label)
    {
        try { decode(); }
        catch (StoreException error) when (error.Failure == Failure.Definite) { Check(true, label); return; }
        throw new InvalidOperationException("Expected a refusal: " + label);
    }

    private static void Check(bool ok, string label)
    {
        if (!ok) throw new InvalidOperationException(label);
        Console.WriteLine("ok " + label);
    }
}
