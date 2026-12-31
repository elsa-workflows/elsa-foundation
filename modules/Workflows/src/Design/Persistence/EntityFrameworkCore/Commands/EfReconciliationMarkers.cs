using Elsa.Persistence.Core.Contracts;
using Elsa.Workflows.Design.Persistence.Core.Constants;
using Elsa.Workflows.Design.Persistence.Core.Models;
using Elsa.Workflows.Design.Persistence.EntityFrameworkCore.Stores;
using Microsoft.EntityFrameworkCore;

namespace Elsa.Workflows.Design.Persistence.EntityFrameworkCore.Commands;

/// <summary>
/// Removes, in the transaction of a delete, the operation markers that the workflow reconciler wrote for what is deleted.
/// A source that still lists a definition imports it again under the same keys, and a surviving marker would replay
/// without writing a row, or conflict once the version that is imported again carries a new id.
/// </summary>
internal static class EfReconciliationMarkers
{
    private const int ProviderSafeKeyBatchSize = 200;

    /// <summary>Removes the markers of the definition itself and of each metadata write.</summary>
    public static async Task RetireDefinitionAsync(WorkflowsDesignDbContext db, IPersistenceAccessContextAccessor access, string definitionId, CancellationToken ct)
    {
        await RetireAsync(db, access, EfMaterializeWorkflowDefinitionCommand.OperationKind, [WorkflowReconciliationOperationKeys.Definition(definitionId)], ct);

        // Every metadata write has a key of its own, so they are found by the start their keys share. A substring
        // compare rather than LIKE: a provider that does not escape the pattern would read characters of the
        // definition id as wildcards or escapes, and could miss a marker.
        var writePrefix = WorkflowReconciliationOperationKeys.DefinitionMetadataWritePrefix(definitionId);
        var writes = await EfDesignSupport.Operations(db, EfDesignSupport.OperationTenant(access), EfSaveWorkflowDefinitionCommand.OperationKind)
            .Where(x => x.OperationKey.Substring(0, writePrefix.Length) == writePrefix)
            .ToListAsync(ct);
        db.Operations.RemoveRange(writes.Where(marker => marker.OperationKey.StartsWith(writePrefix, StringComparison.Ordinal)));
    }

    /// <summary>
    /// Removes the markers of each version's materialization, draft clone and draft discard (#6070), and the per-version
    /// metadata markers written before #2187.
    /// </summary>
    public static async Task RetireVersionsAsync(WorkflowsDesignDbContext db, IPersistenceAccessContextAccessor access, string definitionId,
        IReadOnlyCollection<string> versionSortKeys, CancellationToken ct)
    {
        await RetireAsync(db, access, EfMaterializeWorkflowDefinitionVersionCommand.OperationKind, versionSortKeys.Select(sortKey => WorkflowReconciliationOperationKeys.Version(definitionId, sortKey)), ct);
        await RetireAsync(db, access, EfSaveWorkflowDefinitionCommand.OperationKind, versionSortKeys.Select(sortKey => WorkflowReconciliationOperationKeys.LegacyDefinitionMetadata(definitionId, sortKey)), ct);
        await RetireAsync(db, access, EfCloneDraftFromVersionCommand.OperationKind, versionSortKeys.Select(sortKey => WorkflowReconciliationOperationKeys.DraftClone(definitionId, sortKey)), ct);
        await RetireAsync(db, access, EfDiscardDraftCommand.OperationKind, versionSortKeys.Select(sortKey => WorkflowReconciliationOperationKeys.DraftDiscard(definitionId, sortKey)), ct);
    }

    private static async Task RetireAsync(WorkflowsDesignDbContext db, IPersistenceAccessContextAccessor access, string operationKind,
        IEnumerable<DesignOperationKey> keys, CancellationToken ct)
    {
        var exactKeys = keys.Select(key => key.Value).ToHashSet(StringComparer.Ordinal);
        foreach (var keyHashes in exactKeys.Select(EfDesignSupport.LookupHash).Chunk(ProviderSafeKeyBatchSize))
        {
            var markers = await EfDesignSupport.Operations(db, EfDesignSupport.OperationTenant(access), operationKind)
                .Where(x => keyHashes.Contains(x.OperationKeyLookupHash))
                .ToListAsync(ct);
            // The hashes only narrow the read. The exact key decides, as it does when the writer resolves a marker.
            db.Operations.RemoveRange(markers.Where(marker => exactKeys.Contains(marker.OperationKey)));
        }
    }
}
