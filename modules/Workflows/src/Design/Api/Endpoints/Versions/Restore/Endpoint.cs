using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;
using Elsa.Api.AspNetCore;
using Elsa.Foundation.Identity.Authorization;
using Elsa.Workflows.Design.Api.Authorization;
using Elsa.Workflows.Design.Api.Models;
using Elsa.Workflows.Design.Api.Projections;
using Elsa.Workflows.Design.Core.Contracts;
using Elsa.Workflows.Design.Persistence.Core.Contracts;
using Elsa.Workflows.Design.Persistence.Core.Exceptions;
using Elsa.Workflows.Design.Persistence.Core.Models;
using Elsa.Workflows.Design.Persistence.Core.Stores;
using Elsa.Workflows.Design.Validations.Core;
using Elsa.Workflows.Design.Validations.Core.Contracts;
using Microsoft.AspNetCore.Http;
using MinimalEndpoints;

namespace Elsa.Workflows.Design.Api.Endpoints.Versions.Restore;

/// <summary>
/// Makes the content of an older version the newest version. The old version does not change, and nothing is published.
/// </summary>
/// <remarks>
/// The content goes through the draft, like every other new version. So the draft is what a person continues from
/// afterwards, and content that is no longer valid is refused with it in the draft, where it can be corrected.
/// </remarks>
[Post("versions/{versionId}/restore")]
[RequirePermission(WorkflowDesignPermissions.Manage)]
public sealed class Endpoint(
    IWorkflowVersionDetailsReader versions,
    IWorkflowDefinitionVersionStore versionStore,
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
        var old = await versions.ReadAsync(request.VersionId, cancellationToken);
        await WorkflowVersionManagement.RequireAsync(authorizers, old.Definition.Id, cancellationToken);
        var state = old.State.ToState();
        await credentialLiterals.AdmitAsync(state, cancellationToken);

        var key = DesignOperationKey.CreateOrGenerate(request.OperationKey);
        string draftId;
        if (await FindDraftAsync(old.Definition.Id, cancellationToken) is { } current)
        {
            if (!request.ReplaceDraftChanges && !await IsSavedAsync(current.View, old, cancellationToken))
                throw new DraftHasChangesException();
            draftId = current.View.Id;
            await updateDraft.Execute(key, new UpdateDraftRequest(draftId, state, old.Layout.Select(record => record.ToRecord()).ToArray(),
                old.ActivityPresentation.Select(record => record.ToRecord()).ToArray(), current.Revision), cancellationToken);
        }
        else
            draftId = await cloneDraft.Execute(key, old.Id, cancellationToken);

        // Someone else can save the draft in between. That content is not what was asked for, so it does not become the version.
        var restored = await FindDraftAsync(old.Definition.Id, cancellationToken);
        if (restored is not { } draft || draft.View.Id != draftId || !AreEqual(draft.View.State, old.State))
            throw new WorkflowDraftChangedException(draftId);
        return await versions.ReadAsync(await promoteDraft.Execute(key, draftId, null, draft.StateHash, cancellationToken), cancellationToken);
    }

    private async Task<(WorkflowDraftView View, string StateHash, long? Revision)?> FindDraftAsync(string definitionId, CancellationToken cancellationToken) =>
        await draftStore.FindByWorkflowDefinitionIdAsync(definitionId, cancellationToken) is { } draft &&
        await draftStore.FindWithLayoutByIdAsync(draft.Id, cancellationToken) is { } current
            ? (WorkflowDraftView.From(current.Draft, current.Layout, current.ActivityPresentation), WorkflowDraftStateHash.Compute(current.Draft.StateSource),
                current.Draft.Source?.Revision)
            : null;

    /// <summary>Whether replacing the draft loses nothing. A draft that equals some other version only costs a question.</summary>
    private async Task<bool> IsSavedAsync(WorkflowDraftView draft, WorkflowDefinitionVersionDetailsView old, CancellationToken cancellationToken) =>
        HasContentOf(draft, old) ||
        await versionStore.FindLatestVersionAsync(old.Definition.Id, cancellationToken) is { } latest &&
        HasContentOf(draft, await versions.ReadAsync(latest.Id, cancellationToken));

    private static bool HasContentOf(WorkflowDraftView draft, WorkflowDefinitionVersionDetailsView version) =>
        AreEqual(draft.State, version.State) &&
        AreEqual(draft.Layout, version.Layout) &&
        AreEqual(draft.ActivityPresentation, version.ActivityPresentation);

    private static bool AreEqual<T>(T left, T right)
    {
        var type = (JsonTypeInfo<T>)WorkflowsDesignJsonContext.WireContext.GetTypeInfo(typeof(T))!;
        return JsonNode.DeepEquals(JsonSerializer.SerializeToNode(left, type), JsonSerializer.SerializeToNode(right, type));
    }
}
