using System.Linq.Expressions;
using Elsa.PacedCalls.Core;
using Elsa.Persistence.Core.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Elsa.PacedCalls.Persistence.EntityFrameworkCore;

internal sealed class EfPacedCallBacklog<TContext>(IDbContextFactory<TContext> contexts, IPersistenceAccessContextAccessor access)
    : EfPacedCallAccess<TContext>(contexts, access), IPacedCallBacklog where TContext : PacedCallsDbContext
{
    private static readonly Expression<Func<PacedCall, WaitingCall>> ToView = call =>
        new(call.Id, call.Endpoint, call.RunId, call.CreatedAt, call.ExpiresAt, call.DueAt, call.Attempt, call.MayHaveArrived, call.Reason);
    private static readonly Func<PacedCall, WaitingCall> View = ToView.Compile();

    public Task<IReadOnlyList<EndpointBacklog>> GetEndpointsAsync(CancellationToken cancellationToken = default) =>
        RunAsync<IReadOnlyList<EndpointBacklog>>(async db =>
        {
            var gates = await Gates(db).AsNoTracking().ToListAsync(cancellationToken);
            // Grouped by status too, which is the order of the index. Otherwise MySQL reads every row with its request.
            var held = await Calls(db).Where(call => call.Status != PacedCallStatus.Done).GroupBy(call => new { call.Status, call.Endpoint })
                .Select(calls => new { calls.Key.Status, calls.Key.Endpoint, Count = calls.Count(), OldestAt = calls.Min(call => call.CreatedAt) })
                .ToListAsync(cancellationToken);
            return gates.OrderBy(gate => gate.Endpoint, StringComparer.Ordinal).Select(gate =>
            {
                var calls = held.Where(group => group.Endpoint == gate.Endpoint).ToList();
                return new EndpointBacklog(gate.Endpoint, gate.ClosedAt, gate.PausedAt, Count(PacedCallStatus.Waiting), Count(PacedCallStatus.UnderWay),
                    calls.Min(group => (DateTimeOffset?)group.OldestAt));

                int Count(PacedCallStatus status) => calls.SingleOrDefault(group => group.Status == status)?.Count ?? 0;
            }).ToList();
        }, cancellationToken);

    public Task<IReadOnlyList<WaitingCall>?> GetWaitingAsync(string endpoint, int count, WaitingCallPosition? after = null, CancellationToken cancellationToken = default) =>
        RunAsync<IReadOnlyList<WaitingCall>?>(async db =>
        {
            var calls = Calls(db).Where(call => call.Status == PacedCallStatus.Waiting && call.Endpoint == endpoint);
            if (after is not null)
                calls = calls.Where(call => call.DueAt > after.DueAt || call.DueAt == after.DueAt && string.Compare(call.Id, after.Id) > 0);
            var page = await calls.OrderBy(call => call.DueAt).ThenBy(call => call.Id).Take(count).Select(ToView).ToListAsync(cancellationToken);
            return page.Count > 0 || await Gates(db, endpoint).AnyAsync(cancellationToken) ? page : null;
        }, cancellationToken);

    public Task<bool> PauseAsync(string endpoint, CancellationToken cancellationToken = default) =>
        ChangeGateAsync(endpoint, (gate, now) => gate with { PausedAt = gate.PausedAt ?? now }, cancellationToken);

    public Task<bool> ResumeAsync(string endpoint, CancellationToken cancellationToken = default) =>
        ChangeGateAsync(endpoint, (gate, _) => gate with { PausedAt = null }, cancellationToken);

    public Task<CallChange> RetryNowAsync(string callId, CancellationToken cancellationToken = default) =>
        ChangeCallAsync(callId, (call, now) => call.RetryNow(now), cancellationToken);

    public Task<CallChange> RejectAsync(string callId, string reason, CancellationToken cancellationToken = default) =>
        ChangeCallAsync(callId, (call, now) => call.Reject(reason, now), cancellationToken);

    private Task<bool> ChangeGateAsync(string endpoint, Func<EndpointGate, DateTimeOffset, EndpointGate> change, CancellationToken cancellationToken) =>
        RunAsync(db => WithGateAsync(db, endpoint, (gate, now) =>
        {
            Update(db, gate, change(gate, now));
            return Task.FromResult(true);
        }, cancellationToken), cancellationToken);

    private Task<CallChange> ChangeCallAsync(string callId, Func<PacedCall, DateTimeOffset, PacedCall> change, CancellationToken cancellationToken) =>
        RunAsync(async db =>
        {
            if (await Calls(db).Where(call => call.Id == callId).Select(call => call.Endpoint).FirstOrDefaultAsync(cancellationToken) is not { } endpoint)
                return CallChange.NotFound;
            return await WithGateAsync(db, endpoint, async (_, now) =>
            {
                if (await FindCallAsync(db, callId, cancellationToken) is not { } call) return CallChange.NotFound;
                if (call.Status != PacedCallStatus.Waiting) return CallChange.NotWaiting;
                var before = View(call);
                Update(db, call, change(call, now));
                return CallChange.Changed(before);
            }, cancellationToken) ?? CallChange.NotFound;
        }, cancellationToken);
}
