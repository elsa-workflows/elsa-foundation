using Elsa.Decisions.Core;
using Elsa.Decisions.Persistence.Core;
using Elsa.Foundation.Identity.Core.Authorization;

namespace Elsa.Decisions.Design;

public sealed record DecisionVersionReference(string DecisionId, string VersionId);
public sealed record DecisionTestRunReference(string DecisionId, string RunId);

/// <summary>Use this scoped service for authorized asset, publication and test operations.</summary>
[ProtectedService(typeof(IDecisionOperations), typeof(DecisionEntryPolicy))]
public partial interface IDecisionAdministration
{
    [RequiresPermission(DecisionPermissions.Read)]
    Task<IReadOnlyList<DecisionAssetView>> ListAsync(DecisionCaller caller, CancellationToken cancellationToken = default);

    [RequiresPermission(DecisionPermissions.Read)]
    Task<IReadOnlyList<DecisionAssetView>> RecycleBinAsync(DecisionCaller caller, CancellationToken cancellationToken = default);

    [RequiresPermission(DecisionPermissions.Read)]
    Task<DecisionAssetView> GetAsync(DecisionCaller caller, string id, CancellationToken cancellationToken = default);

    [RequiresPermission(DecisionPermissions.Manage)]
    Task<DecisionAssetView> SaveAsync(DecisionCaller caller, string? id, SaveDecisionRequest request, CancellationToken cancellationToken = default);

    [RequiresPermission(DecisionPermissions.Manage)]
    Task<DecisionValidation> ValidateAsync(DecisionCaller caller, string id, ValidateDecisionRequest request, CancellationToken cancellationToken = default);

    [RequiresPermission(DecisionPermissions.Publish)]
    Task<DecisionVersionView> PublishAsync(DecisionCaller caller, string id, PublishDecisionRequest request, CancellationToken cancellationToken = default);

    [RequiresPermission(DecisionPermissions.Publish)]
    Task<DecisionWriteConfirmation> UnpublishAsync(DecisionCaller caller, string id, DecisionLifecycleRequest request, CancellationToken cancellationToken = default);

    [RequiresPermission(DecisionPermissions.Manage)]
    Task<DecisionWriteConfirmation> RecycleAsync(DecisionCaller caller, string id, DecisionLifecycleRequest request, CancellationToken cancellationToken = default);

    [RequiresPermission(DecisionPermissions.Manage)]
    Task<DecisionWriteConfirmation> RestoreAsync(DecisionCaller caller, string id, DecisionLifecycleRequest request, CancellationToken cancellationToken = default);

    [RequiresPermission(DecisionPermissions.Manage)]
    Task<DecisionWriteConfirmation> PurgeAsync(DecisionCaller caller, string id, DecisionLifecycleRequest request, CancellationToken cancellationToken = default);

    [RequiresPermission(DecisionPermissions.Read)]
    Task<IReadOnlyList<DecisionVersionView>> VersionsAsync(DecisionCaller caller, string id, CancellationToken cancellationToken = default);

    [RequiresPermission(DecisionPermissions.Read)]
    Task<DecisionVersionView> GetVersionAsync(DecisionCaller caller, DecisionVersionReference version, CancellationToken cancellationToken = default);

    [RequiresPermission(DecisionPermissions.Manage)]
    Task<DecisionAssetView> CloneAsync(DecisionCaller caller, string id, CloneDecisionRequest request, CancellationToken cancellationToken = default);

    [RequiresPermission(DecisionPermissions.Evaluate)]
    Task<DecisionEvaluation> EvaluateAsync(DecisionCaller caller, string id, EvaluateDecisionRequest request, CancellationToken cancellationToken = default);

    [RequiresPermission(DecisionPermissions.Source)]
    Task<string> ExportAsync(DecisionCaller caller, string id, string? versionId, CancellationToken cancellationToken = default);

    [RequiresPermission(DecisionPermissions.Test)]
    Task<IReadOnlyList<DecisionCaseView>> CasesAsync(DecisionCaller caller, string id, CancellationToken cancellationToken = default);

    [RequiresPermission(DecisionPermissions.Test)]
    Task<DecisionCaseView> SaveCaseAsync(DecisionCaller caller, string id, string? caseId, SaveDecisionCaseRequest request, CancellationToken cancellationToken = default);

    [RequiresPermission(DecisionPermissions.Test)]
    Task DeleteCaseAsync(DecisionCaller caller, string id, string caseId, string operationId, string expectedRevision, CancellationToken cancellationToken = default);

    [RequiresPermission(DecisionPermissions.Test)]
    Task<DecisionTestReceipt> TestAsync(DecisionCaller caller, string id, TestDecisionRequest request, CancellationToken cancellationToken = default);

    [RequiresPermission(DecisionPermissions.History)]
    Task<IReadOnlyList<DecisionTestReceipt>> RunsAsync(DecisionCaller caller, string id, CancellationToken cancellationToken = default);

    [RequiresPermission(DecisionPermissions.History)]
    Task<DecisionTestReceipt> GetRunAsync(DecisionCaller caller, DecisionTestRunReference run, CancellationToken cancellationToken = default);

    [RequiresPermission(DecisionPermissions.History)]
    Task DeleteRunAsync(DecisionCaller caller, DecisionTestRunReference run, string operationId, CancellationToken cancellationToken = default);
}
