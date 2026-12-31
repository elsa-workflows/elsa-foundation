using Elsa.Workflows.Engine.Testing;
using Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;
using Elsa.Workflows.Engine.Persistence.Server;
using Microsoft.EntityFrameworkCore;
using ActorCore = Elsa.Actors.Core;

namespace Elsa.Workflows.Engine.Model.Checks;

/// <summary>
/// A host whose owner finds more slow turns ready than fit in its lease. The host renews the lease only while the owner's passes
/// complete within it, so an owner that ran them all in one pass would lose them with the lease and begin them again without end.
/// </summary>
internal static class ServerSlowTurnsChecks
{
    private const string Node = "slow-turns";
    private static readonly TimeSpan Step = TimeSpan.FromMilliseconds(100);
    private static readonly int Starts = 3 * (int)(Defaults.Lease / Step);      // three leases of work

    internal static async Task<int> RunAsync()
    {
        using var deadline = new CancellationTokenSource();
        var token = deadline.Token;
        var actor = new SlowStepActor(Step);
        var options = new DbContextOptionsBuilder<EngineDb>().UseServer(ServerDatabase.Connection).Options;
        EngineDb Open() => ServerHosting.CreateContext(options, actor.Type);
        await using (var db = Open())
            if (!await ServerDatabase.IsEmptyAsync(db, token)) throw new InvalidOperationException("The check needs an empty database.");
        await ProductStore.PrepareAsync(Open, token);
        var requests = ServerHosting.CreateRequests(Open, Node, actor.Type);
        var ingress = await ServerHosting.OpenFoundationAsync(Open, actor.Type, requests, cancellationToken: token);

        // Stored before the owner starts, so that its first passes find them all ready.
        var tenant = ContractScopes.Bind("slow-turns");
        var start = new ActorCore.Target.Start(new(actor.Type, TypeData: "serve"));
        for (var index = 0; index < Starts; index++)
        {
            var admission = await ingress.SendAsync(tenant, start, "start-" + index, ActorCore.Kinds.Start, cancellationToken: token);
            if (admission.Outcome != ActorCore.AdmissionOutcome.Accepted) throw new InvalidOperationException($"Expected a start to be accepted, got {admission}.");
        }

        deadline.CancelAfter(TimeSpan.FromMinutes(3));      // for the owner's work alone
        await using var owner = await ServerHosting.StartAsync(Open, Node, actor, cause => throw new InvalidOperationException(cause),
            cancellationToken: token, requests: requests);
        try
        {
            while (await UndoneAsync() > 0) await Task.Delay(250, token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw new TimeoutException($"{await UndoneAsync()} of {Starts} starts were not finished when the check's time was up.");
        }
        Console.WriteLine($"ok an owner that finds {Starts} slow turns ready, more than fit in its lease, finishes them all");
        return 0;

        // Without the check's token: the report of a wait that ran out of time reads it too.
        async Task<int> UndoneAsync()
        {
            await using var db = Open();
            return await db.Messages.CountAsync(row => !row.Done);
        }
    }
}
