namespace Elsa.Weaver.Core.Audit;

/// <summary>
/// Replacement contract, at most one: the append facet of the audit store. The sink, <see cref="IWeaverAuditReader"/>
/// and <see cref="IWeaverAuditOwnership"/> are one store's facets and are replaced together, with
/// <c>services.SelectWeaverAuditStore(...)</c> (<c>Elsa.Weaver.WeaverPersistenceSelection</c>); a second
/// registration of any facet fails the Weaver registration validator.
/// </summary>
public interface IWeaverAuditSink
{
    Task EmitAsync(WeaverAuditEvent auditEvent, CancellationToken cancellationToken = default);
}

public sealed record WeaverAuditEvent(
    string Id,
    WeaverAuditEventKind Kind,
    string? SessionId,
    string? ActorId,
    string Summary,
    DateTimeOffset CreatedAt,
    IReadOnlyDictionary<string, string> Metadata);

public enum WeaverAuditEventKind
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
