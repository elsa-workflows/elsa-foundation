namespace Elsa.AI.Core.Audit;

/// <summary>
/// Replacement contract, at most one: the append facet of the audit store. The sink, <see cref="IAssistantAuditReader"/>
/// and <see cref="IAssistantAuditOwnership"/> are one store's facets and are replaced together, with
/// <c>services.SelectAssistantAuditStore(...)</c> (<c>Elsa.AI.Core.Storage.AssistantPersistenceSelection</c>); a second
/// registration of any facet fails the assistant registration validator.
/// </summary>
public interface IAssistantAuditSink
{
    Task EmitAsync(AssistantAuditEvent auditEvent, CancellationToken cancellationToken = default);
}

public sealed record AssistantAuditEvent(
    string Id,
    AssistantAuditEventKind Kind,
    string? SessionId,
    string? ActorId,
    string Summary,
    DateTimeOffset CreatedAt,
    IReadOnlyDictionary<string, string> Metadata);

public enum AssistantAuditEventKind
{
    SessionCreated,
    MessageAccepted,
    ContextCollected,
    ContextDenied,
    ProposalCreated,
    ProposalApproved,
    ProposalDenied,
    ProposalExecuted,
    ProposalFailed,
    FeedbackReceived,
    ProviderDiagnostic,
    ModuleInteraction,
    ToolInvoked,
    /// <summary>Preview: the owner stated the outcome of an uncertain client operation. The statement is not a receipt.</summary>
    ProposalResolved
}
