using Elsa.Api.AspNetCore;
using Elsa.Foundation.Identity.Authorization;
using Elsa.Workflows.Design.Api.Authorization;
using Elsa.Workflows.Design.Api.Models;
using Elsa.Workflows.Design.Api.Projections;
using Elsa.Workflows.Design.Api.Services;
using Elsa.Workflows.Design.Core.Contracts;
using Elsa.Workflows.Design.Core.Models;
using Elsa.Workflows.Design.Persistence.Core.Contracts;
using Elsa.Workflows.Design.Persistence.Core.Exceptions;
using Elsa.Workflows.Design.Persistence.Core.Models;
using Elsa.Workflows.Design.Persistence.Core.Services;
using Elsa.Workflows.Design.Persistence.Core.Stores;
using Elsa.Workflows.Design.Validations.Core;
using Elsa.Workflows.Design.Validations.Core.Contracts;
using Microsoft.AspNetCore.Http;
using MinimalEndpoints;

namespace Elsa.Workflows.Design.Api.Endpoints.Versions.Restore;

/// <summary>
/// Makes the content of an older version the newest version. The old version does not change, and nothing is published.
/// When the newest version has that content already, it stays the newest.
/// </summary>
/// <remarks>
/// The content goes through the draft, like every other new version. So the draft is what a person continues from
/// afterwards, and content that is no longer valid is refused with it in the draft, where it can be corrected.
/// </remarks>
[Post("versions/{versionId}/restore")]
[RequirePermission(WorkflowDesignPermissions.Manage)]
internal sealed class Endpoint(
    IWorkflowVersionDetailsReader versions,
    IWorkflowDefinitionVersionStore versionStore,
    IWorkflowDefinitionVersionLayoutStore layoutStore,
    IWorkflowDefinitionDraftStore draftStore,
    ICloneDraftFromVersionCommand cloneDraft,
    IUpdateDraftCommand updateDraft,
    IPromoteDraftToVersionCommand promoteDraft,
    ICredentialLiteralValidator credentialLiterals,
    IEnumerable<IWorkflowDefinitionAuthorizer> authorizers) : ApiEndpoint<RestoreVersion, WorkflowDefinitionVersionDetailsView>
{
    public override void Configure(ApiEndpointOptions options)
    {
        options.Operation = "VersionsRestore";
        options.Accepts = ["application/json"];
        options.SuccessStatus = StatusCodes.Status201Created;
    }

    public override async Task<WorkflowDefinitionVersionDetailsView> HandleAsync(RestoreVersion request, CancellationToken cancellationToken)
    {
        var old = await versionStore.GetAsync(request.VersionId, cancellationToken);
        await WorkflowVersionManagement.RequireAsync(authorizers, old.DefinitionId, cancellationToken);
        await credentialLiterals.AdmitAsync(old.State, cancellationToken);

        var key = DesignOperationKey.CreateOrGenerate(request.OperationKey);
        string draftId;
        if (await FindDraftAsync(old.DefinitionId, cancellationToken) is { } current)
        {
            var layout = await layoutStore.FindByVersionIdAsync(old.Id, cancellationToken);
            if (!request.ReplaceDraftChanges && !current.HasContentOf(old, layout) && !await EqualsLatestVersionAsync(current, cancellationToken))
                throw new DraftHasChangesException();
            draftId = current.Draft.Id;
            await updateDraft.Execute(key, new UpdateDraftRequest(draftId, old.State, layout?.Records.ToArray() ?? [],
                layout?.ActivityPresentation.ToArray() ?? [], current.Draft.Source?.Revision), cancellationToken);
        }
        else
            draftId = await cloneDraft.Execute(key, old.Id, cancellationToken);

        // Someone else can save the draft in between. That content is not what was asked for, so it does not become the version.
        var restored = await draftStore.FindByWorkflowDefinitionIdAsync(old.DefinitionId, cancellationToken);
        if (restored?.Id != draftId || Hash(restored.State) != Hash(old.State))
            throw new WorkflowDraftChangedException(draftId);
        return await versions.ReadAsync(await promoteDraft.Execute(key, draftId, null, WorkflowDraftStateHash.Compute(restored.StateSource), old.Version, cancellationToken), cancellationToken);
    }

    private static string Hash(WorkflowDefinitionState state) => WorkflowAuthoringRevision.Snapshot(state.ToStateView()).Hash;

    private async Task<DraftWithLayout?> FindDraftAsync(string definitionId, CancellationToken cancellationToken) =>
        await draftStore.FindByWorkflowDefinitionIdAsync(definitionId, cancellationToken) is { } draft
            ? await draftStore.FindWithLayoutByIdAsync(draft.Id, cancellationToken)
            : null;

    private async Task<bool> EqualsLatestVersionAsync(DraftWithLayout draft, CancellationToken cancellationToken) =>
        await versionStore.FindLatestVersionAsync(draft.Draft.WorkflowDefinitionId, cancellationToken) is { } latest &&
        draft.HasContentOf(latest, await layoutStore.FindByVersionIdAsync(latest.Id, cancellationToken));
}
