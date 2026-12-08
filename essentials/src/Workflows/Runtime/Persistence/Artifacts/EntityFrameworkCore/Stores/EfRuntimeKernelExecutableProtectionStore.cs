using Elsa.Persistence.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Persistence.Core.Models;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Entities;
using Microsoft.EntityFrameworkCore;
using static Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Stores.EfRuntimeOperationalStoreSupport;

namespace Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Stores;

/// <summary>Reads and releases superseded executable protection rows (#6350) of the selected persistence scope.</summary>
internal sealed class EfRuntimeKernelExecutableProtectionStore(RuntimeDbContext context, IPersistenceAccessContextAccessor access)
    : IRuntimeKernelExecutableProtectionStore
{
    public async ValueTask<(IReadOnlyList<(string ArtifactId, long Revision)> Items, string? Next)> ListReleasableAsync(
        PersistenceScope scope, DateTimeOffset supersededBefore, string? after, int limit, CancellationToken cancellationToken = default)
    {
        Bind(scope);
        RuntimeStorePageRequest.ValidateLimit(limit, nameof(limit));
        var (scopeHash, before) = (Hash(scope.Value), supersededBefore.UtcTicks);
        // Key order (the primary key), so a sweep reaches every row however long the presence read keeps earlier ones.
        var query = context.KernelExecutableProtections.AsNoTracking()
            .Where(row => row.ScopeKeyHash == scopeHash && row.ReleasedAtUtcTicks == null && row.SupersededAtUtcTicks != null &&
                          row.SupersededAtUtcTicks <= before);
        if (after is not null) query = query.Where(row => string.Compare(row.ArtifactIdHash, after) > 0);
        var rows = await query.OrderBy(row => row.ArtifactIdHash).Take(limit + 1).ToListAsync(cancellationToken);
        var page = rows.Take(limit).ToArray();
        return (page.Select(row => (Read(row, scope.Value), row.Revision)).ToArray(), rows.Count > limit ? page[^1].ArtifactIdHash : null);
    }

    public async ValueTask<bool> TryReleaseAsync(PersistenceScope scope, string artifactId, long revision,
        DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        Bind(scope);
        ArgumentException.ThrowIfNullOrEmpty(artifactId);
        var row = await EfRuntimeKernelExecutableProtections.StageFindAsync(context, scope.Value, artifactId, cancellationToken);
        if (row is not { SupersededAtUtcTicks: not null, ReleasedAtUtcTicks: null } || row.Revision != revision) return false;
        row.ReleasedAtUtcTicks = now.UtcTicks;
        EfRuntimeKernelExecutableProtections.Touch(context, row);
        try
        {
            // The Revision concurrency token refuses the write when an activation reopened the row since it was read.
            await context.SaveChangesAsync(cancellationToken);
            return true;
        }
        catch (DbUpdateConcurrencyException) { return false; }
        finally { context.ChangeTracker.Clear(); }
    }

    private static string Read(RuntimeKernelExecutableProtectionEntity row, string scope)
    {
        string artifactId;
        try { artifactId = Decode(row.ArtifactId); }
        catch (InvalidOperationException error) { throw Invalid(error); }
        if (row.ScopeKey != Encode(scope) || row.ArtifactIdHash != Hash(artifactId) || row.Revision <= 0) throw Invalid(null);
        return artifactId;

        static InvalidDataException Invalid(Exception? cause) =>
            new("The stored executable protection differs from its authoritative row envelope.", cause);
    }

    private void Bind(PersistenceScope scope)
    {
        if (!context.Database.IsRelational() || access.Current.RequireScope() != scope)
            throw new InvalidOperationException("Executable protections require the selected ordinary Runtime persistence scope.");
    }
}
