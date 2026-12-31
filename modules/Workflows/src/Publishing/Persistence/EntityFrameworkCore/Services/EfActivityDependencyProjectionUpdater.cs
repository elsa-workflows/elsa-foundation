using System.Data.Common;
using System.Text.Json;
using Elsa.Activities.Design.Core.Contracts;
using Elsa.Activities.Design.Core.Models;
using Elsa.Activities.Design.Persistence.Core.Entities;
using Elsa.Activities.Design.Persistence.Core.Stores;
using Elsa.Activities.Design.Persistence.EntityFrameworkCore;
using Elsa.Persistence.Core.Contracts;
using Elsa.Persistence.Core.Models;
using Elsa.Primitives.Contracts;
using Elsa.Serialization.Core;
using Elsa.Workflows.Design.Core.Contracts;
using Elsa.Workflows.Design.Core.Models;
using Elsa.Workflows.Design.Persistence.Core.Exceptions;
using Elsa.Workflows.Design.Persistence.EntityFrameworkCore;
using Elsa.Workflows.Publishing.Core.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Elsa.Workflows.Publishing.Persistence.EntityFrameworkCore.Services;

/// <summary>
/// Keeps the stored view of what uses a reusable activity up to date with the activity and workflow
/// drafts and versions it derives from.
/// </summary>
/// <remarks>
/// <para>
/// Publishing an activity and applying an upgrade update their own rows. Saving a draft or publishing a
/// workflow does not, because one row holds the facts of every tenant and each save would compete for it.
/// <see cref="RefreshAsync"/> catches up with those changes instead, when somebody is about to read the view.
/// </para>
/// <para>
/// The row holds every tenant's facts, so both operations require the explicit privileged-across-scopes
/// persistence context. That is checked before the first read, so a caller in an ordinary tenant scope is
/// refused rather than replacing the view with a partial one.
/// </para>
/// </remarks>
internal sealed class EfActivityDependencyProjectionUpdater(
    ActivitiesDesignDbContext activitiesDb,
    WorkflowsDesignDbContext workflowsDb,
    IPersistenceAccessContextAccessor accessContextAccessor,
    IPayloadSerializer payloadSerializer,
    IActivityTemplateDependencyDiscovererRegistry discoverers,
    IActivityStructureService structureService,
    IActivityDependencyProjectionRebuilder rebuilder,
    IIdentityGenerator identityGenerator,
    TimeProvider timeProvider,
    ILogger<EfActivityDependencyProjectionUpdater> logger)
{
    /// <summary>
    /// How far before the last refresh a change is still looked for. It covers a save that was stamped before that
    /// refresh and committed after it, and clocks that differ between hosts.
    /// </summary>
    internal static readonly TimeSpan Overlap = TimeSpan.FromMinutes(5);

    private const int MaximumAttempts = 3;

    private readonly Dictionary<(string? TenantId, string VersionId), ActivityDefinitionReference?> publications = [];

    /// <summary>Reads every draft and version again.</summary>
    public Task RebuildAsync(CancellationToken cancellationToken = default) => UpdateAsync(everything: true, cancellationToken);

    /// <summary>Reads what changed since the last refresh.</summary>
    public Task RefreshAsync(CancellationToken cancellationToken = default) => UpdateAsync(everything: false, cancellationToken);

    private async Task UpdateAsync(bool everything, CancellationToken cancellationToken)
    {
        EnsurePrivilegedAcrossScopes();
        for (var attempt = 1; ; attempt++)
        {
            var current = await activitiesDb.ActivityDependencyProjections.AsNoTracking()
                .SingleOrDefaultAsync(x => x.Id == ActivityDependencyProjectionState.CurrentId, cancellationToken);
            var next = await ReadAsync(current, everything || current is null, cancellationToken);
            if (next is null)
                return;
            try
            {
                await rebuilder.RebuildAsync(next, cancellationToken);
                if (current is not null)
                    return;
                // An activity that was published meanwhile found no view to add its rows to, so read everything once more.
                everything = true;
                attempt = 0;
            }
            // A publication, an upgrade or another host wrote the row after it was read here.
            catch (Exception exception) when (attempt < MaximumAttempts &&
                exception is InvalidOperationException or DbUpdateConcurrencyException or DesignPersistenceException)
            {
                activitiesDb.ChangeTracker.Clear();
            }
        }
    }

    private void EnsurePrivilegedAcrossScopes()
    {
        var context = accessContextAccessor.Current;
        if (context.AccessPolicy != PersistenceAccessPolicy.Privileged || !context.AcrossScopes)
            throw new InvalidOperationException(
                "Updating the activity dependency projection replaces one row holding every tenant's facts; it requires an explicit privileged-across-scopes persistence context.");
    }

    /// <summary>The view as it should be stored now, or <c>null</c> when what is stored can stay.</summary>
    private async Task<ActivityDependencyProjectionRebuild?> ReadAsync(
        ActivityDependencyProjectionState? current,
        bool everything,
        CancellationToken cancellationToken)
    {
        var startedAt = timeProvider.GetUtcNow();
        var known = (current?.Items ?? []).ToLookup(x => OwnerKey(x.Owner));
        // A publication writes its own rows, so only a full rebuild reads them again.
        var items = everything
            ? await ReadActivityVersionsAsync(cancellationToken)
            : current!.Items.Where(x => x.Owner.Kind == "ActivityVersion").ToList();
        var owners = await ListOwnersAsync(cancellationToken);
        var changed = everything || known.Any(x => x.Key.Kind != "ActivityVersion" && !owners.ContainsKey(x.Key));

        foreach (var (key, owner) in owners)
        {
            var before = known[key].ToArray();
            // The view has no rows for an owner that used no activity, so only its time tells whether it changed.
            var isCurrent = before.Length > 0
                ? before[0].Owner.Revision == owner.Reference.Revision
                : owner.ModifiedAt < current?.AsOf - Overlap;
            if (!everything && isCurrent)
            {
                items.AddRange(before);
                continue;
            }

            var after = await ReadOwnerAsync(owner.Reference, cancellationToken);
            changed |= after is not null && before.Length + after.Count > 0;
            items.AddRange(after ?? before);
        }

        changed |= await UpdateLifecyclesAsync(items, cancellationToken);
        if (changed)
            return new($"rebuild-{identityGenerator.Generate()}", checked((current?.Sequence ?? 0) + 1), startedAt, items);
        // The facts are the same, so readers keep their place in them. Only the period to look back moves on.
        return startedAt - current!.AsOf < Overlap ? null : new(current.RebuildId, current.Sequence, startedAt, items);
    }

    /// <summary>
    /// Retiring or reactivating a version changes none of its users, so its rows would keep the old lifecycle. An
    /// upgrade is refused while that differs from the version itself.
    /// </summary>
    private async Task<bool> UpdateLifecyclesAsync(List<ActivityDependencyItem> items, CancellationToken cancellationToken)
    {
        var lifecycles = (await activitiesDb.ActivityDefinitionVersionPublications.AsNoTracking()
                .Select(x => new { x.DefinitionVersionId, x.TenantId, x.Lifecycle })
                .ToListAsync(cancellationToken))
            .ToDictionary(x => (x.DefinitionVersionId, x.TenantId), x => x.Lifecycle);
        var changed = false;
        for (var i = 0; i < items.Count; i++)
        {
            var item = items[i];
            if (!item.Path.Append(item.Owner).Append(item.Dependency).Any(IsOutdated))
                continue;
            items[i] = item with { Owner = Current(item.Owner), Dependency = Current(item.Dependency), Path = item.Path.Select(Current).ToArray() };
            changed = true;
        }

        return changed;

        bool IsOutdated(ActivityDefinitionReference reference) => Current(reference) != reference;

        ActivityDefinitionReference Current(ActivityDefinitionReference reference) =>
            reference.Kind == "ActivityVersion" && lifecycles.TryGetValue((reference.VersionId!, reference.TenantId), out var lifecycle)
                ? reference with { Lifecycle = lifecycle }
                : reference;
    }

    private async Task<Dictionary<(string Kind, string Id, string? TenantId), Owner>> ListOwnersAsync(CancellationToken cancellationToken)
    {
        var owners = new List<Owner>();
        foreach (var draft in await activitiesDb.ActivityDefinitionDrafts.AsNoTracking()
                     .Where(x => x.Status == ActivityDefinitionDraftStatus.Active)
                     .Select(x => new { x.Id, x.TenantId, x.DefinitionId, x.Revision, x.LastModifiedAt })
                     .ToListAsync(cancellationToken))
            owners.Add(new(new("ActivityDraft", draft.DefinitionId, DraftId: draft.Id, Revision: draft.Revision, TenantId: draft.TenantId), draft.LastModifiedAt));
        var workflows = (await workflowsDb.Definitions.AsNoTracking()
                .Select(x => new { x.Id, x.TenantId, x.DeletedAt, x.LastModifiedAt })
                .ToListAsync(cancellationToken))
            .ToDictionary(x => (x.Id, x.TenantId));
        foreach (var draft in await workflowsDb.Drafts.AsNoTracking()
                     .Select(x => new { x.Id, x.TenantId, x.WorkflowDefinitionId, x.LastModifiedAt })
                     .ToListAsync(cancellationToken))
            AddWorkflow(new("WorkflowDraft", draft.WorkflowDefinitionId, DraftId: draft.Id, Revision: EfWorkflowDraftRevision.Of(draft.LastModifiedAt), TenantId: draft.TenantId), draft.LastModifiedAt);
        foreach (var version in await workflowsDb.Versions.AsNoTracking()
                     .Select(x => new { x.Id, x.TenantId, x.DefinitionId, x.Version, x.CreatedAt })
                     .ToListAsync(cancellationToken))
            AddWorkflow(new("WorkflowVersion", version.DefinitionId, version.Id, version.Version, TenantId: version.TenantId), version.CreatedAt);
        return owners.ToDictionary(x => OwnerKey(x.Reference));

        // A deleted workflow uses nothing until it is restored, which changes only the workflow itself.
        void AddWorkflow(ActivityDefinitionReference reference, DateTimeOffset modifiedAt)
        {
            var workflow = workflows.GetValueOrDefault((reference.DefinitionId, reference.TenantId));
            if (workflow?.DeletedAt is null)
                owners.Add(new(reference, workflow?.LastModifiedAt > modifiedAt ? workflow.LastModifiedAt : modifiedAt));
        }
    }

    private async Task<List<ActivityDependencyItem>> ReadActivityVersionsAsync(CancellationToken cancellationToken)
    {
        var items = new List<ActivityDependencyItem>();
        foreach (var edge in await activitiesDb.ActivityDependencyEdges.AsNoTracking().ToListAsync(cancellationToken))
        {
            var owner = await RequiredPublicationAsync(edge.TenantId, edge.OwnerVersionId, cancellationToken);
            var dependency = await RequiredPublicationAsync(edge.TenantId, edge.DependencyVersionId, cancellationToken);
            items.Add(new(
                edge.Id,
                owner,
                dependency,
                new(edge.OccurrenceId, edge.NodeOrigin.ToArray()),
                true,
                1,
                [owner, dependency],
                edge.MemberUsage.ToArray()));
        }

        return items;
    }

    /// <summary>
    /// What a draft or workflow version uses, or <c>null</c> when it can't be read. One broken draft then keeps the
    /// rows it had, and doesn't hide what everything else uses.
    /// </summary>
    private async Task<IReadOnlyList<ActivityDependencyItem>?> ReadOwnerAsync(ActivityDefinitionReference owner, CancellationToken cancellationToken)
    {
        ActivityDefinitionDraft? activityDraft = null;
        string? workflowState = null;
        switch (owner.Kind)
        {
            case "ActivityDraft":
                activityDraft = await EfActivityUpgradeScope.ById(activitiesDb.ActivityDefinitionDrafts.AsNoTracking(), owner.DraftId!)
                    .SingleOrDefaultAsync(x => x.TenantId == owner.TenantId, cancellationToken);
                // Deleted since it was listed.
                if (activityDraft is null)
                    return [];
                break;
            case "WorkflowDraft":
                workflowState = await workflowsDb.Drafts.AsNoTracking()
                    .Where(x => x.Id == owner.DraftId && x.TenantId == owner.TenantId)
                    .Select(x => x.StateSource)
                    .SingleOrDefaultAsync(cancellationToken);
                break;
            case "WorkflowVersion":
                workflowState = await workflowsDb.Versions.AsNoTracking()
                    .Where(x => x.Id == owner.VersionId && x.TenantId == owner.TenantId)
                    .Select(x => x.StateSource)
                    .SingleOrDefaultAsync(cancellationToken);
                break;
        }

        try
        {
            return activityDraft is not null
                ? await ReadActivityDraftAsync(owner, activityDraft, cancellationToken)
                : await ReadWorkflowAsync(owner, ReadState(workflowState), cancellationToken);
        }
        // A failing database is not a broken draft; EF reports it as an InvalidOperationException around the cause.
        catch (Exception exception) when (exception is InvalidOperationException { InnerException: not (DbException or TimeoutException) } or JsonException or NotSupportedException)
        {
            logger.LogWarning(exception, "What {OwnerKind} {OwnerId} uses could not be read. The usage information keeps what it had for it.", owner.Kind, owner.DraftId ?? owner.VersionId);
            return null;
        }
    }

    private async Task<IReadOnlyList<ActivityDependencyItem>> ReadActivityDraftAsync(
        ActivityDefinitionReference owner,
        ActivityDefinitionDraft draft,
        CancellationToken cancellationToken)
    {
        var discovery = await discoverers.Resolve(draft.State.Provider.ProviderKey, draft.State.Provider.SchemaVersion)
            .DiscoverDependenciesAsync(new(draft.DefinitionId, draft.Id, draft.Revision, draft.State.Provider), cancellationToken);
        var blocking = discovery.Diagnostics.Where(x => x.Severity == ActivityDiagnosticSeverity.Error).ToArray();
        if (blocking.Length != 0)
            throw new InvalidOperationException($"Dependency discovery failed: {string.Join(", ", blocking.Select(x => x.Code))}.");
        var items = new List<ActivityDependencyItem>();
        foreach (var declaration in discovery.Dependencies)
            items.Add(DirectItem(
                owner,
                await RequiredPublicationAsync(owner.TenantId, declaration.DefinitionVersionId, cancellationToken),
                declaration.OccurrenceId,
                declaration.NodeOrigin,
                declaration.MemberUsage));
        return items;
    }

    private async Task<IReadOnlyList<ActivityDependencyItem>> ReadWorkflowAsync(
        ActivityDefinitionReference owner,
        WorkflowDefinitionState state,
        CancellationToken cancellationToken)
    {
        var items = new List<ActivityDependencyItem>();
        if (state.RootActivity is null)
            return items;
        var stack = new Stack<(ActivityNode Node, IReadOnlyCollection<ActivityContractMemberUsage> StructureMemberUsage)>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        stack.Push((state.RootActivity, []));
        while (stack.TryPop(out var entry))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var node = entry.Node;
            if (!seen.Add(node.NodeId))
                throw new InvalidOperationException($"Workflow owner '{owner.DraftId ?? owner.VersionId}' has duplicate node id '{node.NodeId}'.");
            // Workflow graphs contain every activity kind. Only exact reusable-activity publications
            // participate in this projection; CLR/provider catalog activities remain ordinary nodes.
            var publication = await FindPublicationAsync(owner.TenantId, node.ActivityVersionId, cancellationToken);
            if (publication is not null)
                items.Add(DirectItem(
                    owner,
                    publication,
                    node.NodeId,
                    [new("AuthoredNode", node.NodeId)],
                    PublicMemberUsage(node)
                        .Concat(entry.StructureMemberUsage)
                        .Distinct()
                        .OrderBy(x => x.MemberKind, StringComparer.Ordinal)
                        .ThenBy(x => x.ReferenceKey, StringComparer.Ordinal)
                        .ToArray()));
            var structureUsage = structureService.ProjectChildContractMemberUsage(node)
                .GroupBy(x => x.NodeId, StringComparer.Ordinal)
                .ToDictionary(
                    group => group.Key,
                    group => (IReadOnlyCollection<ActivityContractMemberUsage>)group
                        .SelectMany(x => x.MemberUsage)
                        .Distinct()
                        .ToArray(),
                    StringComparer.Ordinal);
            foreach (var slot in structureService.ProjectChildren(node).Reverse())
                foreach (var child in slot.Activities.Reverse())
                    stack.Push((child, structureUsage.GetValueOrDefault(child.NodeId) ?? []));
        }

        return items;
    }

    private WorkflowDefinitionState ReadState(string? source) =>
        string.IsNullOrWhiteSpace(source)
            ? throw new InvalidOperationException("The workflow has no serialized state.")
            : payloadSerializer.Deserialize<WorkflowDefinitionState>(source);

    private async Task<ActivityDefinitionReference> RequiredPublicationAsync(string? tenantId, string versionId, CancellationToken cancellationToken) =>
        await FindPublicationAsync(tenantId, versionId, cancellationToken)
        ?? throw new InvalidOperationException($"Activity publication '{versionId}' is unavailable.");

    /// <summary>A version as its tenant sees it: the tenant's own, or else the shared one.</summary>
    private async Task<ActivityDefinitionReference?> FindPublicationAsync(string? tenantId, string versionId, CancellationToken cancellationToken)
    {
        if (publications.TryGetValue((tenantId, versionId), out var found))
            return found;
        var candidates = await EfActivityUpgradeScope
            .ByReference(activitiesDb.ActivityDefinitionVersionPublications.AsNoTracking(), nameof(ActivityDefinitionVersionPublication.DefinitionVersionId), versionId)
            .Where(x => x.TenantId == tenantId || x.TenantId == null)
            .Select(x => new { x.DefinitionId, x.Version, x.TemplateHash, x.TenantId, x.Lifecycle })
            .ToListAsync(cancellationToken);
        var publication = candidates.SingleOrDefault(x => x.TenantId == tenantId) ?? candidates.SingleOrDefault();
        return publications[(tenantId, versionId)] = publication is null
            ? null
            : new("ActivityVersion", publication.DefinitionId, versionId, publication.Version,
                TemplateHash: publication.TemplateHash, TenantId: publication.TenantId, Lifecycle: publication.Lifecycle);
    }

    private static (string Kind, string Id, string? TenantId) OwnerKey(ActivityDefinitionReference owner) =>
        (owner.Kind, owner.DraftId ?? owner.VersionId!, owner.TenantId);

    private static ActivityDependencyItem DirectItem(
        ActivityDefinitionReference owner,
        ActivityDefinitionReference dependency,
        string occurrenceId,
        IReadOnlyList<ActivityNodeOrigin> origin,
        IReadOnlyList<ActivityContractMemberUsage>? memberUsage = null) => new(
        $"{owner.Kind}:{owner.DraftId ?? owner.VersionId}:{occurrenceId}:{dependency.VersionId}",
        owner,
        dependency,
        new(occurrenceId, origin),
        true,
        1,
        [owner, dependency],
        memberUsage);

    private static IReadOnlyList<ActivityContractMemberUsage> PublicMemberUsage(ActivityNode node) =>
        node.Inputs
            .Select(x => new ActivityContractMemberUsage("Input", x.ReferenceKey, "Bound"))
            .Concat(node.Outputs.Select(x => new ActivityContractMemberUsage("Output", x.ReferenceKey, "Bound")))
            .Where(x => !string.IsNullOrWhiteSpace(x.ReferenceKey))
            .Distinct()
            .OrderBy(x => x.MemberKind, StringComparer.Ordinal)
            .ThenBy(x => x.ReferenceKey, StringComparer.Ordinal)
            .ToArray();

    /// <summary>A draft or workflow version, without what it contains.</summary>
    private sealed record Owner(ActivityDefinitionReference Reference, DateTimeOffset ModifiedAt);
}
