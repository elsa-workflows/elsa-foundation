using Elsa.Workflows.Design.Persistence.Core.Models;
using Elsa.Workflows.Design.Persistence.Core.Stores;
using Elsa.Workflows.Design.Persistence.Core.Entities;
using Elsa.Persistence.Core.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Elsa.Workflows.Design.Persistence.EntityFrameworkCore.Stores;

internal sealed class EfWorkflowDefinitionListProjectionStore(WorkflowsDesignDbContext db, IPersistenceAccessContextAccessor access) : IWorkflowDefinitionListProjectionStore
{
    public async Task<IReadOnlyList<WorkflowDefinitionListProjection>> ListByDefinitionIdsAsync(IReadOnlyCollection<string> ids, CancellationToken cancellationToken = default)
    {
        var distinct = ids
            .GroupBy(EfDesignSupport.SearchKey, StringComparer.Ordinal)
            .Select(group => group.First())
            .ToArray();
        if (distinct.Length == 0) return [];
        var folded = distinct.Select(id => EfDesignSupport.LookupHash(EfDesignSupport.SearchKey(id))).ToArray();
        var drafts = new List<WorkflowDefinitionDraft>();
        var versions = new List<WorkflowDefinitionVersion>();
        foreach (var batch in folded.Chunk(200))
        {
            cancellationToken.ThrowIfCancellationRequested();
            drafts.AddRange(await EfDesignSupport.ReadAsync("reading workflow draft projections", () => EfDesignSupport.InScope(db.Drafts, access, x => x.TenantId)
                .Where(x => batch.Contains(x.WorkflowDefinitionIdLookupHash))
                .ToListAsync(cancellationToken)));
            versions.AddRange(await EfDesignSupport.ReadAsync("reading workflow version projections", () => EfDesignSupport.InScope(db.Versions, access, x => x.TenantId)
                .Where(x => batch.Contains(x.DefinitionIdLookupHash))
                .ToListAsync(cancellationToken)));
        }

        foreach (var candidate in drafts)
        {
            EfDesignSupport.EnsurePhysicalScope(db, candidate, "workflow draft projection lookup");
            EfDesignSupport.EnsureDefinitionIdentityInSet(distinct, candidate.WorkflowDefinitionId, "workflow draft projection lookup");
        }
        foreach (var candidate in versions)
        {
            EfDesignSupport.EnsurePhysicalScope(db, candidate, "workflow version projection lookup");
            EfDesignSupport.EnsureDefinitionIdentityInSet(distinct, candidate.DefinitionId, "workflow version projection lookup");
        }
        EnsureSinglePhysicalScope(drafts, versions);

        var latestDrafts = drafts
            .GroupBy(x => EfDesignSupport.LookupHash(EfDesignSupport.SearchKey(x.WorkflowDefinitionId)), StringComparer.Ordinal)
            .ToDictionary(
                group => group.Key,
                group => group.OrderByDescending(x => x.LastModifiedAt)
                    .ThenByDescending(x => x.CreatedAt)
                    .ThenByDescending(x => x.Id, StringComparer.Ordinal)
                    .First(),
                StringComparer.Ordinal);
        var definitionVersions = versions
            .GroupBy(x => EfDesignSupport.LookupHash(EfDesignSupport.SearchKey(x.DefinitionId)), StringComparer.Ordinal)
            .ToDictionary(
                group => group.Key,
                group => group.OrderByDescending(x => x.SemVerSortKey, StringComparer.Ordinal)
                    .ThenByDescending(x => x.Id, StringComparer.Ordinal)
                    .ToArray(),
                StringComparer.Ordinal);

        return distinct.Select(id =>
        {
            var key = EfDesignSupport.LookupHash(EfDesignSupport.SearchKey(id));
            latestDrafts.TryGetValue(key, out var draft);
            definitionVersions.TryGetValue(key, out var rows);
            var latest = rows?.FirstOrDefault();
            var draftSourceVersion = draft?.SourceVersionId is { } sourceVersionId
                ? rows?.FirstOrDefault(version => StringComparer.Ordinal.Equals(version.Id, sourceVersionId))
                : null;
            return new WorkflowDefinitionListProjection(
                id,
                draft?.Id,
                latest?.Id,
                latest?.Version,
                rows?.Length ?? 0,
                draft?.SourceVersionId,
                draftSourceVersion?.Version,
                rows?.Select(version => new WorkflowDefinitionVersionProjection(version.Id, version.Version,
                    draft is not null && StringComparer.Ordinal.Equals(version.StateSource, draft.StateSource))).ToArray() ?? []);
        }).ToArray();
    }

    private static void EnsureSinglePhysicalScope(
        IEnumerable<WorkflowDefinitionDraft> drafts,
        IEnumerable<WorkflowDefinitionVersion> versions)
    {
        var scopesByDefinition = new Dictionary<string, HashSet<string?>>(StringComparer.Ordinal);

        foreach (var draft in drafts)
            AddScope(scopesByDefinition, draft.WorkflowDefinitionId, draft.TenantId);
        foreach (var version in versions)
            AddScope(scopesByDefinition, version.DefinitionId, version.TenantId);

        var conflict = scopesByDefinition.FirstOrDefault(pair => pair.Value.Count > 1);
        if (conflict.Key is not null)
            throw new InvalidOperationException(
                $"The workflow definition projection lookup returned lifecycle rows for definition identity '{conflict.Key}' from multiple physical persistence scopes.");
    }

    private static void AddScope(
        IDictionary<string, HashSet<string?>> scopesByDefinition,
        string definitionId,
        string? tenantId)
    {
        var identity = EfDesignSupport.SearchKey(definitionId);
        if (!scopesByDefinition.TryGetValue(identity, out var scopes))
            scopesByDefinition[identity] = scopes = new HashSet<string?>(StringComparer.Ordinal);
        scopes.Add(tenantId);
    }
}
