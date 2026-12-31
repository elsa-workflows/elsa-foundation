using Elsa.AI.Core.Context;
using Elsa.AI.Core.Audit;
using Elsa.AI.Core.Contributions;
using Elsa.AI.Core.Policy;
using Elsa.AI.Core.Proposals;
using Elsa.AI.Core.Storage;
using Elsa.AI.Core.Turns;
using static Elsa.AI.Core.AssistantIds;

namespace Elsa.AI.Core.Sessions;

/// <summary>
/// The default session owner. Each session row's monitor orders message insertion, the session's policy and
/// policy revision, and the claims of work admitted under that policy.
/// </summary>
/// <remarks>
/// <para>
/// Every change is written through <see cref="IAssistantSessionRecordStore"/>: take the session's async write gate,
/// await the record write, then apply the change in memory under the row monitor. A monitor is never held across an
/// await. A session this owner has not loaded is hydrated from the store, once, under the same gate, and every
/// operation hydrates before it acts. Claim acquisition and policy changes serialize on the gate, so a claim
/// acquired while a policy write is in flight waits and then reads the new revision. Lock order: call key, proposal
/// gate, session write gate, row monitor; hydration never takes a proposal gate. Claims are process-local tokens:
/// releasing one needs no hydration, because a row that is not loaded holds none.
/// </para>
/// <para>
/// When an audit ownership association is installed, each new session is associated with its actor and tenant
/// before the row exists or any record for it is emitted. The association has no dependency on this service.
/// </para>
/// </remarks>
internal sealed class InMemoryAssistantSessionService(IAssistantAuditSink auditSink, TimeProvider? clock = null, IAssistantAuditOwnership? auditOwnership = null,
    IAssistantSessionRecordStore? recordStore = null, InMemoryAssistantProposalStore? proposalStore = null, IAssistantTurnRegistry? turns = null)
    : IAssistantSessionService, IAssistantSessionPolicyParticipant, IDisposable, IAsyncDisposable
{
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly LoadedAssistantSessions _sessions = new(recordStore ?? new InMemoryAssistantSessionRecordStore(clock),
        clock ?? TimeProvider.System, auditSink, proposalStore, turns);

    InMemoryAssistantSessionService? IAssistantSessionPolicyParticipant.PolicyOwner => this;

    /// <summary>The record store this owner writes through.</summary>
    internal IAssistantSessionRecordStore RecordStore => _sessions.Store;

    public async Task<AssistantSession> CreateAsync(AssistantSessionCreateRequest request, CancellationToken cancellationToken = default)
    {
        // Refused before any audit owner is associated or anything recorded, whatever the record store.
        if (request.Workspace is { Length: > AssistantSessionCreateRequest.MaxWorkspaceLength })
            throw new ArgumentException($"The workspace exceeds {AssistantSessionCreateRequest.MaxWorkspaceLength} characters.", nameof(request));
        if (request.ContinuedFrom is { Length: > AssistantSessionCreateRequest.MaxContinuedFromLength })
            throw new ArgumentException($"The continued session identity exceeds {AssistantSessionCreateRequest.MaxContinuedFromLength} characters.", nameof(request));
        var now = _clock.GetUtcNow();
        var session = new AssistantSession(
            NewId(),
            request.Title,
            request.TenantId,
            request.ActorId,
            request.ConversationId,
            request.ProviderId,
            request.Mode,
            request.Policy ?? AssistantPolicy.Default,
            AssistantSessionStatus.Active,
            now,
            now,
            now.AddHours(8),
            request.Metadata)
        { PolicyRevision = LoadedAssistantSession.InitialPolicyRevision, Workspace = request.Workspace, ContinuedFrom = request.ContinuedFrom };

        // A blank owner cannot be associated; such a session stays ineligible for owner-scoped audit queries.
        if (auditOwnership is not null && !string.IsNullOrWhiteSpace(session.ActorId) && !string.IsNullOrWhiteSpace(session.TenantId)
            && !await auditOwnership.AssociateAsync(session.Id, session.ActorId, session.TenantId, cancellationToken))
            throw new AssistantContributionException("The new session identity is already associated with another audit owner.");
        await _sessions.CreateAsync(session, cancellationToken);

        await auditSink.EmitAsync(new(
            NewId(),
            AssistantAuditEventKind.SessionCreated,
            session.Id,
            session.ActorId,
            "Assistant session created.",
            now,
            new Dictionary<string, string> { ["providerId"] = session.ProviderId }), cancellationToken);

        return session;
    }

    public async Task<AssistantSession?> FindAsync(string sessionId, CancellationToken cancellationToken = default)
    {
        if (await _sessions.FindAsync(sessionId, cancellationToken) is not { } row)
            return null;
        lock (row)
            return row.Session;
    }

    /// <summary>
    /// The owner of a loaded row, or else the record store's plain owner columns. Nothing is hydrated, no ownership is
    /// taken and nothing is written, so a caller authorized on it cannot cause settlement or a takeover.
    /// </summary>
    public async Task<AssistantSessionOwner?> FindOwnerAsync(string sessionId, CancellationToken cancellationToken = default)
    {
        if (_sessions.TryGet(sessionId, out var row))
            lock (row)
                return new(row.Session.ActorId, row.Session.TenantId);
        return await RecordStore.FindOwnerAsync(sessionId, cancellationToken);
    }

    /// <summary>The session that records a proposal, read from the record store without hydrating it.</summary>
    internal Task<string?> FindProposalSessionAsync(string proposalId, CancellationToken cancellationToken = default)
        => RecordStore.FindProposalSessionAsync(proposalId, cancellationToken);

    public async Task<AssistantMessage> AddMessageAsync(string sessionId, AssistantMessageCreateRequest request, CancellationToken cancellationToken = default)
    {
        if (await _sessions.FindAsync(sessionId, cancellationToken) is not { } loaded)
            throw new InvalidOperationException($"Assistant session '{sessionId}' was not found.");
        sessionId = loaded.Session.Id;

        var message = new AssistantMessage(
            NewId(),
            sessionId,
            request.Role,
            request.Content,
            request.Status,
            request.CapabilityId,
            DateTimeOffset.UtcNow,
            null,
            null,
            request.ContextAttachmentIds,
            [],
            request.Context)
        {
            RequestId = request.RequestId,
            Source = request.Source,
            Client = request.Client,
            PromptMode = request.PromptMode,
            DeliveryFingerprint = request.DeliveryFingerprint,
            ToolResults = Array.AsReadOnly(request.ToolResults.ToArray()),
            HasDisclosureProvenance = request.HasDisclosureProvenance || request.Role == AssistantMessageRole.User,
            DisclosureHistory = request.DisclosureHistory is null ? null : AssistantDisclosureHistory.Freeze(request.DisclosureHistory)
        };
        // Canonical records are computed before the row monitor is taken; only snapshots the session has not recorded are written.
        var snapshots = message.DisclosureHistory?.Select(AssistantDisclosureHistory.Record).ToArray() ?? [];

        var (accepted, inserted) = await _sessions.CommitAsync<(AssistantMessage Message, bool Inserted)>(sessionId, () => throw new InvalidOperationException($"Assistant session '{sessionId}' was not found."), row =>
        {
            var messages = row.Messages;
            if (request.Role == AssistantMessageRole.Tool && !string.IsNullOrEmpty(request.RequestId))
            {
                var existing = messages.FirstOrDefault(x => x.Role == AssistantMessageRole.Tool && x.RequestId == request.RequestId);
                if (existing is not null)
                {
                    if (!string.IsNullOrEmpty(request.DeliveryFingerprint) && existing.DeliveryFingerprint == request.DeliveryFingerprint)
                        return new((existing, false));
                    throw new AssistantContributionException("An observed tool outcome cannot change its original invocation identity or evidence.");
                }
            }
            if (request.Role == AssistantMessageRole.User && !string.IsNullOrWhiteSpace(request.RequestId))
            {
                var existing = messages.FirstOrDefault(x => x.Role == AssistantMessageRole.User && x.RequestId == request.RequestId);
                if (existing is not null)
                {
                    if (!string.IsNullOrEmpty(request.DeliveryFingerprint) && existing.DeliveryFingerprint == request.DeliveryFingerprint)
                        return new((existing, false));
                    throw new AssistantContributionException("A prompt delivery identity was reused with different input.");
                }
            }
            // Replaceable evaluators/collectors authorized this delivery under the whole policy they read.
            if (request.ExpectedPolicyRevision is { } expected && expected != row.Revision)
                throw new AssistantSessionPolicyChangedException(sessionId, expected, row.Revision);
            if (request.Role == AssistantMessageRole.User && messages.Any(x => x.Role == AssistantMessageRole.User && x.Status is AssistantMessageStatus.Pending or AssistantMessageStatus.Streaming))
                throw new AssistantContributionException("Another prompt remains pending in this session.");
            // Attribution is the policy current at this atomic insertion; a later change never relabels it.
            var attributed = row.Intern(message with { AcceptedPolicy = row.State });
            var added = row.Unrecorded(snapshots);
            return new((attributed, true), new AssistantSessionRecordWrite(sessionId, row.Fence) { Messages = [AssistantRecordedHistory.ToRecord(attributed)], Snapshots = added }, () =>
            {
                if (request.Role == AssistantMessageRole.User && request.Status == AssistantMessageStatus.Pending)
                    row.Bind(row.NewClaim(AssistantSessionClaimKind.Prompt, null), LoadedAssistantSession.PromptKey(attributed.Id));
                row.Recorded(attributed.DisclosureHistory);
                messages.Add(attributed);
            });
        }, cancellationToken);
        if (!inserted)
            return accepted;

        await auditSink.EmitAsync(new(
            NewId(),
            AssistantAuditEventKind.MessageAccepted,
            sessionId,
            null,
            "Assistant message accepted.",
            accepted.CreatedAt,
            new Dictionary<string, string> { ["messageId"] = accepted.Id, ["role"] = accepted.Role.ToString() }), cancellationToken);

        return accepted;
    }

    public async Task<AssistantMessage?> FindLatestMessageAsync(string sessionId, AssistantMessageRole? role = null, CancellationToken cancellationToken = default)
    {
        if (await _sessions.FindAsync(sessionId, cancellationToken) is not { } row)
            return null;

        lock (row)
        {
            return row.Messages.LastOrDefault(x => role is null || x.Role == role);
        }
    }

    public async Task SetMessageStatusAsync(string sessionId, string messageId, AssistantMessageStatus status, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await _sessions.CommitAsync(sessionId, () => false, row => PlanMessageStatus(row, messageId, null, status, null), cancellationToken);
    }

    /// <summary>
    /// Withdraws a prompt that never started. Under the session write gate, the prompt must still be Pending and no turn may
    /// be registered for the session: a registered turn may be about to start it, and a start's own compare-and-set from
    /// Pending cannot interleave with this one. The prompt becomes Cancelled with reason <c>withdrawn</c> and its Prompt
    /// claim is released.
    /// </summary>
    public Task<AssistantResult<AssistantMessage>> WithdrawMessageAsync(string sessionId, string messageId, CancellationToken cancellationToken = default)
        => _sessions.CommitAsync<AssistantResult<AssistantMessage>>(sessionId,
            () => AssistantResult<AssistantMessage>.Failure("assistant.session.not_found", $"Assistant session '{sessionId}' was not found.", 404), row =>
            {
                var message = row.Messages.FirstOrDefault(x => string.Equals(x.Id, messageId, StringComparison.Ordinal));
                if (message is not { Role: AssistantMessageRole.User })
                    return new(AssistantResult<AssistantMessage>.Failure("assistant.message.not_found", $"Assistant message '{messageId}' was not found in session '{sessionId}'.", 404));
                if (message.Status != AssistantMessageStatus.Pending || turns?.IsActive(row.Session.Id) == true)
                    return new(AssistantResult<AssistantMessage>.Failure("assistant.message.not_pending", "The prompt is not waiting to start, so it cannot be withdrawn.", 409));
                var planned = PlanMessageStatus(row, messageId, AssistantMessageStatus.Pending, AssistantMessageStatus.Cancelled, AssistantMessageStatusReasons.Withdrawn);
                // A prompt has no disclosure history, so its record holds the complete message.
                return new(AssistantResult<AssistantMessage>.Success(planned.Write!.Messages[0].Message), planned.Write, planned.Apply);
            }, cancellationToken);

    /// <summary>The record store's owner-scoped list; it filters by owner before it orders and limits, and decodes no payload.</summary>
    public async Task<AssistantSessionListResult> ListOwnedAsync(AssistantSessionOwnerQuery query, CancellationToken cancellationToken = default)
        => new(AssistantSessionQueryOutcome.Succeeded, await RecordStore.ListOwnedAsync(query, cancellationToken));

    /// <summary>
    /// Compare-and-set of one message's status: changes it only while it still has <paramref name="expected"/>.
    /// False when the message is missing or another transition moved it first.
    /// </summary>
    internal Task<bool> TrySetMessageStatusAsync(string sessionId, string messageId, AssistantMessageStatus expected, AssistantMessageStatus status,
        string? reason = null, CancellationToken cancellationToken = default)
        => _sessions.CommitAsync(sessionId, () => false, row => PlanMessageStatus(row, messageId, expected, status, reason), cancellationToken);

    public async Task<IReadOnlyCollection<AssistantMessage>> ListMessagesAsync(string sessionId, CancellationToken cancellationToken = default)
    {
        if (await _sessions.FindAsync(sessionId, cancellationToken) is not { } row)
            return [];

        lock (row)
            return row.Messages.ToList();
    }

    public async Task<AssistantMessage?> FindMessageAsync(string sessionId, string messageId, CancellationToken cancellationToken = default)
    {
        if (await _sessions.FindAsync(sessionId, cancellationToken) is not { } row)
            return null;

        lock (row)
            return row.Messages.FirstOrDefault(x => string.Equals(x.Id, messageId, StringComparison.Ordinal));
    }

    public async Task AddContextAsync(string sessionId, IReadOnlyCollection<AssistantContextAttachment> attachments, CancellationToken cancellationToken = default)
    {
        if (attachments.Count == 0)
            return;

        await _sessions.CommitAsync<bool>(sessionId, () => throw new InvalidOperationException($"Assistant session '{sessionId}' was not found."), row =>
        {
            var existingIds = row.Context.Select(x => x.Id).ToHashSet(StringComparer.Ordinal);
            var added = attachments.Where(x => existingIds.Add(x.Id)).ToArray();
            return added.Length == 0
                ? new(true)
                : new(true, new AssistantSessionRecordWrite(row.Session.Id, row.Fence) { Context = added }, () => row.Context.AddRange(added));
        }, cancellationToken);
    }

    public async Task<IReadOnlyCollection<AssistantContextAttachment>> ListContextAsync(string sessionId, CancellationToken cancellationToken = default)
    {
        if (await _sessions.FindAsync(sessionId, cancellationToken) is not { } row)
            return [];

        lock (row)
            return row.Context.ToList();
    }

    /// <summary>
    /// Records the documented session limit a turn was refused at, so the session summary and detail report it after a
    /// reload. Nothing else changes: no provenance is erased, no budget reset and nothing replayed. Repeating the same limit
    /// writes nothing.
    /// </summary>
    internal Task RecordLimitAsync(string sessionId, string limit, CancellationToken cancellationToken = default)
        => _sessions.CommitAsync<bool>(sessionId, () => false, row =>
        {
            if (string.Equals(row.Session.LimitReached, limit, StringComparison.Ordinal)) return new(false);
            var limited = row.Session with { LimitReached = limit, UpdatedAt = _clock.GetUtcNow() };
            return new(true, new AssistantSessionRecordWrite(row.Session.Id, row.Fence) { Session = limited }, () => row.Session = limited);
        }, cancellationToken);

    /// <summary>Acquires an unkeyed claim under the session write gate; null when the session is not recorded.</summary>
    internal Task<AssistantSessionClaim?> AcquireAsync(string sessionId, AssistantSessionClaimKind kind, CancellationToken cancellationToken = default)
    {
        if (kind is AssistantSessionClaimKind.Prompt or AssistantSessionClaimKind.Proposal or AssistantSessionClaimKind.Pause)
            throw new ArgumentOutOfRangeException(nameof(kind), kind, "Keyed claims are acquired through their owning transition.");
        if (kind == AssistantSessionClaimKind.Foreground) _sessions.EnsureRenewal();
        return _sessions.CommitAsync<AssistantSessionClaim?>(sessionId, () => null, row => new(row.NewClaim(kind, null)), cancellationToken);
    }

    /// <summary>Acquires a provisional proposal claim before store insertion; it records the prepared deadline.</summary>
    internal Task<AssistantSessionClaim?> AcquireProposalAsync(string sessionId, DateTimeOffset? deadline, CancellationToken cancellationToken = default)
        => _sessions.CommitAsync<AssistantSessionClaim?>(sessionId, () => null, row => new(row.NewClaim(AssistantSessionClaimKind.Proposal, deadline)), cancellationToken);

    /// <summary>
    /// Gives a recorded, unsettled proposal its claim on the session's current row, as hydration rebuilds it, when the
    /// provisional claim could not be bound because its row was replaced between acquisition and insertion. An existing
    /// claim (for example, one a newer hydration rebuilt from the record) is kept.
    /// </summary>
    internal Task EnsureProposalClaimAsync(string sessionId, string proposalId, DateTimeOffset? deadline, CancellationToken cancellationToken = default)
        => _sessions.CommitAsync<bool>(sessionId, () => false, row =>
        {
            if (row.Find(LoadedAssistantSession.ProposalKey(proposalId)) is null)
                row.Bind(row.NewClaim(AssistantSessionClaimKind.Proposal, deadline), LoadedAssistantSession.ProposalKey(proposalId));
            return new(true);
        }, cancellationToken);

    /// <summary>Binds a provisional proposal claim to its inserted proposal identity.</summary>
    internal bool BindProposal(AssistantSessionClaim claim, string proposalId)
    {
        if (claim.Kind != AssistantSessionClaimKind.Proposal || !_sessions.TryGet(claim.SessionId, out var row)) return false;
        lock (row) return row.Bind(claim, LoadedAssistantSession.ProposalKey(proposalId));
    }

    /// <summary>
    /// Checks that the proposal's claim may still authorize dispatch; false refuses a pre-dispatch claim past its
    /// deadline, and a session that is not recorded, which can never authorize dispatch. Nothing is marked.
    /// </summary>
    internal Task<bool> MarkProposalDispatchedAsync(string sessionId, string proposalId, CancellationToken cancellationToken = default)
        => DispatchProposalAsync(sessionId, proposalId, null, cancellationToken);

    /// <summary>
    /// Under the session write gate: checks that the proposal's claim may still authorize dispatch, awaits the
    /// <paramref name="executing"/> transition's write (the recorded Executing status), applies it, and only then marks the
    /// claim dispatched with a live executor. A refused or failed write leaves the claim exactly as it was, so a dispatch
    /// that never happened can never keep the session busy or its lease renewed. False refuses a pre-dispatch claim past
    /// its deadline, and a session that is not recorded.
    /// </summary>
    internal Task<bool> DispatchProposalAsync(string sessionId, string proposalId, Func<AssistantSessionFence, AssistantSessionTransition<bool>>? executing,
        CancellationToken cancellationToken = default)
        => _sessions.RunAsync(sessionId, async row =>
        {
            if (row is null) return false;
            AssistantSessionClaim? claim;
            AssistantSessionFence fence;
            lock (row)
            {
                // Every unsettled proposal of a loaded row holds a claim, so a missing one means this process does not hold the
                // proposal's current state (for example, another process settled it); it can never authorize dispatch.
                claim = row.Find(LoadedAssistantSession.ProposalKey(proposalId));
                // An expired pre-dispatch claim no longer counts as busy, so it cannot authorize dispatch.
                if (claim is null || !claim.Dispatched && claim.Deadline is { } deadline && deadline <= _clock.GetUtcNow()) return false;
                fence = row.Fence;
            }
            if (executing is null) return true;
            // The plan runs and its change applies outside the row monitor, as every collaborator transition does.
            var planned = executing(fence);
            if (planned.Write is { } write) await _sessions.WriteThroughAsync(sessionId, row, write);
            planned.Apply?.Invoke();
            lock (row)
            {
                claim.Dispatched = true;
                claim.Executing = true;
            }
            _sessions.EnsureRenewal();
            return true;
        }, cancellationToken);

    /// <summary>The proposal's executor returned (or failed): its claim no longer needs its lease renewed for it.</summary>
    internal void EndExecution(string sessionId, string proposalId)
    {
        if (!_sessions.TryGet(sessionId, out var row)) return;
        lock (row)
            if (row.Find(LoadedAssistantSession.ProposalKey(proposalId)) is { } claim)
                claim.Executing = false;
    }

    /// <summary>One proposal's current record, read from the record store without hydrating or changing anything; null when it is not recorded.</summary>
    internal async Task<AssistantProposalRecord?> LoadProposalRecordAsync(string sessionId, string proposalId, CancellationToken cancellationToken = default)
        => (await RecordStore.LoadAsync(sessionId, cancellationToken))?.Proposals.FirstOrDefault(x => string.Equals(x.Proposal.Id, proposalId, StringComparison.Ordinal));

    /// <summary>Releases the claim bound to this proposal identity, if any.</summary>
    internal void ReleaseProposal(string sessionId, string proposalId)
    {
        if (!_sessions.TryGet(sessionId, out var row)) return;
        lock (row)
            if (row.Find(LoadedAssistantSession.ProposalKey(proposalId)) is { } claim)
                row.Release(claim);
    }

    /// <summary>Returns the retained pause claim, acquiring it under the session write gate when absent.</summary>
    internal Task<AssistantSessionClaim?> EnsurePauseAsync(string sessionId, CancellationToken cancellationToken = default)
        => _sessions.CommitAsync<AssistantSessionClaim?>(sessionId, () => null, row => new(row.EnsurePause()), cancellationToken);

    /// <summary>The currently retained pause claim, if any.</summary>
    internal AssistantSessionClaim? FindPause(string sessionId)
    {
        if (!_sessions.TryGet(sessionId, out var row)) return null;
        lock (row) return row.Pause;
    }

    /// <summary>
    /// Records the paused turn on its session's record and, in the same transition, the session's Pause claim, so the
    /// recorded pause and the claim that keeps its policy never come apart.
    /// </summary>
    internal Task SavePausedTurnAsync(AssistantPausedTurn state, CancellationToken cancellationToken = default)
    {
        var snapshots = state.DisclosureHistory?.Select(AssistantDisclosureHistory.Record).ToArray() ?? [];
        return _sessions.CommitAsync<bool>(state.SessionId, () => throw new InvalidOperationException($"Assistant session '{state.SessionId}' was not found."), row =>
        {
            var interned = row.Intern(state);
            var added = row.Unrecorded(snapshots);
            return new(true, new AssistantSessionRecordWrite(row.Session.Id, row.Fence) { PausedTurn = AssistantRecordedHistory.ToRecord(interned), Snapshots = added }, () =>
            {
                row.Recorded(interned.DisclosureHistory);
                row.PausedTurn = interned;
                row.EnsurePause();
            });
        }, cancellationToken);
    }

    /// <summary>The session's recorded paused turn, after hydrating the session; null when there is none.</summary>
    internal async Task<AssistantPausedTurn?> FindPausedTurnAsync(string sessionId, CancellationToken cancellationToken = default)
    {
        if (await _sessions.FindAsync(sessionId, cancellationToken) is not { } row)
            return null;
        lock (row)
            return row.PausedTurn;
    }

    /// <summary>Removes the session's recorded paused turn. Its Pause claim is released by the continuation that observed it.</summary>
    internal Task RemovePausedTurnAsync(string sessionId, CancellationToken cancellationToken = default)
        => _sessions.CommitAsync<bool>(sessionId, () => false, row => row.PausedTurn is null
            ? new(false)
            : new(true, new AssistantSessionRecordWrite(row.Session.Id, row.Fence) { RemovePausedTurn = true }, () => row.PausedTurn = null), cancellationToken);

    /// <summary>Releases exactly this token. A released or superseded token is a no-op.</summary>
    internal void Release(AssistantSessionClaim claim)
    {
        if (!_sessions.TryGet(claim.SessionId, out var row)) return;
        lock (row) row.Release(claim);
    }

    /// <summary>The session's current policy revision after hydrating it; null when the session is not recorded.</summary>
    internal async Task<long?> CurrentRevisionAsync(string sessionId, CancellationToken cancellationToken = default)
    {
        if (await _sessions.FindAsync(sessionId, cancellationToken) is not { } row)
            return null;
        lock (row)
            return row.Revision;
    }

    /// <summary>Reads the session's current policy state for its owning actor and tenant.</summary>
    internal async Task<AssistantSessionPolicyResult> GetPolicyAsync(string sessionId, string actorId, string tenantId, CancellationToken cancellationToken = default)
    {
        if (await _sessions.FindAsync(sessionId, cancellationToken) is not { } row)
            return new(AssistantSessionPolicyOutcome.NotFound, null);
        lock (row)
            return Owned(row.Session, actorId, tenantId)
                ? new(AssistantSessionPolicyOutcome.Succeeded, row.State)
                : new(AssistantSessionPolicyOutcome.NotFound, null);
    }

    /// <summary>
    /// Applies one conditional autonomy change. The busy check, the awaited revision write and its application are one
    /// step under the session write gate, so no claim can be admitted between them.
    /// </summary>
    internal Task<AssistantSessionPolicyResult> ChangeAutonomyAsync(AssistantSessionAutonomyChangeRequest request, CancellationToken cancellationToken = default)
    {
        // 1. An undefined mode is refused before any session state is consulted.
        if (!Enum.IsDefined(request.RequestedMode))
            return Task.FromResult(new AssistantSessionPolicyResult(AssistantSessionPolicyOutcome.InvalidMode, null));
        return _sessions.CommitAsync<AssistantSessionPolicyResult>(request.SessionId, () => new AssistantSessionPolicyResult(AssistantSessionPolicyOutcome.NotFound, null), row =>
        {
            var session = row.Session;
            if (!Owned(session, request.ActorId, request.TenantId))
                return new(new(AssistantSessionPolicyOutcome.NotFound, null));
            var now = _clock.GetUtcNow();
            // 2. Closed or expired.
            if (session.Status != AssistantSessionStatus.Active || session.ExpiresAt is { } expires && expires <= now)
                return new(new(AssistantSessionPolicyOutcome.SessionClosed, null));
            // 3. Stale before any no-op comparison, so an old request cannot be acknowledged as current.
            if (request.ExpectedRevision != row.Revision)
                return new(new(AssistantSessionPolicyOutcome.StaleRevision, row.State));
            // 4. Admitted work owns the current policy.
            if (row.IsBusy(now))
                return new(new(AssistantSessionPolicyOutcome.Busy, row.State));
            // 5. Clamp to the current ceiling; 6. replace only the autonomy mode.
            var effective = session.Policy.Clamp(request.RequestedMode);
            if (effective == session.Policy.AutonomyMode)
                return new(new(AssistantSessionPolicyOutcome.Succeeded, row.State));
            // 7. A real change increments the revision; it is recorded before it governs anything.
            var revision = row.Revision + 1;
            var changed = session with
            {
                Policy = session.Policy with { AutonomyMode = effective },
                PolicyRevision = revision,
                UpdatedAt = now
            };
            return new(new(AssistantSessionPolicyOutcome.Succeeded, LoadedAssistantSession.StateOf(changed.Policy, revision)),
                new AssistantSessionRecordWrite(session.Id, row.Fence) { Session = changed }, () =>
                {
                    row.Revision = revision;
                    row.Session = changed;
                });
        }, cancellationToken);
    }

    /// <summary>
    /// One collaborator transition on a session aggregate, such as a proposal change: under the session write gate,
    /// <paramref name="plan"/> runs (outside the row monitor), its write is awaited, then its change is applied. A
    /// session that is not recorded receives a null fence; its plan's change is then applied in memory only.
    /// </summary>
    internal Task<T> CommitAsync<T>(string sessionId, Func<AssistantSessionFence?, AssistantSessionTransition<T>> plan, CancellationToken cancellationToken = default)
        => _sessions.RunAsync(sessionId, async row =>
        {
            AssistantSessionFence? fence = null;
            if (row is not null)
                lock (row) fence = row.Fence;
            var planned = plan(fence);
            if (row is not null && planned.Write is { } write) await _sessions.WriteThroughAsync(sessionId, row, write);
            planned.Apply?.Invoke();
            return planned.Result;
        }, cancellationToken);

    /// <summary>Hydrates the session that records a proposal this owner has not loaded; false when no recorded session holds it.</summary>
    internal async Task<bool> HydrateProposalAsync(string proposalId, CancellationToken cancellationToken = default)
        => await RecordStore.FindProposalSessionAsync(proposalId, cancellationToken) is { } sessionId && await _sessions.FindAsync(sessionId, cancellationToken) is not null;

    /// <summary>Hydrates a session this owner has not loaded; false when it is not recorded.</summary>
    internal async Task<bool> HydrateSessionAsync(string sessionId, CancellationToken cancellationToken = default)
        => await _sessions.FindAsync(sessionId, cancellationToken) is not null;

    /// <inheritdoc cref="LoadedAssistantSessions.RenewLeasesAsync"/>
    internal Task RenewLeasesAsync(CancellationToken cancellationToken = default) => _sessions.RenewLeasesAsync(cancellationToken);

    /// <inheritdoc cref="LoadedAssistantSessions.RenewalActive"/>
    internal bool RenewalActive => _sessions.RenewalActive;

    /// <inheritdoc cref="LoadedAssistantSessions.ShutDownAsync"/>
    internal Task ShutDownAsync() => _sessions.ShutDownAsync();

    /// <inheritdoc cref="LoadedAssistantSessions.Dispose"/>
    public void Dispose() => _sessions.Dispose();

    /// <inheritdoc cref="LoadedAssistantSessions.Dispose"/>
    public ValueTask DisposeAsync() => new(ShutDownAsync());

    private static AssistantSessionTransition<bool> PlanMessageStatus(LoadedAssistantSession row, string messageId, AssistantMessageStatus? expected,
        AssistantMessageStatus status, string? reason)
    {
        var messages = row.Messages;
        var index = messages.FindIndex(x => x.Id == messageId);
        if (index < 0 || expected is { } required && messages[index].Status != required)
            return new(false);
        var terminal = status is AssistantMessageStatus.Completed or AssistantMessageStatus.Failed or AssistantMessageStatus.Cancelled;
        var updated = messages[index] with
        {
            Status = status, CompletedAt = terminal ? DateTimeOffset.UtcNow : null,
            StatusReason = reason ?? (status == AssistantMessageStatus.Cancelled ? messages[index].StatusReason : null)
        };
        return new(true, new AssistantSessionRecordWrite(row.Session.Id, row.Fence) { Messages = [AssistantRecordedHistory.ToRecord(updated)] }, () =>
        {
            messages[index] = updated;
            // Releases only this exact prompt's claim, including a never-started Pending prompt.
            if (terminal && row.Find(LoadedAssistantSession.PromptKey(messageId)) is { } prompt)
                row.Release(prompt);
        });
    }

    private static bool Owned(AssistantSession session, string actorId, string tenantId)
        => string.Equals(session.ActorId, actorId, StringComparison.Ordinal) && string.Equals(session.TenantId, tenantId, StringComparison.Ordinal);
}
