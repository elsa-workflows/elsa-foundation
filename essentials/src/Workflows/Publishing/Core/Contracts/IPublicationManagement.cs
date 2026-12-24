using Elsa.Persistence.Core.Models;
using Elsa.Workflows.Publishing.Core.Models;

namespace Elsa.Workflows.Publishing.Core.Contracts;

// Publishing deliberately has no slot store. The activation ledger is owned by Runtime through
// IWorkflowActivationAuthority, and publishing reaches it through IWorkflowActivationCoordinator.

public interface IPublicationRecordStore
{
    /// <summary>Copies exact source publication proof after stored scalar type/byte checks in one physical snapshot.</summary>
    /// <remarks>Expected scope grants no access. Ordinary adapters/decorators refuse; no fallback to an unbounded read.</remarks>
    /// <exception cref="PublicationSourceSnapshotPersistenceException">The scoped provider read failed; its original cause is retained.</exception>
    ValueTask<PublicationOriginSnapshot?> FindOriginBoundedAsync(string publicationId,
        Elsa.Persistence.Core.Models.PersistenceScope expectedScope, Elsa.Workflows.Runtime.Core.Models.RuntimeSourceReadLimits limits,
        CancellationToken cancellationToken = default) =>
        ValueTask.FromException<PublicationOriginSnapshot?>(new Elsa.Workflows.Runtime.Core.Models.RuntimeSourceReadException("publication_source_profile_unsupported", true));

