using Elsa.Expressions.Core.Models;

namespace Elsa.Workflows.Design.Api.Models;

/// <summary>Wire request deliberately names only the location; context and symbols remain server-authoritative.</summary>
internal sealed record ExpressionToolingContextRequest(
    ExpressionToolingContractVersion ContractVersion,
    string WorkflowDraftId,
    string NodeId,
    string PropertyKey,
    string ExpressionType,
    string DocumentRevision,
    string? ContextRevision = null,
    string? Search = null,
    int Skip = 0,
    int Take = 100);

internal sealed record ExpressionToolingContextResponse(ExpressionToolingOutcome<ExpressionAuthoringContext> Result);

internal sealed record ExpressionToolingDescriptor(
    string ExpressionType,
    string ModuleId,
    string ModuleVersion,
    ExpressionToolingContractVersion ContractVersion,
    ExpressionToolingCapabilities Capabilities);

internal sealed record ExpressionToolingDescriptorsResponse(
    ExpressionToolingOutcome<IReadOnlyList<ExpressionToolingDescriptor>> Result);

internal sealed record ExpressionToolingSourceRequest(
    ExpressionToolingContractVersion ContractVersion,
    string WorkflowDraftId,
    string NodeId,
    string PropertyKey,
    string ExpressionType,
    string DocumentRevision,
    string Source,
    string? ContextRevision = null);

internal sealed record ExpressionToolingCompletionRequest(
    ExpressionToolingContractVersion ContractVersion,
    string WorkflowDraftId,
    string NodeId,
    string PropertyKey,
    string ExpressionType,
    string DocumentRevision,
    string Source,
    ExpressionToolingPosition Cursor,
    string? ContextRevision = null);

internal sealed record ExpressionToolingHoverRequest(
    ExpressionToolingContractVersion ContractVersion,
    string WorkflowDraftId,
    string NodeId,
    string PropertyKey,
    string ExpressionType,
    string DocumentRevision,
    string Source,
    ExpressionToolingPosition Position,
    string? ContextRevision = null);

internal sealed record ExpressionToolingOperationResponse<T>(ExpressionToolingOutcome<T> Result);
