using System.Reflection;
using System.Text.Json;
using Elsa.Workflows.Engine.Testing;
using Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;
using Elsa.Workflows.Engine.Persistence.Server;
using Elsa.Workflows.Engine.Persistence.Sqlite;
using Elsa.Workflows.Engine.Model.WorkflowActors;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using ActorCore = Elsa.Actors.Core;
using PublicActor = Elsa.Workflows.Engine.Model.WorkflowActors.WorkflowActor;
using static Elsa.Workflows.Engine.Testing.NativeTerminalFixture;
using WorkflowContributions = Elsa.Workflows.Engine.Actors.WorkflowContributions;

namespace Elsa.Workflows.Engine.Model.Checks;

internal static class ShippedNativeTerminalEnvelopeChecks
{
    private const string Definition = "shipped-native-terminal-envelope";
    private const string TerminalOperation = "terminate";
    private static readonly TimeSpan Lease = TimeSpan.FromMinutes(2);

    internal static async Task<int> RunAsync(bool server)
    {
        using var timeout = new CancellationTokenSource(Lease);
        var token = timeout.Token;
        var scope = EmbeddedActorTenant.Bind(Definition);
        var directory = server ? null : Directory.CreateTempSubdirectory(Definition);
        try
        {
            var (open, ingress, reads) = server
                ? await OpenServerAsync(scope, token)
                : await OpenSqliteAsync(Path.Combine(directory!.FullName, "engine.db"), scope, token);
            await using var database = open();
            var marker = await database.StoreVersions.SingleAsync(row => row.Id == StoreVersionEntity.MarkerId, token);
            Check(marker.Format == StoreFormat.Current, "the installed store has the shipped root format");
            var cold = new EfStore(open);
            var runtime = new WorkflowRuntime(ingress, reads);
            var registry = new WorkflowRegistry().Add(Wf.Workflow(Definition, TestWf.Parallel("root", null,
                TestWf.Node<Gate>("idle"))));
            var native = new NativeExecutionModel(registry, new NativeOptions { SelfSends = false });
            var previous = new ServerRootTerminateChecks.ObservedNative(native, native.StateVersion);
            var next = new ServerRootTerminateChecks.ObservedNative(native, native.StateVersion + 1);
            var committed = new Dictionary<string, InstanceRow>(StringComparer.Ordinal);
            var exact = await StartAsync("exact");
            var overflow = await StartAsync("overflow");
            EfStore.RootImage saved;
            long previousEpoch;
            int exactPadding;
            await using (var original = await OwnAsync("original", new PublicActor([previous])))
            {
                (saved, exactPadding) = await GrowAsync(original, exact, extraBytes: 0);
                await GrowAsync(original, overflow, extraBytes: 1);
                previousEpoch = original.Epoch;
            }

            var selected = await reads.GetAsync(scope, exact, token);
            Check(selected is { Selection: not null, Header.Status: ActorCore.ActorStatus.Running, Header.EndedAt: null } &&
                Version(saved) == previous.StateVersion, "the preceding owner leaves a selectable running root");
            Check(await runtime.TerminateAsync(scope, TerminalOperation, selected!, cancellationToken: token) is
                { Outcome: ActorCore.AdmissionOutcome.Accepted, Actor: { } target } && target == exact,
                "the shipped ingress admits selected Terminate for the exact creation");

            await using var successor = await OwnAsync("successor", new PublicActor([next]));
            var ended = await DriveAsync(successor, exact, saved.Revision + 1);
            var terminal = await reads.GetAsync(scope, exact, token);
            Check(successor.Epoch > previousEpoch && ended.Status == InstanceStatus.Cancelled &&
                ended.TerminalRevision == ended.Revision && ended.TerminalAt > 0 &&
                terminal is { Park: null, Selection: not null, Header.Status: ActorCore.ActorStatus.Cancelled } &&
                terminal.Header.EndedAt == ended.TerminalAt && terminal.Header.Ref == exact,
                "the replacement owner stamps the exact terminal revision and time and publishes the matching terminal selection");
            var terminalState = State(ended);
            Check(Version(ended) == next.StateVersion && next.UpgradedOnTerminate && next.OrdinaryTurns == 0 &&
                ReceiptModel.PaddingOf(terminalState).Length == exactPadding &&
                ReceiptModel.IsClosed(terminalState),
                "Terminate upgrades before any ordinary turn and closes the receipt with the padding intact");

            var content = await ReadPhysicalContentAsync(ended.Actor.Id);
            var journal = await cold.ReadJournalOfAsync(0, ended.Actor.Id, 0, token);
            Check(content <= EfStore.RootContentBytes && journal.Last() is { Entries: """["end"]""" } end &&
                end.Revision == ended.Revision && journal.Count(entry => entry.Revision == ended.Revision) == 1 &&
                await database.Messages.AsNoTracking().CountAsync(row => row.Target == ended.Actor.Id && row.Kind == Kinds.Terminate && row.Done, token) == 1 &&
                await runtime.TerminateAsync(scope, TerminalOperation, selected!, cancellationToken: token) is
                    { Outcome: ActorCore.AdmissionOutcome.Duplicate, Actor: { } replayedActor } && replayedActor == exact,
                $"the physical terminal content fits ({content} bytes), with one end entry and the settled operator receipt");
            return 0;

            async Task<ActorCore.ActorRef> StartAsync(string id) =>
                (await runtime.StartAsync(scope, id, NativeExecutionModel.Start(Definition), cancellationToken: token)).Actor
                ?? throw new InvalidOperationException($"The {id} root start was refused.");

            async Task<(EfStore.RootImage Checkpoint, int Padding)> GrowAsync(Worker owner, ActorCore.ActorRef reference, int extraBytes)
            {
                var before = await DriveAsync(owner, reference, 1);
                var state = State(before);
                var row = committed[reference.Id];
                var growth = row.FoundationDispatchHeader!.TerminalGrowth;
                Check(growth == 7 && ReceiptModel.IsOpen(state),
                    "the committed state holds one open receipt with its closure reserve");
                // Growing replaces the empty padding with ASCII, adding exactly this many UTF-8 bytes.
                var padding = checked((int)(Envelope - RowBytes(row, PublicHeaderReserve) - growth + extraBytes));
                await SendAsync(reference, "grow", ReceiptModel.Grow, padding);
                var result = await DriveAsync(owner, reference, 2);
                if (extraBytes == 0)
                {
                    var grown = committed[reference.Id];
                    Check(result.Status == InstanceStatus.Running && result.State == grown.State &&
                        RowBytes(grown, PublicHeaderReserve) + grown.FoundationDispatchHeader!.TerminalGrowth == Envelope,
                        $"the exact projected Native envelope commits ({Envelope} bytes)");
                }
                else
                {
                    Check(result is { Status: InstanceStatus.Faulted, ParkAt: > 0, TerminalAt: null, TerminalRevision: null } &&
                        result.State == before.State && result.TypeData == before.TypeData && result.Fault?.Contains("too large to store", StringComparison.Ordinal) == true &&
                        (await reads.GetAsync(scope, reference, token)) is { Park: not null, Header.EndedAt: null },
                        "one extra byte opens Park and preserves the previous checkpoint without a terminal stamp");
                }
                return (result, padding);
            }

            async Task SendAsync<T>(ActorCore.ActorRef reference, string id, string kind, T message) =>
                Check((await ingress.SendAsync(scope, new ActorCore.Target.Ref(reference), id, kind, Json.Write(message), cancellationToken: token)).Outcome ==
                    ActorCore.AdmissionOutcome.Accepted, $"the shipped ingress admits {id} to its exact root");

            async Task<Worker> OwnAsync(string name, PublicActor actor)
            {
                var store = new EfStore(open);
                await store.PrepareOwnerAsync(token);
                var roots = store.BindWorkerNode(actor, null);
                var adapter = new ActorAdapter(new EfStore.RootHeaders(roots), actor, rootJobHandle: store.RootJobHandle,
                    rootTimedJobClock: store.ReadRootTimedJobPublicationTimeAsync, rootHeldReplies: true,
                    supported: WorkflowContributions.Supported);
                var observed = DispatchProxy.Create<IWorkerStore, ServerRootParkOpeningChecks.ObservedCommit>();
                var proxy = (ServerRootParkOpeningChecks.ObservedCommit)observed;
                proxy.Store = store;
                proxy.Write = async (batch, commitToken) =>
                {
                    var result = await store.CommitAsync(batch, commitToken);
                    if (result.Landed)
                        foreach (var turn in batch.Turns)
                            if (turn.Row is { FoundationDispatchHeader: { } header } row) committed[header.Reference] = row;
                    return result;
                };
                var owner = new Worker(name, 0, observed, adapter, new WorkerOptions { Partitions = 1, Lease = Lease });
                var host = new DurableHost([owner]);
                await host.HeartbeatAsync(Lease, token);
                if (await host.ActivateAsync(0, token) == owner) return owner;
                await owner.DisposeAsync();
                throw new InvalidOperationException($"The {name} fixture owner did not take its partition.");
            }

            async Task<EfStore.RootImage> DriveAsync(Worker owner, ActorCore.ActorRef reference, long revision)
            {
                await owner.WokenAsync(null, token);
                while (owner.Owns)
                {
                    await owner.RunAsync(token);
                    if (await cold.ReadFirstRootAsync(scope.Tenant, reference.Id, token) is { } image && image.Revision >= revision) return image;
                    await Task.Delay(5, token);
                }
                throw new InvalidOperationException($"The fixture owner lost its partition before revision {revision} of {reference.Id}.");
            }

            Task<int> ReadPhysicalContentAsync(string actor) => server
                ? database.Database.SqlQuery<int>($"""
                    SELECT octet_length("State") + octet_length("Header") + coalesce(octet_length("StateWire"), 0) AS "Value"
                    FROM "elsa_engine_actor" WHERE "Id" = {actor}
                    """).SingleAsync(token)
                : database.Database.SqlQuery<int>($"""
                    SELECT length(CAST("State" AS BLOB)) + length(CAST("Header" AS BLOB)) + coalesce(length("StateWire"), 0) AS "Value"
                    FROM "elsa_engine_actor" WHERE "Id" = {actor}
                    """).SingleAsync(token);
        }
        finally { directory?.Delete(recursive: true); }
    }

