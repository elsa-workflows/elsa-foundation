using Elsa.Persistence.Core.Contracts;
using Elsa.Persistence.Core.Models;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Entities;
using Microsoft.EntityFrameworkCore;
using static Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Stores.RuntimePostCommitOutboxRow;

namespace Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Stores;

/// <summary>Hands accepted trigger requests to one deliverer at a time.</summary>
internal sealed class EfRuntimePostCommitOutboxStore(RuntimeDbContext context, IPersistenceAccessContextAccessor accessContextAccessor)
    : IRuntimePostCommitOutboxStore
{
    private const int ProviderPageSize = RuntimeStorePageRequest.MaximumLimit;

    internal bool Uses(RuntimeDbContext expected, PersistenceScope scope) =>
        ReferenceEquals(context, expected) && accessContextAccessor.Current.Scope == scope;

    public async ValueTask<IReadOnlyCollection<RuntimePostCommitOutboxClaim>> ClaimAsync(
        RuntimePostCommitOutboxClaimRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();
        var scope = EfRuntimeOperationalStoreSupport.RequireScope(accessContextAccessor);
        var scopeHash = EfRuntimeOperationalStoreSupport.Hash(scope);
        var nowTicks = request.Now.UtcTicks;
        var due = context.RuntimePostCommitOutbox
            .Where(row => row.ScopeKeyHash == scopeHash && row.ClaimableIsEligible && row.ClaimableAtUtcTicks <= nowTicks);
        if (request.OutboxItemId is { } outboxItemId)
        {
            var id = RowId(scope, outboxItemId);
            due = due.Where(row => row.Id == id);
        }
        var candidates = await due
            .OrderBy(row => row.ClaimableAtUtcTicks)
            .ThenBy(row => row.RecordedAtUtcTicks)
            .ThenBy(row => row.Id)
            .Take(Math.Min(request.Limit, ProviderPageSize))
            .ToArrayAsync(cancellationToken);
        // Every row is read before the first claim is written, so a corrupt one leaves no claim behind that nobody holds.
        var items = Array.ConvertAll(candidates, row => ReadChecked(row, scope));
        var claims = new List<RuntimePostCommitOutboxClaim>(candidates.Length);
        foreach (var (row, item) in candidates.Zip(items))
        {
            cancellationToken.ThrowIfCancellationRequested();
            // This context may still track the row as it was before a peer changed it.
            if (!RuntimePostCommitOutboxClaimTransitions.CanClaim(item, request)) continue;
            var claim = RuntimePostCommitOutboxClaimTransitions.Claim(item, request);
            // Losing this race means another deliverer took the item first. Nothing is owed here.
            if (await TryWriteAsync(row, claim.Item, scope, cancellationToken))
                claims.Add(claim);
        }

        return claims;
    }

    public async ValueTask<RuntimePostCommitOutboxClaim?> RenewClaimAsync(
        RuntimePostCommitOutboxClaim claim,
        DateTimeOffset now,
        TimeSpan visibilityTimeout,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(claim);
        cancellationToken.ThrowIfCancellationRequested();
        var scope = EfRuntimeOperationalStoreSupport.RequireScope(accessContextAccessor);
        var row = await LoadAsync(scope, claim.OutboxItemId, tracking: true, cancellationToken);
        if (row is null)
            return null;
        var renewed = RuntimePostCommitOutboxClaimTransitions.Renew(ReadChecked(row, scope, claim.OutboxItemId), claim, now, visibilityTimeout);
        // The row can still be tracked from the claim, so a peer that took the lapsed item over may only show here, on
        // the revision. That is the point of renewing: report the claim gone and write nothing.
        return renewed is not null && await TryWriteAsync(row, renewed.Item, scope, cancellationToken) ? renewed : null;
    }

    public async ValueTask CompleteClaimAsync(
        RuntimePostCommitOutboxClaim claim,
        RuntimePostCommitOutboxDeliveryResult result,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(claim);
        ArgumentNullException.ThrowIfNull(result);
        cancellationToken.ThrowIfCancellationRequested();
        var scope = EfRuntimeOperationalStoreSupport.RequireScope(accessContextAccessor);
        var row = await LoadAsync(scope, claim.OutboxItemId, tracking: true, cancellationToken)
                  ?? throw new InvalidOperationException($"Post-commit outbox item '{claim.OutboxItemId}' was not found.");
        var completed = RuntimePostCommitOutboxClaimTransitions.Complete(ReadChecked(row, scope, claim.OutboxItemId), claim, result);
        try
        {
            if (await TryWriteAsync(row, completed, scope, cancellationToken))
                return;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // The write may have committed although its acknowledgement was lost.
            var saved = await LoadAsync(scope, claim.OutboxItemId, tracking: false, cancellationToken);
            if (saved is not null && ReadChecked(saved, scope, claim.OutboxItemId).IsEquivalentTo(completed))
                return;
            throw;
        }

        // The check above ran against the row this context tracked, which can predate a peer's claim. Checking the row as
        // it is now reports the lost claim with the same exception an early detection raises.
        var latest = await LoadAsync(scope, claim.OutboxItemId, tracking: false, cancellationToken);
        if (latest is not null)
            _ = RuntimePostCommitOutboxClaimTransitions.Complete(ReadChecked(latest, scope, claim.OutboxItemId), claim, result);
        throw new InvalidOperationException(
            $"Post-commit outbox item '{claim.OutboxItemId}' changed while its claim still holds; nothing was written, " +
            "and the item is delivered again once the claim expires.");
    }

    private Task<RuntimePostCommitOutboxEntity?> LoadAsync(string scope, string outboxItemId, bool tracking, CancellationToken cancellationToken)
    {
        var id = RowId(scope, outboxItemId);
        var query = context.RuntimePostCommitOutbox.Where(row => row.Id == id);
        return (tracking ? query : query.AsNoTracking()).SingleOrDefaultAsync(cancellationToken);
    }

    /// <summary>Returns <see langword="false"/>, having written nothing, when another writer changed the row first.</summary>
    private async ValueTask<bool> TryWriteAsync(RuntimePostCommitOutboxEntity row, RuntimePostCommitOutboxItem item, string scope, CancellationToken cancellationToken)
    {
        Copy(row, item, scope, checked(row.Revision + 1), RuntimeSchemaWriteVersion.Outbox(context));
        try
        {
            await context.SaveChangesAsync(cancellationToken);
            return true;
        }
        catch (Exception exception)
        {
            // A failed write must not stay behind in the scoped context for a later operation.
            context.Entry(row).State = EntityState.Detached;
            if (exception is DbUpdateConcurrencyException) return false;
            throw;
        }
    }
}
