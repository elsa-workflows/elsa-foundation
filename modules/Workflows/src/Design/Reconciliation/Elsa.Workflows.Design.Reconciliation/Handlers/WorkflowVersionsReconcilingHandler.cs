using Elsa.Activities;
using Elsa.Activities.Design.Core.Reconciliation;
using Elsa.Events.Core.Contracts;
using Elsa.Primitives.Versioning;
using Elsa.Serialization.Core;
using Elsa.Workflows.Design.Core.Contracts;
using Elsa.Workflows.Design.Core.Models;
using Elsa.Workflows.Design.Reconciliation.Contracts;
using Elsa.Workflows.Design.Core.Reconciliation;
using Elsa.Workflows.Design.Reconciliation.Models;
using Elsa.Workflows.Design.Reconciliation.Services;
using Microsoft.Extensions.Logging;

namespace Elsa.Workflows.Design.Reconciliation.Handlers;

/// <summary>
/// Universal handler for <see cref="WorkflowVersionsReconciling"/>. Reads every registered
/// <see cref="IWorkflowReconciliationSource"/> in turn and contributes one definition version per
/// entry (built via the factories) by adding to <c>event.Versions</c>. Source modules extend the
/// reconciliation feature by registering their own <see cref="IWorkflowReconciliationSource"/>; they
/// do not write their own handlers. Each version gets the id <see cref="WorkflowReconciliationVersionIds"/>
/// derives, so every node contributes the same version under the same id. The activity versions an entry pins become the
/// ones this host has installed (<see cref="ActivityPins"/>).
/// </summary>
public sealed class WorkflowVersionsReconcilingHandler(
    IWorkflowDefinitionFactory definitionFactory,
    IWorkflowDefinitionVersionFactory versionFactory,
    IEnumerable<IWorkflowReconciliationSource> sources,
    IPayloadSerializer payloadSerializer,
    ILogger<WorkflowVersionsReconcilingHandler> logger,
    IActivityRegistry? activityRegistry = null)
    : IEventHandler<WorkflowVersionsReconciling>
{
    public async Task Handle(WorkflowVersionsReconciling domainEvent, CancellationToken cancellationToken)
    {
        foreach (var source in sources)
        {
            var entries = await source.Read(cancellationToken);

            foreach (var entry in entries)
            {
                var definition = definitionFactory.Create(entry.Name, entry.Description, entry.DefinitionId, entry.Deleted);
                var sortKey = SemVer.ToSortKey(entry.Version);
                // A generated id would differ per node and make two nodes' materialization requests conflict (#2189).
                var version = versionFactory.Create(
                    definition,
                    entry.Version,
                    WithInstalledVersions(entry),
                    entry.SourceCreatedAt,
                    WorkflowReconciliationVersionIds.For(definition.Id, sortKey));
                domainEvent.Versions.Add(version);
                // Provenance beside the version: source identity is not persisted on design entities, so
                // this claim is what survives to WorkflowVersionsReconciled (and the publish-on-reconcile
                // step). DefinitionId is read back from the factory-created definition so a generated id
                // (entry.DefinitionId omitted) is the final one.
                domainEvent.Claims.Add(new WorkflowVersionSourceClaim(
                    DefinitionId: definition.Id,
                    Version: entry.Version,
                    SemVerSortKey: sortKey,
                    SourceId: source.SourceId,
                    SourceKind: source.SourceKind,
                    PublishRequested: source.RequestsPublication,
                    Deleted: entry.Deleted));
            }
        }
    }

    private WorkflowDefinitionState WithInstalledVersions(WorkflowVersionReconciliationModel entry)
    {
        // An entry that deletes a definition may leave the state out.
        if (entry.State is null)
            return entry.State!;

        var resolution = ActivityPins.MoveToInstalled(payloadSerializer.SerializeToElement(entry.State), activityRegistry);
        foreach (var pin in resolution.Unresolved)
            logger.LogWarning(
                "Workflow definition '{DefinitionId}' v{Version} uses '{ActivityTypeKey}' {PinnedVersion}, which this host cannot run; it has {InstalledVersions}.",
                entry.DefinitionId, entry.Version, pin.ActivityTypeKey, pin.Version, string.Join(", ", pin.InstalledVersions));
        return resolution.Changed ? payloadSerializer.Deserialize<WorkflowDefinitionState>(resolution.Json) : entry.State;
    }
}
