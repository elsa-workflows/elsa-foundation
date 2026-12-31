using Microsoft.EntityFrameworkCore;

namespace Elsa.Actors.Persistence.EntityFrameworkCore.Commits;

public abstract partial class ActorDb
{
    protected internal virtual (byte[]? First, byte[]? Second) ListKeys(KeyValuePair<string, string>[] labels) => default;

    protected internal virtual Task StageChildrenAsync(DbContext context, string tenant, string parent, IEnumerable<string> children,
        CancellationToken token) => Task.CompletedTask;

    protected internal virtual Task DeleteJournalProjectionAsync(DbContext context, string[] ids, CancellationToken token) => Task.CompletedTask;

    protected IQueryable<T> JournalProjectionRows<T>(DbContext context, string[] ids) where T : class =>
        EngineDialect.For(this).OfWorkflows<T>(context, ids);

    protected internal virtual Task DeleteContributionsAsync(DbContext context, string tenant, string[] references, CancellationToken token) =>
        Task.CompletedTask;

    protected internal virtual Task RetireReferencesAsync(DbContext context, string[] references, CancellationToken token) => Task.CompletedTask;

    protected internal virtual Task DeleteExpiredAsync(DbContext context, string[] references, CancellationToken token) => Task.CompletedTask;

    protected internal sealed class RetentionHold
    {
        public required string Tenant { get; init; }
        public required string Reference { get; init; }
    }

    protected internal virtual IQueryable<RetentionHold>? RetentionHolds(DbContext context) => null;
    protected internal virtual IQueryable<string>? RetainedReferences(DbContext context) => null;
}
