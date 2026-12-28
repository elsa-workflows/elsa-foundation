using Elsa.Workflows.Engine.Durable;
using Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;
using Elsa.Workflows.Engine.Actors;
using ActorCore = Elsa.Actors.Core;
using Contract = Elsa.Workflows.Engine.Core;

namespace Elsa.Workflows.Engine.Persistence.Server;

/// <summary>
/// The Foundation's ingress and reads on a store: durable starts of the configured actor type,
/// ordinary sends to exact root references, and the reads of those roots. With <see cref="ServerDirectRequests"/>, on a
/// store with held replies, a request starts a root or sends to one and holds its caller until the owner answers.
/// </summary>
public sealed class ServerFoundation : ActorCore.IIngress, ActorCore.IActorReads, Contract.IActorTerminalOutputReads,
    ActorCore.IActorSequencedJournalReads, Contract.IActorPlaybackReads,
    ActorCore.IActorRetentionPolicies, ActorCore.IActorParkInboxReads, Contract.IActorRecordedValues, ICommittedRootStateReads,
    ActorCore.IActorCommittedStateReads, ActorCore.IActorCommittedRetirementReads, IPendingRootStartReads
{
    ValueTask<IReadOnlyList<PendingRootStartHeader>> IPendingRootStartReads.ReadPendingStartsAsync(ActorCore.BoundScope scope,
        string? after, int limit, CancellationToken token) =>
        reads.ReadPendingStartsAsync(scope, after, limit, token);

    private readonly RootAdmission admission;
    private readonly RootReads reads;
    private readonly Func<ActorCore.BoundScope, string, bool>? authorizeOperator;
    private readonly Func<ActorCore.BoundScope, ActorCore.ActorRef, string, bool>? authorizeExactOperator;
    private readonly ServerDirectRequests? directRequests;
    private readonly ServerRootIngress ingress;
    private readonly string actorType;

    /// <summary>The held requests of this Foundation, and the transport its owner answers through: null without held replies.</summary>
    public ServerDirectRequests? Requests => directRequests;

    internal ServerFoundation(RootAdmission admission, RootReads reads, string actorType,
        Func<ActorCore.BoundScope, string, bool>? authorizeOperator = null, ServerDirectRequests? directRequests = null,
        Func<ActorCore.BoundScope, ActorCore.ActorRef, string, bool>? authorizeExactOperator = null)
    {
        (this.admission, this.reads, this.authorizeOperator, this.directRequests) = (admission, reads, authorizeOperator, directRequests);
        this.authorizeExactOperator = authorizeExactOperator;
        this.actorType = actorType;
        ingress = new(admission, actorType,
            (scope, actor) => authorizeExactOperator?.Invoke(scope, actor, ActorCore.Kinds.Terminate) == true,
            (scope, actor) => authorizeExactOperator?.Invoke(scope, actor, ActorCore.Kinds.Delete) == true,
            authorizeRecover: (scope, actor) => authorizeExactOperator?.Invoke(scope, actor, ActorCore.Kinds.Recover) == true);
    }

    public async ValueTask<ActorCore.Admission> SendAsync(ActorCore.BoundScope scope, ActorCore.Target target, string id, string kind,
        string? payload = null, ActorCore.AddOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(id);
        ArgumentNullException.ThrowIfNull(kind);
        if ((kind is ActorCore.Kinds.Suspend or ActorCore.Kinds.Resume || kind == ActorCore.Kinds.Terminate && payload is null) &&
            target is not ActorCore.Target.Event)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (target is not ActorCore.Target.Ref exact || payload is not null || !FoundationMetadataLimits.IsOutsideMessageId(id) ||
                !FoundationRootCreator.IsGeneratedReference(exact.Actor.Id) ||
                (authorizeExactOperator?.Invoke(scope, exact.Actor, kind) ?? authorizeOperator?.Invoke(scope, kind)) != true)
                return new(ActorCore.AdmissionOutcome.Refused);
            try
            {
                // Suspend and Resume take no selection. A Terminate without one is refused.
                return (await admission.OperateAsync(new(scope.Tenant, exact.Actor.Id, id, kind, Selection: null)
                {
                    Due = options?.DueAt, KeepFor = options?.KeepFor, ExactTarget = authorizeExactOperator is not null
                }, cancellationToken))!;
            }
            catch (RootAdmissionRefused refusal) { return refusal.Admission; }
        }
        return await ingress.SendAsync(scope, target, id, kind, payload, options, cancellationToken);
    }

    ValueTask<ActorCore.ActorRetentionPolicy> ActorCore.IActorRetentionPolicies.ReadRetentionPolicyAsync(
        ActorCore.BoundScope scope, CancellationToken cancellationToken) =>
        reads.ReadRetentionPolicyAsync(scope, actorType, cancellationToken);

    ValueTask<ActorCore.ActorRetentionPolicyChange> ActorCore.IActorRetentionPolicies.TryApplyRetentionPolicyAsync(
        ActorCore.BoundScope scope, long expectedRevision, ActorCore.ActorRetentionWindows proposed, long automaticNewlyEligibleLimit,
        string? confirmation, CancellationToken cancellationToken) =>
        reads.TryApplyRetentionPolicyAsync(scope, actorType, expectedRevision, proposed, automaticNewlyEligibleLimit, confirmation, cancellationToken);

    ValueTask<ActorCore.ActorRetentionPage> ActorCore.IActorRetentionPolicies.DeleteExpiredAsync(ActorCore.BoundScope scope,
        ActorCore.IActorType actor, int limit, ActorCore.ActorRetentionCursor? from, CancellationToken cancellationToken) =>
        reads.DeleteExpiredAsync(scope, actorType, actor, limit, from, cancellationToken);

    ValueTask<IReadOnlyList<Contract.ActorRecordedValue>> Contract.IActorRecordedValues.ListRecordedValuesAsync(ActorCore.BoundScope scope,
        ActorCore.ActorRef actor, string activityExecution, CancellationToken token) =>
        reads.ListRecordedValuesAsync(scope, actor, activityExecution, token);

    ValueTask<Contract.ActorRecordedValuePayload?> Contract.IActorRecordedValues.ReadRecordedValueAsync(ActorCore.BoundScope scope,
        ActorCore.ActorRef actor, string activityExecution, long revision, int ordinal, string subject, string correlation, CancellationToken token) =>
        reads.ReadRecordedValueAsync(scope, actor, activityExecution, revision, ordinal, subject, correlation, token);

    ValueTask<bool> Contract.IActorRecordedValues.EraseRecordedValueAsync(ActorCore.BoundScope scope, ActorCore.ActorRef actor,
        string activityExecution, long revision, int ordinal, CancellationToken token) =>
        reads.EraseRecordedValueAsync(scope, actor, activityExecution, revision, ordinal, token);

    ValueTask<int> Contract.IActorRecordedValues.ExpireRecordedValuesAsync(ActorCore.BoundScope scope, CancellationToken token) =>
        reads.ExpireRecordedValuesAsync(scope, token);

    ValueTask<Contract.ActorTerminalOutput?> Contract.IActorTerminalOutputReads.ReadTerminalOutputAsync(ActorCore.BoundScope scope, ActorCore.ActorRef actor,
        long endedAt, bool includeValues, CancellationToken cancellationToken) =>
        reads.ReadTerminalOutputAsync(scope, actor, endedAt, includeValues, cancellationToken);

    ValueTask<bool> ActorCore.IActorParkInboxReads.CanRetryParkDeliveryAsync(ActorCore.BoundScope scope, ActorCore.ActorRef actor,
        string selection, CancellationToken cancellationToken) => reads.CanRetryParkDeliveryAsync(scope, actor, selection, cancellationToken);

    ValueTask<ActorCore.Page<ActorCore.ParkInboxEntry>?> ActorCore.IActorParkInboxReads.ReadParkInboxAsync(
        ActorCore.BoundScope scope, ActorCore.ActorRef actor, string selection, ActorCore.PageToken? from,
        CancellationToken cancellationToken) => reads.ReadParkInboxAsync(scope, actor, selection, from, cancellationToken);

    ValueTask<Contract.ActorPlaybackPage?> Contract.IActorPlaybackReads.ReadPlaybackAsync(ActorCore.BoundScope scope, ActorCore.ActorRef actor,
        Contract.ActorPlaybackQuery query, CancellationToken cancellationToken) => reads.ReadPlaybackAsync(scope, actor, query, cancellationToken);

    ValueTask<ActorCore.ActorSequencedJournalPage?> ActorCore.IActorSequencedJournalReads.ReadSequencedJournalAsync(
        ActorCore.BoundScope scope, ActorCore.ActorRef actor, long afterSequence, long? upperSequence, int limit,
        CancellationToken cancellationToken) => reads.ReadSequencedJournalAsync(scope, actor, afterSequence, upperSequence, limit, cancellationToken);

    public ValueTask<ActorCore.ActorView?> GetAsync(ActorCore.BoundScope scope, ActorCore.ActorRef actor,
        CancellationToken cancellationToken = default) => reads.GetAsync(scope, actor, cancellationToken);

    ValueTask<bool> ActorCore.IActorCommittedRetirementReads.HasCommittedRetirementAsync(ActorCore.BoundScope scope,
        ActorCore.ActorRef actor, CancellationToken cancellationToken) => reads.HasCommittedRetirementAsync(scope, actor, cancellationToken);

    ValueTask<ActorCore.CommittedActorCheckpoint?> ActorCore.IActorCommittedStateReads.ReadCommittedStateAsync(ActorCore.BoundScope scope,
        ActorCore.ActorRef actor, CancellationToken cancellationToken) => reads.ReadInspectedStateAsync(scope, actor, cancellationToken);

    ValueTask<(string TypeData, string? State, ActorCore.ActorStatus Status)?> ICommittedRootStateReads.ReadCommittedStateAsync(
        ActorCore.BoundScope scope, ActorCore.ActorRef actor, CancellationToken cancellationToken) =>
        reads.ReadCommittedStateAsync(scope, actor, cancellationToken);

    public ValueTask<ActorCore.Page<ActorCore.JournalEntry>> TailAsync(ActorCore.BoundScope scope, ActorCore.ActorRef actor,
        ActorCore.PageToken? from = null, CancellationToken cancellationToken = default) =>
        reads.TailAsync(scope, actor, from, cancellationToken);

    public ValueTask<ActorCore.Reply> RequestAsync(ActorCore.BoundScope scope, ActorCore.Target target, string id, string kind,
        string? payload, ActorCore.AddOptions? add, ActorCore.RequestOptions request, CancellationToken cancellationToken = default)
    {
        if (directRequests is null || target is not (ActorCore.Target.Ref or ActorCore.Target.Start or ActorCore.Target.Event))
            throw new NotSupportedException("This preview holds requests only with a reply-capable store and its direct requests.");
        // Classify operator commands only when addressed to an exact reference.
        if (target is not ActorCore.Target.Ref exact || authorizeExactOperator is null || !ActorCore.Kinds.IsCommand(kind))
            return directRequests.RequestAsync(scope, target, id, kind, payload, add, request, cancellationToken);

        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();
        if (request.Inline || request.ReleaseBeforeCommit || request.Ambient is not null)
            return ValueTask.FromResult(new ActorCore.Reply(null, null, Error: "invalid operator request"));
        if (add?.DueAt is not null)
            return ValueTask.FromResult(new ActorCore.Reply(null, null, Error: "requests cannot set a due time"));
        if (kind == ActorCore.Kinds.Recover || !ingress.Authorizes(scope, exact.Actor, kind))
            return ValueTask.FromResult(new ActorCore.Reply(null, null, Error: "missing"));

        return directRequests.RequestOperatorAsync(scope, exact.Actor, id, add, request,
            (caller, token) => ingress.AdmitHeldOperatorAsync(scope, exact.Actor, id, kind, payload, add, caller, token), cancellationToken);
    }

    public ValueTask<ActorCore.Page<ActorCore.ActorView>> ListAsync(ActorCore.BoundScope scope, ActorCore.ActorQuery query,
        ActorCore.PageToken? from = null, CancellationToken cancellationToken = default) =>
        reads.ListAsync(scope, query, from, cancellationToken);

    public ValueTask<ActorCore.Page<ActorCore.DeliveryView>> InboxAsync(ActorCore.BoundScope scope, ActorCore.ActorRef actor,
        ActorCore.PageToken? from = null, CancellationToken cancellationToken = default) =>
        reads.InboxAsync(scope, actor, from, cancellationToken);
}
