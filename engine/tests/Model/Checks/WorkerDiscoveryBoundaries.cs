using Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;
using Elsa.Workflows.Engine.Actors;
using static Elsa.Actors.Persistence.EntityFrameworkCore.Testing.DiscoveryChecks;
using Microsoft.EntityFrameworkCore;
using ActorCore = Elsa.Actors.Core;

namespace Elsa.Workflows.Engine.Model.Checks;

internal static class WorkerDiscoveryBoundaries
{
    internal static async Task<int> RunAsync(bool sparseSweep = false)
    {
        var partitions = sparseSweep ? 130 : 66;
        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(55));
        var token = budget.Token;
        var checks = new DiscoveryChecks(sparseSweep);
        var binding = ServerDatabase.Connection;
        var dbOptions = new DbContextOptionsBuilder<EngineDb>().UseServer(binding).AddInterceptors(checks.Interceptor).Options;
        var eventHost = new RootPublicEventHost(Kind);
        EngineDb Open() => new EngineDb(dbOptions, eventHost);
        await using (var db = Open())
        {
            if (!await ServerDatabase.IsEmptyAsync(db, token)) throw new InvalidOperationException("The database must start empty.");
            await ProductStore.PrepareAsync(db, token, partitions);
        }
        return await checks.RunAsync(Open, StartAsync, partitions, token);

        async Task StartAsync(int target, string data, RootAdmissionPressure pressure)
        {
            var ingress = new RootAdmission(Open, TimeSpan.FromMinutes(10), pressure);
            var spec = new StartSpec(Kind, data, Labels: StartLabels.Encode(new Dictionary<string, string> { ["executable"] = Kind }));
            var started = await ingress.StartProtectedAsync(new(Tenant, data, spec), Protect, token, token);
            if (started is not { Outcome: ActorCore.AdmissionOutcome.Accepted, Actor: not null } ||
                await ingress.ResolveAsync(Tenant, started.Actor.Value.Id, token) is not { } birth || new InstanceRef(birth.Id).Partition != target)
                throw new InvalidOperationException($"Protected fixture placement failed for scope {target}.");
        }

        static ValueTask<bool> Protect(PendingRootStart pending, CancellationToken _) =>
            ValueTask.FromResult(pending.Type == Kind && PendingRootStart.OwnsIssuance(pending.Issuance));
    }
}