    private static async Task<(Func<EngineDb>, ActorCore.IIngress, ActorCore.IActorReads)> OpenServerAsync(ActorCore.BoundScope scope, CancellationToken token)
    {
        var connection = ServerDatabase.Connection;
        var options = new DbContextOptionsBuilder<EngineDb>().UseServer(connection).Options;
        EngineDb Open() => ServerHosting.CreateContext(options, PublicActor.ActorType);
        await using var database = Open();
        Check(await ServerDatabase.IsEmptyAsync(database, token), "the fixture uses an empty database");
        var store = new EfStore(Open);
        await ProductStore.PrepareAsync(Open, token);
        var foundation = await ServerHosting.OpenFoundationWithOperatorsAsync(Open, PublicActor.ActorType,
            (caller, _, kind) => ReferenceEquals(caller, scope) && kind == ActorCore.Kinds.Terminate, cancellationToken: token);
        return (Open, foundation, foundation);
    }

    private static async Task<(Func<EngineDb>, ActorCore.IIngress, ActorCore.IActorReads)> OpenSqliteAsync(string path, ActorCore.BoundScope scope, CancellationToken token)
    {
        await ProductStore.InstallSqliteAsync(path, PublicActor.ActorType, token);
        var connection = new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString();
        var options = new DbContextOptionsBuilder<EngineDb>().UseSqlite(connection).Options;
        EngineDb Open() => new EngineDb(options);
        var ingress = await SqliteEmbeddedHosting.OpenFoundationWithOperatorsAsync(path, PublicActor.ActorType,
            (caller, _, kind) => ReferenceEquals(caller, scope) && kind == ActorCore.Kinds.Terminate, cancellationToken: token);
        return (Open, ingress, SqliteEmbeddedHosting.CreateFoundationReads(path));
    }

    private static int Version(EfStore.RootImage image) => Json.Read<JsonElement>(image.TypeData).GetProperty("Version").GetInt32();
    private static NativeState State(EfStore.RootImage image) => Json.Read<NativeState>(image.State!);

    private static void Check(bool pass, string description)
    {
        if (!pass) throw new InvalidOperationException(description);
        Console.WriteLine($"ok {description}");
    }
}
