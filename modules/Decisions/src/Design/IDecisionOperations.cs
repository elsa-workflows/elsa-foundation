using Elsa.Decisions.Core;
using Elsa.Decisions.Persistence.Core;

namespace Elsa.Decisions.Design;

/// <summary>Host replacement behind the protected service. Implementations enforce record-level disclosure and tenant isolation.</summary>
public interface IDecisionOperations
{
    Task<IReadOnlyList<DecisionAssetView>> ListAsync(DecisionCaller caller, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<DecisionAssetView>> RecycleBinAsync(DecisionCaller caller, CancellationToken cancellationToken = default);

    Task<DecisionAssetView> GetAsync(DecisionCaller caller, string id, CancellationToken cancellationToken = default);

    Task<DecisionAssetView> SaveAsync(DecisionCaller caller, string? id, SaveDecisionRequest request, CancellationToken cancellationToken = default);

    Task<DecisionValidation> ValidateAsync(DecisionCaller caller, string id, ValidateDecisionRequest request, CancellationToken cancellationToken = default);

    Task<DecisionVersionView> PublishAsync(DecisionCaller caller, string id, PublishDecisionRequest request, CancellationToken cancellationToken = default);

    Task<DecisionWriteConfirmation> UnpublishAsync(DecisionCaller caller, string id, DecisionLifecycleRequest request, CancellationToken cancellationToken = default);

    Task<DecisionWriteConfirmation> RecycleAsync(DecisionCaller caller, string id, DecisionLifecycleRequest request, CancellationToken cancellationToken = default);

    Task<DecisionWriteConfirmation> RestoreAsync(DecisionCaller caller, string id, DecisionLifecycleRequest request, CancellationToken cancellationToken = default);

    Task<DecisionWriteConfirmation> PurgeAsync(DecisionCaller caller, string id, DecisionLifecycleRequest request, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<DecisionVersionView>> VersionsAsync(DecisionCaller caller, string id, CancellationToken cancellationToken = default);

    Task<DecisionVersionView> GetVersionAsync(DecisionCaller caller, DecisionVersionReference version, CancellationToken cancellationToken = default);

    Task<DecisionAssetView> CloneAsync(DecisionCaller caller, string id, CloneDecisionRequest request, CancellationToken cancellationToken = default);

    Task<DecisionEvaluation> EvaluateAsync(DecisionCaller caller, string id, EvaluateDecisionRequest request, CancellationToken cancellationToken = default);

    Task<string> ExportAsync(DecisionCaller caller, string id, string? versionId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<DecisionCaseView>> CasesAsync(DecisionCaller caller, string id, CancellationToken cancellationToken = default);

    Task<DecisionCaseView> SaveCaseAsync(DecisionCaller caller, string id, string? caseId, SaveDecisionCaseRequest request, CancellationToken cancellationToken = default);

    Task DeleteCaseAsync(DecisionCaller caller, string id, string caseId, string operationId, string expectedRevision, CancellationToken cancellationToken = default);

    Task<DecisionTestReceipt> TestAsync(DecisionCaller caller, string id, TestDecisionRequest request, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<DecisionTestReceipt>> RunsAsync(DecisionCaller caller, string id, CancellationToken cancellationToken = default);

    Task<DecisionTestReceipt> GetRunAsync(DecisionCaller caller, DecisionTestRunReference run, CancellationToken cancellationToken = default);

    Task DeleteRunAsync(DecisionCaller caller, DecisionTestRunReference run, string operationId, CancellationToken cancellationToken = default);
}