    /// <summary>Creates a record or accepts an exactly equal retained snapshot.</summary>
    /// <exception cref="PublicationRecordAlreadyExistsException">The identity already contains a different snapshot; no write took place.</exception>
    ValueTask SaveAsync(PublicationRecord publication, CancellationToken cancellationToken = default);
    ValueTask<PublicationRecord?> FindAsync(string publicationId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Finds publication records by their exact identities in a bounded batch. Providers without a
    /// batch identity lookup may return an empty collection; publication lifecycle state remains
    /// available while the summary omits the source version.
    /// </summary>
    ValueTask<IReadOnlyCollection<PublicationRecord>> FindByIdsAsync(
        IReadOnlyCollection<string> publicationIds,
        CancellationToken cancellationToken = default) =>
        ValueTask.FromResult<IReadOnlyCollection<PublicationRecord>>([]);

    ValueTask<IReadOnlyCollection<PublicationRecord>> ListBySlotAsync(string slotId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Whether <see cref="ListByDefinitionIdsAsync"/> can completely resolve journal records for a bounded set
    /// of definition ids. A false value means an empty result cannot establish that no retired record exists.
    /// </summary>
    bool SupportsDefinitionIdLookup => false;

    /// <summary>
    /// Bounded, complete batch of publication records for the supplied definition ids when
    /// <see cref="SupportsDefinitionIdLookup"/> is true. The default is empty: providers without a
    /// definition-keyed index must not scan the journal, and callers must treat absent results as unknown.
    /// </summary>
    ValueTask<IReadOnlyCollection<PublicationRecord>> ListByDefinitionIdsAsync(
        IReadOnlyCollection<string> workflowDefinitionIds,
        CancellationToken cancellationToken = default) =>
        ValueTask.FromResult<IReadOnlyCollection<PublicationRecord>>([]);

    ValueTask<bool> TryTransitionAsync(
        PublicationRecord publication,
        PublicationStatus expectedStatus,
        CancellationToken cancellationToken = default);
}

public sealed record PublicationPolicyWriteResult(bool Succeeded, PublicationPolicy Policy);

public interface IPublicationPolicyStore
{
    ValueTask<PublicationPolicy?> FindAsync(string? workflowDefinitionId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Whether this store can answer <see cref="FindByDefinitionIdsAsync"/> completely in a bounded batch.
    /// Readers must treat the default slot as unknown when this is false.
    /// </summary>
    bool SupportsBatchDefinitionLookup => false;

    /// <summary>Finds the workflow-scoped policies for a bounded set of definition ids.</summary>
    ValueTask<IReadOnlyDictionary<string, PublicationPolicy>> FindByDefinitionIdsAsync(
        IReadOnlyCollection<string> workflowDefinitionIds,
        CancellationToken cancellationToken = default) =>
        ValueTask.FromResult<IReadOnlyDictionary<string, PublicationPolicy>>(
            new Dictionary<string, PublicationPolicy>(StringComparer.Ordinal));

    ValueTask<PublicationPolicyWriteResult> TrySaveAsync(
        PublicationPolicy policy,
        long expectedRevision,
        CancellationToken cancellationToken = default);
}

public interface IPublicationPolicyResolver
{
    ResolvedPublicationAction Resolve(
        string workflowDefinitionId,
        string workflowDefinitionVersionId,
        PublicationRequestIntent? request,
        PublicationPolicy? workflowPolicy,
        PublicationPolicy hostPolicy);
}

public interface IPublicationPreflightService
{
    PublicationPreflightResult Evaluate(
        IReadOnlyCollection<PublicationTriggerClaim> candidateClaims,
        IReadOnlyCollection<PublicationAuthoritativeClaimSet> authoritativeClaims);
}

public interface IPublicationActivator
{
    /// <summary>
    /// Activates a candidate through the runtime coordinator and records the outcome in the publication journal. It
    /// first completes the publication the slot already names (see <see cref="CompleteAsync"/>), so a replacement never
    /// starts from a journal that lags the slot.
    /// </summary>
    /// <remarks>
    /// When the slot already serves the candidate's artifact through another publication (the runtime answers
    /// <c>AlreadyActive</c> for an activation it did not mint), the candidate is recorded failed and never active. The
    /// result then succeeds and carries the publication the slot names, once that record is active, or fails with the
    /// reason it cannot be confirmed; <see cref="PublicationActivationResult.Publication"/> is not always the candidate.
    /// </remarks>
    ValueTask<PublicationActivationResult> ActivateAsync(
        PublicationActivationRequest request,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Publishes exact stored native/model material through Runtime's shared activation lifecycle.
    /// A custom activator must opt into this boundary; the default refuses before changing publication state.
    /// </summary>
    ValueTask<PublicationActivationResult> ActivateMaterialAsync(
        PublicationMaterialActivationRequest request,
        CancellationToken cancellationToken = default) =>
        cancellationToken.IsCancellationRequested ? ValueTask.FromCanceled<PublicationActivationResult>(cancellationToken) :
            ValueTask.FromException<PublicationActivationResult>(new NotSupportedException("This publication activator does not support material-neutral activation."));

    /// <summary>
    /// Makes sure the activation the slot names serves (<c>IWorkflowActivationCoordinator.EnsureServingAsync</c>), then
    /// brings the publication journal into line with the slot (#2223). A process that stops after the runtime's commit
    /// leaves the slot's publication a <see cref="PublicationStatus.Candidate"/> and the one it replaced
    /// <see cref="PublicationStatus.Active"/>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Once the slot's activation serves, its publication becomes <see cref="PublicationStatus.Active"/> with an
    /// activation time, and every other active publication of the slot whose source reference the runtime has retired is
    /// <see cref="PublicationStatus.Retired"/>. Marking the slot's publication active is the last write, both here and in
    /// <see cref="ActivateAsync"/>, so a process that stops part way leaves it lagging and the next completion finishes
    /// the job; when it is already active, the journal costs one read. Every transition is a status compare-and-swap,
    /// so a repeated or concurrent completion changes nothing more.
    /// </para>
    /// <para>
    /// The journal is left alone when completion fails, when the slot is empty or owned by another activation source,
    /// when the slot moved during completion, and when the slot's publication has failed or its source reference is
    /// retired: none of those is a publication that serves.
    /// </para>
    /// </remarks>
    ValueTask<PublicationCompletionResult> CompleteAsync(
        string workflowDefinitionId,
        string slotName,
        CancellationToken cancellationToken = default);
}

/// <summary>Durable, idempotent prepare/activate/remove intents for one publication's serving projections.</summary>
/// <remarks>
/// Nothing writes intents any more. Their only writer, <c>PublicationProjectionReconciler</c>, had not been registered
/// since activation moved to the runtime <c>IWorkflowActivationCoordinator</c>, and was removed (#2193). The contract
/// and its EF table stay so existing rows remain readable; removing them is a pending schema decision.
/// </remarks>
public interface IPublicationProjectionIntentStore
{
    ValueTask SaveAsync(PublicationProjectionIntent intent, CancellationToken cancellationToken = default);
    ValueTask<PublicationProjectionIntent?> FindAsync(string intentId, CancellationToken cancellationToken = default);
    ValueTask<IReadOnlyCollection<PublicationProjectionIntent>> ListByPublicationAsync(string publicationId, CancellationToken cancellationToken = default);
    ValueTask<PublicationProjectionIntentTransitionResult> TryTransitionAsync(
        PublicationProjectionIntent intent,
        PublicationProjectionIntentStatus expectedStatus,
        CancellationToken cancellationToken = default);
}
