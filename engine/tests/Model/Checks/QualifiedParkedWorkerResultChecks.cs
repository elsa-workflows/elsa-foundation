using Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;
using Elsa.Workflows.Engine.Persistence.Server;
using Elsa.Workflows.Engine.Persistence.Sqlite;
using Elsa.Actors.Nodes;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using ActorCore = Elsa.Actors.Core;
using Elsa.Actors.Persistence.EntityFrameworkCore.Commits;
using static Elsa.Actors.Persistence.EntityFrameworkCore.Testing.ParkedJobChecks;

namespace Elsa.Workflows.Engine.Model.Checks;

internal static class QualifiedParkedWorkerResultChecks
{
    internal static async Task<int> RunAsync(bool server, string scenario)
    {
        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = budget.Token;
        var directory = server ? null : Directory.CreateTempSubdirectory("profile148-park-");
        try
        {
            var path = directory is null ? null : Path.Combine(directory.FullName, "actor.db");
            var options = new DbContextOptionsBuilder<EngineDb>();
            if (server) options.UseServer(ServerDatabase.Connection);
            else options.UseSqlite(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());

            var eventHost = new RootPublicEventHost(Kind);
            EngineDb Open() => new EngineDb(options.Options, eventHost);
            await using (var db = Open())
            {
                if (server && !await ServerDatabase.IsEmptyAsync(db, token)) throw new InvalidOperationException("The database must start empty.");
                await ProductStore.PrepareAsync(db, token);
            }

            var admission = new RootAdmission(Open, TimeSpan.FromMinutes(1));
            var sqlite = new RootAdmission(Open, TimeSpan.FromMinutes(1));
            var scope = EmbeddedActorTenant.Bind(Tenant);
            var initial = new StartSpec(Kind, scenario);
            var target = (await (server ? admission : sqlite).StartAsync(new(Tenant, "start", initial), token))!.Actor!.Value;
            return await ParkedJobChecks.RunAsync(scenario, Open, StartAsync, scope, target, token);

            bool Authorize(ActorCore.BoundScope bound, ActorCore.ActorRef actor, string operation) =>
                bound.Tenant == Tenant && actor == target && operation == ActorCore.Kinds.Recover;

            async Task<(RuntimeNode Node, ActorCore.IIngress Ingress, ActorCore.IActorReads Reads)> StartAsync(
                string name, ActorCore.IActorType actor, QualifiedWorkerResults binding)
            {
                var loop = new LoopOptions { PollInterval = TimeSpan.FromMilliseconds(150), BalanceEvery = TimeSpan.FromMilliseconds(350) };
                static void Hung(string message) => throw new InvalidOperationException(message);
                if (server)
                {
                    var requests = ServerHosting.CreateRequests(Open, name, Kind);
                    var ingress = await ServerHosting.OpenFoundationWithOperatorsAsync(Open, Kind, Authorize, requests, cancellationToken: token);
                    var node = await ServerHosting.StartAsync(Open, name, actor, Hung, loop, token, onFault: null,
                        replies: requests, workerResults: binding);
                    return (node, ingress, ingress);
                }
                else
                {
                    var requests = SqliteEmbeddedHosting.CreateRequests(path!, name, Kind);
                    var ingress = await SqliteEmbeddedHosting.OpenFoundationWithOperatorsAsync(path!, Kind, Authorize, requests, token);
                    var node = await SqliteEmbeddedHosting.StartFoundationAsync(path!, name, actor, Hung, loop, token, null,
                        requests, workerResults: binding);
                    return (node, ingress, SqliteEmbeddedHosting.CreateFoundationReads(path!));
                }
            }
        }
        finally
        {
            directory?.Delete(recursive: true);
        }
    }
}
