using Elsa.PacedCalls.Core;
using Elsa.Persistence.Core.Contracts;
using Elsa.Persistence.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace Elsa.PacedCalls.Persistence.EntityFrameworkCore;

/// <summary>
/// Locks the row of the endpoint's gate for every step that changes the gate, or starts, settles or ends a call. That makes the hosts take turns, so
/// the limits hold however many hosts there are. All times come from the database clock, read after the lock is held.
/// </summary>
internal sealed class EfPacedCallStore<TContext>(IDbContextFactory<TContext> contexts, IPersistenceAccessContextAccessor access,
    IPacingRule pacing, IRetryRule retries) : EfPacedCallAccess<TContext>(contexts, access), IPacedCallStore where TContext : PacedCallsDbContext
{
    private const int CleanUpBatch = 100;

    public Task<bool> AddAsync(NewPacedCall call, PacedEndpoint endpoint, CancellationToken cancellationToken = default) =>
        RunAsync(async db =>
        {
            if (await FindCallAsync(db, call.Id, cancellationToken) is not null) return false;
            var now = await EfDatabaseClock.NowAsync(db, cancellationToken);
            if (await db.Gates.FindAsync([Tenant, endpoint.Name], cancellationToken) is null)
                Insert(db, EndpointGate.Open(endpoint, now));
            Insert(db, new PacedCall
            {
                Id = call.Id, Endpoint = endpoint.Name, RunId = call.RunId, WaitId = call.WaitId, Request = call.Request,
                CreatedAt = now, DueAt = now, ExpiresAt = now + endpoint.MaxAge
            });
            await db.SaveChangesAsync(cancellationToken);
            return true;
        }, cancellationToken);

    public Task<PacedCall?> StartNextAsync(PacedEndpoint endpoint, CancellationToken cancellationToken = default) =>
        RunAsync(async db =>
        {
            // Hosts ask all the time, mostly for nothing, so the lock waits until there is something to start.
            if (!await Due(await EfDatabaseClock.NowAsync(db, cancellationToken)).AnyAsync(cancellationToken)) return null;
            return await WithGateAsync(db, endpoint.Name, async (gate, now) =>
            {
                if (gate.PausedAt is not null) return null;
                var underWay = await CountUnderWayAsync(db, endpoint, cancellationToken);
                if (pacing.TryStart(gate, underWay, endpoint, now) is not { } nextGate) return null;
                if (await Due(now).OrderBy(call => call.DueAt).ThenBy(call => call.Id).FirstOrDefaultAsync(cancellationToken) is not { } next)
                    return null;
                var started = next.Start(endpoint, gate.IsClosed, now);
                Update(db, gate, nextGate);
                Update(db, next, started);
                return started;
            }, cancellationToken);

            // ExpireAsync and CleanUpAsync end the calls that may not be sent anymore.
            IQueryable<PacedCall> Due(DateTimeOffset now) => Calls(db, endpoint).Where(call =>
                call.Status == PacedCallStatus.Waiting && call.DueAt <= now && call.ExpiresAt > now && (endpoint.CanRepeat || !call.MayHaveArrived));
        }, cancellationToken);

    public Task<PacedCall?> SettleAsync(PacedCall started, CallResult result, PacedEndpoint endpoint, CancellationToken cancellationToken = default) =>
        RunAsync(db => WithGateAsync<PacedCall?>(db, endpoint.Name, async (gate, now) =>
        {
            if (await FindCallAsync(db, started.Id, cancellationToken) is not { } call || !call.CanSettle(started.Attempt, result)) return null;
            var settled = call.Settle(result, endpoint, retries, now);
            Update(db, call, settled);
            Update(db, gate, pacing.Settle(gate, result, started.IsTest, endpoint, now));
            return settled;
        }, cancellationToken), cancellationToken);

    public Task<DateTimeOffset?> StartHealthCheckAsync(PacedEndpoint endpoint, CancellationToken cancellationToken = default) =>
        RunAsync(async db =>
        {
            var now = await EfDatabaseClock.NowAsync(db, cancellationToken);
            if (!await Gates(db, endpoint.Name).AnyAsync(gate => gate.ClosedAt != null && gate.PausedAt == null && gate.NextStartAt <= now, cancellationToken)) return null;
            return await WithGateAsync<DateTimeOffset?>(db, endpoint.Name, async (gate, lockedAt) =>
            {
                if (gate.PausedAt is not null) return null;
                if (pacing.TryStartHealthCheck(gate, await CountUnderWayAsync(db, endpoint, cancellationToken), endpoint, lockedAt) is not { } next) return null;
                Update(db, gate, next);
                return next.NextStartAt;
            }, cancellationToken);
        }, cancellationToken);

    public Task SettleHealthCheckAsync(PacedEndpoint endpoint, DateTimeOffset turn, bool isUp, CancellationToken cancellationToken = default) =>
        RunAsync(db => WithGateAsync(db, endpoint.Name, (gate, now) =>
        {
            var hasTurn = gate.IsClosed && gate.NextStartAt == turn && now < turn;
            if (hasTurn) Update(db, gate, pacing.SettleHealthCheck(gate, isUp, endpoint, now));
            return Task.FromResult(hasTurn);
        }, cancellationToken), cancellationToken);

    public Task<int> CleanUpAsync(PacedEndpoint endpoint, CancellationToken cancellationToken = default) =>
        RunAsync(async db =>
        {
            if (!await Overdue(await EfDatabaseClock.NowAsync(db, cancellationToken)).AnyAsync(cancellationToken)) return 0;
            return await WithGateAsync(db, endpoint.Name, async (_, now) =>
            {
                var overdue = await Overdue(now).OrderBy(call => call.CreatedAt).Take(CleanUpBatch).ToListAsync(cancellationToken);
                foreach (var call in overdue)
                    Update(db, call, call.Status == PacedCallStatus.UnderWay
                        ? call.Settle(CallResult.Unknown("The host stopped before it could report a result."), endpoint, retries, now)
                        : call.StopWaiting(now));
                return overdue.Count;
            }, cancellationToken);

            IQueryable<PacedCall> Overdue(DateTimeOffset now) => Calls(db, endpoint).Where(call =>
                call.Status == PacedCallStatus.UnderWay && call.SlotUntil <= now ||
                call.Status == PacedCallStatus.Waiting && !endpoint.CanRepeat && call.MayHaveArrived);
        }, cancellationToken);

    public Task<int> ExpireAsync(CancellationToken cancellationToken = default) =>
        RunAsync(async db =>
        {
            var endpoint = await Expired(await EfDatabaseClock.NowAsync(db, cancellationToken)).Select(call => call.Endpoint).FirstOrDefaultAsync(cancellationToken);
            if (endpoint is null) return 0;
            return await WithGateAsync(db, endpoint, async (_, now) =>
            {
                var expired = await Expired(now).Where(call => call.Endpoint == endpoint).OrderBy(call => call.ExpiresAt).Take(CleanUpBatch).ToListAsync(cancellationToken);
                foreach (var call in expired) Update(db, call, call.Expire(now));
                return expired.Count;
            }, cancellationToken);

            // A call under way keeps its place until its host must have stopped.
            IQueryable<PacedCall> Expired(DateTimeOffset now) => Calls(db).Where(call => call.ExpiresAt <= now &&
                (call.Status == PacedCallStatus.Waiting || call.Status == PacedCallStatus.UnderWay && call.SlotUntil <= now));
        }, cancellationToken);

    public Task<IReadOnlyList<PacedCall>> TakeFinishedAsync(int count, CancellationToken cancellationToken = default) =>
        RunAsync<IReadOnlyList<PacedCall>>(async db =>
        {
            var now = await EfDatabaseClock.NowAsync(db, cancellationToken);
            var due = await Calls(db).AsNoTracking().Where(call => call.Status == PacedCallStatus.Done && call.DueAt <= now)
                .OrderBy(call => call.DueAt).Take(count).ToListAsync(cancellationToken);
            var taken = new List<PacedCall>();
            foreach (var call in due)
                if (await Calls(db).Where(row => row.Id == call.Id && row.DueAt == call.DueAt)
                        .ExecuteUpdateAsync(set => set.SetProperty(row => row.DueAt, now + PacedCall.HandBackInterval), cancellationToken) == 1)
                    taken.Add(call);
            return taken;
        }, cancellationToken);

    public Task RemoveAsync(PacedCall call, CancellationToken cancellationToken = default) =>
        RunAsync(db => Calls(db).Where(row => row.Id == call.Id && row.Attempt == call.Attempt && row.Status == call.Status)
            .ExecuteDeleteAsync(cancellationToken), cancellationToken);

    public Task<PacedCall?> FindAsync(string id, CancellationToken cancellationToken = default) =>
        RunAsync(db => FindCallAsync(db, id, cancellationToken), cancellationToken);

    private IQueryable<PacedCall> Calls(TContext db, PacedEndpoint endpoint) => Calls(db).Where(call => call.Endpoint == endpoint.Name);

    private Task<int> CountUnderWayAsync(TContext db, PacedEndpoint endpoint, CancellationToken cancellationToken) =>
        Calls(db, endpoint).CountAsync(call => call.Status == PacedCallStatus.UnderWay, cancellationToken);

    private void Insert<T>(TContext db, T row) where T : class
    {
        var entry = db.Entry(row);
        entry.Property(PacedCallsDbContext.TenantId).CurrentValue = Tenant;
        entry.State = EntityState.Added;
    }
}
