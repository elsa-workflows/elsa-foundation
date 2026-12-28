using Elsa.Locking.Core;
using Elsa.Persistence.Core.Contracts;
using Elsa.Primitives.Exceptions;
using Elsa.Workflows.Design.Persistence.Core.Constants;
using Elsa.Workflows.Design.Persistence.Core.Contracts;
using Elsa.Workflows.Design.Persistence.Core.Entities;
using Elsa.Workflows.Design.Persistence.Core.Exceptions;
using Elsa.Workflows.Design.Persistence.Core.Models;
using Elsa.Workflows.Design.Persistence.EntityFrameworkCore.Stores;
using Microsoft.EntityFrameworkCore;

namespace Elsa.Workflows.Design.Persistence.EntityFrameworkCore.Commands;

internal sealed class EfDeleteWorkflowDefinitionVersionCommand(WorkflowsDesignDbContext db, IPersistenceAccessContextAccessor access,
    IDesignAtomicWriter atomic, IDistributedLockProvider lockProvider, IWorkflowVersionDeletionGuard? guard = null) : EfDesignCommand(db, access, atomic), IDeleteWorkflowDefinitionVersionCommand
{
    private const string OperationKind = "workflow.version.delete.v1";

    public async Task Execute(DesignOperationKey key, string versionId, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(versionId);
        var definitionId = await Scoped(Db.Versions.AsNoTracking(), x => x.TenantId)
            .Where(x => x.IdLookupHash == EfDesignSupport.LookupHash(versionId))
            .Select(x => x.DefinitionId)
            .SingleOrDefaultAsync(ct);
        // Nothing to protect: an earlier call with this key deleted the version, and is repeated by this one.
        if (definitionId is null)
            await DeleteAsync(key, versionId, ct);
        else
            await lockProvider.RunUnderLockAsync(WorkflowDesignPersistenceLockKeys.DefinitionKey(definitionId), token => DeleteAsync(key, versionId, token), ct);
    }

    private Task<bool> DeleteAsync(DesignOperationKey key, string versionId, CancellationToken ct) =>
        Atomic.ExecuteAsync(key, OperationKind, new DeleteWorkflowDefinitionVersionRequestMaterial(versionId),
            [DesignPersistenceUnitNames.Versions, DesignPersistenceUnitNames.VersionLayouts], async token =>
            {
                var version = await Scoped(Db.Versions, x => x.TenantId)
                    .SingleOrDefaultAsync(x => x.IdLookupHash == EfDesignSupport.LookupHash(versionId), token)
                    ?? throw EntityNotFoundException.ForEntity(typeof(WorkflowDefinitionVersion), versionId);
                EfDesignSupport.EnsureExactIdentity(versionId, version.Id, "workflow definition version deletion lookup");

                // An older version never becomes the latest again, because the latest is never deleted.
                var isLatest = !await Scoped(Db.Versions.AsNoTracking(), x => x.TenantId).AnyAsync(
                    x => x.DefinitionIdLookupHash == version.DefinitionIdLookupHash && x.SemVerSortKey.CompareTo(version.SemVerSortKey) > 0, token);
                if (isLatest)
                    throw new WorkflowVersionInUseException(version.Id,
                        $"Version {version.Version} is the latest version of this workflow. You can delete it once there is a newer version.");
                if (guard is null)
                    throw new WorkflowVersionDeletionUnavailableException(version.Id);
                await guard.EnsureCanDeleteAsync(version, token);

                await EfReconciliationMarkers.RetireVersionsAsync(Db, Access, version.DefinitionId, [version.SemVerSortKey], token);
                Db.Versions.Remove(version);
                return true;
            }, ct);
}

internal sealed record DeleteWorkflowDefinitionVersionRequestMaterial(string VersionId);
