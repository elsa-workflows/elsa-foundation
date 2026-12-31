using System.Data;
using Elsa.PacedCalls.Core;
using Elsa.Persistence.Core.Contracts;
using Elsa.Persistence.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace Elsa.PacedCalls.Persistence.EntityFrameworkCore;

/// <summary>How the store and the backlog read and change the rows of one tenant.</summary>
internal abstract class EfPacedCallAccess<TContext>(IDbContextFactory<TContext> contexts, IPersistenceAccessContextAccessor access) where TContext : PacedCallsDbContext
{
    private static readonly EfWriteRetry Retry = new(EfWriteRetry.DefaultMaxAttempts, EfWriteConflict.UniqueKey | EfWriteConflict.Transient,
        attempt => TimeSpan.FromMilliseconds(Random.Shared.Next(5, 25) * attempt));

    protected string Tenant { get; } = access.Current.RequireScope().Value;

    /// <summary>Runs one step while no other host can change the gate or start, settle or end a call of this endpoint.</summary>
    protected async Task<T?> WithGateAsync<T>(TContext db, string endpoint, Func<EndpointGate, DateTimeOffset, Task<T>> step,
        CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);
        // An update that changes nothing locks the row on every database, without SQL of our own.
        await Gates(db, endpoint).ExecuteUpdateAsync(set => set.SetProperty(gate => gate.FailedTests, gate => gate.FailedTests), cancellationToken);
        if (await db.Gates.FindAsync([Tenant, endpoint], cancellationToken) is not { } gate) return default;

        var result = await step(gate, await EfDatabaseClock.NowAsync(db, cancellationToken));
        await db.SaveChangesAsync(cancellationToken);
        // A start that commits while the host shuts down would leave a call that looks sent.
        await transaction.CommitAsync(CancellationToken.None);
        return result;
    }

    protected async Task<T> RunAsync<T>(Func<TContext, Task<T>> operation, CancellationToken cancellationToken) =>
        await Retry.RunAsync(null, async () =>
        {
            await using var db = await contexts.CreateDbContextAsync(cancellationToken);
            return await operation(db);
        }, conflict => ValueTask.FromException<T>(conflict!), cancellationToken);

    protected IQueryable<EndpointGate> Gates(TContext db) => db.Gates.Where(gate => EF.Property<string>(gate, PacedCallsDbContext.TenantId) == Tenant);

    protected IQueryable<EndpointGate> Gates(TContext db, string endpoint) => Gates(db).Where(gate => gate.Endpoint == endpoint);

    protected IQueryable<PacedCall> Calls(TContext db) => db.Calls.Where(call => EF.Property<string>(call, PacedCallsDbContext.TenantId) == Tenant);

    protected async Task<PacedCall?> FindCallAsync(TContext db, string id, CancellationToken cancellationToken) =>
        await db.Calls.FindAsync([Tenant, id], cancellationToken);

    protected static void Update<T>(TContext db, T current, T updated) where T : class => db.Entry(current).CurrentValues.SetValues(updated);
}
