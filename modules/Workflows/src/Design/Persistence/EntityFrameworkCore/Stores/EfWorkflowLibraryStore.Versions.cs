using System.Linq.Expressions;
using Elsa.Persistence.EntityFrameworkCore;
using Elsa.Workflows.Design.Persistence.Core.Entities;
using Elsa.Workflows.Design.Persistence.Core.Models;
using Microsoft.EntityFrameworkCore;

namespace Elsa.Workflows.Design.Persistence.EntityFrameworkCore.Stores;

internal sealed partial class EfWorkflowLibraryStore
{
    public Task<IReadOnlyDictionary<string, WorkflowDefinitionVersionProjection>> GetVersionsAsync(IReadOnlyList<string> versionIds,
        CancellationToken cancellationToken = default) =>
        EfDesignSupport.ReadAsync("reading workflow versions", () => GetVersionsCoreAsync(versionIds, cancellationToken));

    private async Task<IReadOnlyDictionary<string, WorkflowDefinitionVersionProjection>> GetVersionsCoreAsync(IReadOnlyList<string> versionIds,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(versionIds);
        if (versionIds.Count > 100 || versionIds.Any(string.IsNullOrWhiteSpace) || versionIds.Any(id => id.Length > 128))
            throw new ArgumentException("Select at most 100 nonblank workflow version identities.");
        if (versionIds.Count == 0) return new Dictionary<string, WorkflowDefinitionVersionProjection>(StringComparer.Ordinal);
        var distinct = versionIds.Distinct(StringComparer.Ordinal).ToArray();
        var hashes = distinct.Select(EfDesignSupport.LookupHash).ToArray();
        var versions = Scoped(db.Versions).AsNoTracking().Where(row => hashes.Contains(row.IdLookupHash));
        var rows = await versions.Select(row => new { row.Id, row.Version }).ToArrayAsync(cancellationToken);
        if (rows.Any(row => !distinct.Contains(row.Id, StringComparer.Ordinal)))
            throw new InvalidOperationException("A workflow version lookup returned a different physical identity.");
        var equalToDraft = await EqualToDraftAsync(versions, cancellationToken);
        return rows.ToDictionary(row => row.Id, row => new WorkflowDefinitionVersionProjection(row.Id, row.Version, equalToDraft.Contains(row.Id)), StringComparer.Ordinal);
    }

    /// <summary>The versions that hold the same workflow as the current draft. The database compares them, so that no workflow is loaded.</summary>
    private async Task<IReadOnlySet<string>> EqualToDraftAsync(IQueryable<WorkflowDefinitionVersion> versions, CancellationToken cancellationToken)
    {
        var drafts = CurrentDraftsFirst;
        // By default SQL Server and MySQL ignore a difference in case. A query takes a collation only as a constant.
        Expression<Func<VersionAndDraft, bool>> equal = db.Database.ProviderName switch
        {
            EfProviderNames.SqlServer => row => EF.Functions.Collate(row.VersionContent, EfOrdinalCollation.SqlServer) == row.DraftContent,
            EfProviderNames.MySql => row => EF.Functions.Collate(row.VersionContent, EfOrdinalCollation.MySql) == row.DraftContent,
            _ => row => row.VersionContent == row.DraftContent
        };
        var ids = await versions.Select(version => new VersionAndDraft
        {
            VersionId = version.Id,
            VersionContent = version.StateSource,
            DraftContent = drafts.Where(draft => draft.WorkflowDefinitionIdLookupHash == version.DefinitionIdLookupHash)
                .Select(draft => draft.Source!.Content).FirstOrDefault()
        }).Where(row => row.DraftContent != null).Where(equal).Select(row => row.VersionId).ToArrayAsync(cancellationToken);
        return ids.ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>The first draft of a definition in this order is its current one.</summary>
    private IQueryable<WorkflowDefinitionDraft> CurrentDraftsFirst => Scoped(db.Drafts).AsNoTracking()
        .OrderByDescending(draft => EF.Property<long>(draft, "LibraryModifiedTicks"))
        .ThenByDescending(draft => EF.Property<long>(draft, "LibraryCreatedTicks"))
        .ThenByDescending(draft => EF.Property<string>(draft, "LibraryIdentitySortKey"));

    private sealed class VersionAndDraft
    {
        public string VersionId { get; init; } = "";
        public string? VersionContent { get; init; }
        public string? DraftContent { get; init; }
    }
}
