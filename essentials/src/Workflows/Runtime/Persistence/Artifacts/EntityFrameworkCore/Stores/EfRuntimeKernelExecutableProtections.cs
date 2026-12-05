using Elsa.Persistence.EntityFramework;
using Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Storage;
using static Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Stores.EfRuntimeOperationalStoreSupport;

namespace Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Stores;

/// <summary>
/// The executable protection rows of a persistence scope (#6350): the activation switch opens and supersedes them in its
/// commit, and the material retention roots read every row not yet released.
/// </summary>
internal static class EfRuntimeKernelExecutableProtections
{
    /// <summary>The scope's row for <paramref name="artifactId"/>, tracked in the caller's unit of work, or <see langword="null"/>.</summary>
    internal static async ValueTask<RuntimeKernelExecutableProtectionEntity?> StageFindAsync(RuntimeDbContext context, string scope,
        string artifactId, CancellationToken cancellationToken)
    {
        var row = await context.KernelExecutableProtections.FindAsync([Hash(scope), Hash(artifactId)], cancellationToken);
        if (row is not null && (row.ArtifactId != Encode(artifactId) || !Matches(row, scope)))
            throw Invalid();
        return row;
    }

    internal static RuntimeKernelExecutableProtectionEntity Create(RuntimeDbContext context, string scope, string artifactId, long nowTicks) => new()
    {
        ScopeKeyHash = Hash(scope), ArtifactIdHash = Hash(artifactId), ScopeKey = Encode(scope), ArtifactId = Encode(artifactId),
        ActivatedAtUtcTicks = nowTicks, Revision = 1,
        SchemaVersion = RuntimeSchemaWriteVersion.For(context, RuntimeKernelExecutableProtectionEfModule.SchemaFamily,
            RuntimeKernelExecutableProtectionEfModule.SchemaVersion)
    };

    /// <summary>Marks a changed row at the next revision, written at the family's write version.</summary>
    internal static void Touch(RuntimeDbContext context, RuntimeKernelExecutableProtectionEntity row)
    {
        row.SchemaVersion = RuntimeSchemaWriteVersion.For(context, RuntimeKernelExecutableProtectionEfModule.SchemaFamily,
            RuntimeKernelExecutableProtectionEfModule.SchemaVersion, row.SchemaVersion);
        row.Revision = checked(row.Revision + 1);
    }

    /// <summary>The artifact ids of the scope's rows not yet released, open and superseded alike.</summary>
    internal static async ValueTask<IReadOnlyCollection<string>> ReadUnreleasedArtifactIdsAsync(RuntimeDbContext context, string scope,
        CancellationToken cancellationToken)
    {
        var scopeHash = Hash(scope);
        var roots = new HashSet<string>(StringComparer.Ordinal);
        var rows = context.KernelExecutableProtections.AsNoTracking().Where(row => row.ScopeKeyHash == scopeHash && row.ReleasedAtUtcTicks == null);
        await foreach (var row in rows.AsAsyncEnumerable().WithCancellation(cancellationToken))
        {
            if (!Matches(row, scope)) throw Invalid();
            string artifactId;
            try { artifactId = Decode(row.ArtifactId); }
            catch (InvalidOperationException) { throw Invalid(); }
            if (row.ArtifactIdHash != Hash(artifactId)) throw Invalid();
            roots.Add(artifactId);
        }
        return roots;
    }

    /// <summary>
    /// Whether the scope's row for <paramref name="artifactId"/> is open (neither superseded nor released), read in the
    /// caller's transaction. With <paramref name="shareLock"/> (PostgreSQL) the row is share-locked through the commit, so
    /// no switch or release changes it before then.
    /// </summary>
    internal static async ValueTask<bool> IsOpenAsync(RuntimeDbContext context, string scope, string artifactId, bool shareLock,
        CancellationToken cancellationToken)
    {
        var (scopeHash, artifactHash) = (Hash(scope), Hash(artifactId));
        var rows = shareLock ? ShareLocked(context, scopeHash, artifactHash) : context.KernelExecutableProtections.AsNoTracking()
            .Where(row => row.ScopeKeyHash == scopeHash && row.ArtifactIdHash == artifactHash);
        var row = await rows.SingleOrDefaultAsync(cancellationToken);
        if (row is null) return false;
        if (row.ArtifactId != Encode(artifactId) || !Matches(row, scope)) throw Invalid();
        return row is { SupersededAtUtcTicks: null, ReleasedAtUtcTicks: null };
    }

    private static IQueryable<RuntimeKernelExecutableProtectionEntity> ShareLocked(RuntimeDbContext context, string scopeHash, string artifactHash)
    {
        var entity = context.Model.FindEntityType(typeof(RuntimeKernelExecutableProtectionEntity))!;
        var store = StoreObjectIdentifier.Table(entity.GetTableName()!, entity.GetSchema());
        var sql = context.GetService<ISqlGenerationHelper>();
        string Column(string property) => sql.DelimitIdentifier(entity.FindProperty(property)!.GetColumnName(store)!);
        return context.KernelExecutableProtections.FromSqlRaw(
            AdmissionRowLock.For(context).SelectLocked(sql.DelimitIdentifier(store.Name, store.Schema),
                $"{Column(nameof(RuntimeKernelExecutableProtectionEntity.ScopeKeyHash))} = {{0}} " +
                $"AND {Column(nameof(RuntimeKernelExecutableProtectionEntity.ArtifactIdHash))} = {{1}}", forUpdate: false),
            scopeHash, artifactHash).AsNoTracking();
    }

    private static bool Matches(RuntimeKernelExecutableProtectionEntity row, string scope) =>
        row.ScopeKey == Encode(scope) && row.ScopeKeyHash == Hash(scope) && row.Revision > 0 &&
        !EfSchemaVersion.NotReadable(RuntimeKernelExecutableProtectionEfModule.Chain, row.SchemaVersion);

    private static InvalidDataException Invalid() => new("The stored executable protection differs from its authoritative row envelope.");
}
