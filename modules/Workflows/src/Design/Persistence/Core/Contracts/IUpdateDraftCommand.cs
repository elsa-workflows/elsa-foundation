using Elsa.Workflows.Design.Persistence.Core.Models;

namespace Elsa.Workflows.Design.Persistence.Core.Contracts;

/// <summary>
/// The one command that changes a Draft: the caller submits the complete desired state in
/// <see cref="UpdateDraftRequest"/>, and the command validates and saves it under the per-Draft
/// <c>workflow-draft:{DraftId}</c> distributed lock.
/// </summary>
/// <remarks>
/// <para>
/// <b>Command, not query (G18).</b> Returns <see cref="Task"/> — no queryable result. Mutation
/// effects are observed through the persisted Draft and the <c>DraftValidated</c> event.
/// </para>
/// <para>
/// <b>Last-writer-wins,</b> unless the request names the revision its caller read. A desired
/// state built on a stale read overwrites concurrent edits wholesale, by design.
/// </para>
/// <para>
/// The 4 lifecycle commands (<see cref="ICreateDraftCommand"/>,
/// <see cref="ICloneDraftFromVersionCommand"/>, <see cref="IDiscardDraftCommand"/>,
/// <see cref="IPromoteDraftToVersionCommand"/>) are NOT mutations and remain distinct.
/// </para>
/// </remarks>
public interface IUpdateDraftCommand
{
    Task Execute(
        DesignOperationKey operationKey,
        UpdateDraftRequest request,
        CancellationToken cancellationToken = default);
}
