using Elsa.Actors.Nodes;
using Elsa.Actors.Persistence.EntityFrameworkCore.Commits;
using Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;
using Elsa.Workflows.Engine.Persistence.Server;
using Elsa.Workflows.Engine.Persistence.Sqlite;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using ActorCore = Elsa.Actors.Core;
using static Elsa.Actors.Persistence.EntityFrameworkCore.Testing.AssignmentChecks;

namespace Elsa.Workflows.Engine.Model.Checks;

internal static class WorkerAssignmentAdmissionChecks
{
    internal static async Task<int> RunAsync(bool server, bool liveOwner = false, string? hostMode = null, bool renewal = false, int? cascadeJobs = null,
        int cascadeChildren = 1, bool authoredCascade = false, string cascadeCut = "normal", bool stagedCompletion = false)
    {
        // These steps wait for real leases, which takes almost a minute on SQL Server.
        using var budget = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        var token = budget.Token;
        var directory = server ? null : Directory.CreateTempSubdirectory("worker-assignment-");
        try
        {
            var databasePath = directory is null ? null : Path.Combine(directory.FullName, "assignments.db");
            var options = new DbContextOptionsBuilder<EngineDb>();
            if (server) options.UseServer(ServerDatabase.Connection);
            else options.UseSqlite(new SqliteConnectionStringBuilder { DataSource = databasePath! }.ToString());
            var checks = new AssignmentChecks();
            options.AddInterceptors(checks.Interceptors);
            var eventHost = new RootPublicEventHost(Kind);
            EngineDb Open() => new EngineDb(options.Options, eventHost);
            var partitions = hostMode is null ? 1 : 2;
            await using (var db = Open())
            {
                if (server && !await ServerDatabase.IsEmptyAsync(db, token)) throw new InvalidOperationException("The database must start empty.");
                await ProductStore.PrepareAsync(db, token, partitions);
            }
            return await checks.RunAsync(new Host(Open, databasePath, server), token, liveOwner, hostMode, renewal,
                cascadeJobs, cascadeChildren, authoredCascade, cascadeCut, stagedCompletion);
        }
        finally { directory?.Delete(recursive: true); }
    }

    private sealed class Host(Func<EngineDb> openStore, string? databasePath, bool server) : AssignmentHost(server)
    {
        private readonly RootAdmission _ingress = new(openStore, TimeSpan.FromMinutes(1));
        private readonly ActorCore.BoundScope _bound = Elsa.Actors.Hosting.EmbeddedActorTenant.Bind(Tenant);
        public override EngineDb Open() => openStore();
        public override Task<bool> WaiterAsync(ActorDb db, CancellationToken token) => ServerDatabase.HasWaitingSessionAsync((EngineDb)db, token);
        public override Task<FoundationReadCursor> CursorAsync(CancellationToken token) => _ingress.OpenJournalCursorAsync(token);

        public override async Task<ActorCore.ActorRef> StartAsync(string operation, StartSpec spec, CancellationToken token)
        {
            var reply = await _ingress.StartAsync(new(Tenant, operation, spec), token);
            return reply!.Actor!.Value;
        }

        public override async Task<ActorCore.Admission> SendAsync(ActorCore.ActorRef target, string operation, string kind,
            string? payload, CancellationToken token) => Server
            ? await new ServerRootIngress(_ingress, Kind, (_, _) => true, (_, _) => true).SendAsync(_bound, new ActorCore.Target.Ref(target),
                operation, kind, payload, cancellationToken: token)
            : (await _ingress.SendAsync(new(Tenant, target.Id, operation, kind, payload), token))!;

        public override async Task<ActorCore.Admission> OperateAsync(ActorCore.ActorRef target, string operation, string kind,
            string selection, CancellationToken token) => Server
            ? await SendAsync(target, operation, kind, Json.Write(new ActorCore.OperatorCommand(selection)), token)
            : (await _ingress.OperateAsync(new(Tenant, target.Id, operation, kind, selection), token))!;

        public override async Task<Func<string, string, Task<ActorCore.Admission>>> OpenOperatorsAsync(ActorCore.ActorRef target, CancellationToken token)
        {
            var api = await ServerHosting.OpenFoundationWithOperatorsAsync(Open, Kind, (tenant, actorRef, command) =>
                ReferenceEquals(tenant, _bound) && actorRef == target && command is ActorCore.Kinds.Suspend or ActorCore.Kinds.Resume,
                cancellationToken: token);
            return (operation, command) => api.SendAsync(_bound, new ActorCore.Target.Ref(target), operation, command, cancellationToken: token).AsTask();
        }

        public override async Task<RuntimeNode> StartNodeAsync(string node, ActorCore.IActorType actor, QualifiedWorkerResults results,
            LoopOptions loopOptions, CancellationToken token)
        {
            static void OwnerHung(string message) => throw new InvalidOperationException(message);
            if (Server)
            {
                var edge = ServerHosting.CreateRequests(Open, node, Kind);
                return await ServerHosting.StartAsync(Open, node, actor, OwnerHung,
                    loopOptions, token, onFault: null, replies: edge, workerResults: results);
            }
            var path = databasePath!;
            var requests = SqliteEmbeddedHosting.CreateRequests(path, node, Kind);
            return await SqliteEmbeddedHosting.StartFoundationAsync(path, node, actor, OwnerHung,
                loopOptions, token, onFault: null, requests, workerResults: results);
        }
    }
}
