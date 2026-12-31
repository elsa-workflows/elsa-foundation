using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Text;
using System.Text.Json;
using Elsa.AI.Core.Context;
using Elsa.AI.Core.Audit;
using Elsa.AI.Core.Contributions;
using Elsa.AI.Core.Policy;
using Elsa.AI.Core.Proposals;
using Elsa.AI.Core.Providers;
using Elsa.AI.Core.Sessions;
using Elsa.AI.Core.Tools;
using Microsoft.Extensions.Options;
using static Elsa.AI.Core.AssistantIds;
using static Elsa.AI.Core.Turns.AssistantTurnEvents;

namespace Elsa.AI.Core.Turns;

/// <summary>The active generic engine. Modules own preparation/effects; providers own their SDK protocol.</summary>
internal sealed class DefaultAssistantTurnOrchestrator(
    IAssistantSessionService sessions,
    IAssistantProviderRegistry providers,
    IAssistantToolInvoker toolInvoker,
    IAssistantTurnRegistry turnRegistry,
    IAssistantTurnStateStore stateStore,
    IAssistantProposalService proposals,
    AssistantTurnAdmission admission,
    AssistantTurnJournal journal,
    AssistantTurnPreparation preparation,
    IOptions<AssistantTurnOptions> options) : IAssistantStreamingService, IAssistantSessionPolicyParticipant
{
    private readonly InMemoryAssistantSessionService? _owner = sessions as InMemoryAssistantSessionService;

    InMemoryAssistantSessionService? IAssistantSessionPolicyParticipant.PolicyOwner => AssistantSessionPolicyParticipation.SameOwner(_owner, toolInvoker, proposals);

    public async IAsyncEnumerable<AssistantStreamEvent> StreamAsync(string sessionId, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        await foreach (var item in StreamTurnAsync(sessionId, cancellationToken))
        {
            // A refusal at a documented session limit is recorded on the session before it is reported, so a reload shows the
            // limit and its continuation without another refused prompt. Recording is best effort: the refusal is reported
            // either way, and a later refused prompt records it again. A session's distinct snapshots and recorded bytes only
            // grow, so a reached limit stays recorded.
            if (item.Error?.Limit is { } limit && AssistantDisclosureHistory.IsSessionLimit(limit) && _owner is not null)
            {
                try { await _owner.RecordLimitAsync(sessionId, limit, CancellationToken.None); }
                catch (Exception failure) when (failure is not OperationCanceledException) { }
            }
            yield return item;
        }
    }

    private async IAsyncEnumerable<AssistantStreamEvent> StreamTurnAsync(string sessionId, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var boundary = new AssistantTurnBoundary(sessionId);
        var session = await boundary.CallAsync("find-session", () => sessions.FindAsync(sessionId, cancellationToken), cancellationToken);
        if (session is null || session.Status != AssistantSessionStatus.Active || session.ExpiresAt <= DateTimeOffset.UtcNow)
        {
            yield return Error("assistant.session.unavailable", "The session is missing or expired.", 404);
            yield break;
        }
        // A custom store may canonicalize its lookup input. Keep lifecycle state on the returned
        // identity; the default store requires an exact opaque session ID.
        sessionId = session.Id;
        boundary.SessionId = sessionId;
        var provider = boundary.Call("select-provider", () => providers.Active, cancellationToken);
        if (provider is null)
        {
            yield return Error("assistant.provider.not_found", "No assistant harness is enabled.", 404);
            yield break;
        }

        var turnId = (await boundary.CallAsync("find-paused-turn", () => stateStore.FindAsync(sessionId, cancellationToken), cancellationToken))?.TurnId ?? NewId();
        // The foreground claim precedes registration and every policy read for this turn or continuation.
        // Its snapshot replaces the earlier lookup as the turn's approval authority.
        var foreground = _owner is null ? null : await _owner.AcquireAsync(sessionId, AssistantSessionClaimKind.Foreground, CancellationToken.None);
        if (foreground is not null)
            session = session with { Policy = foreground.State.Policy, PolicyRevision = foreground.State.Revision };
        // A continuation releases exactly the pause it observed once that pause is removed.
        var observedPause = foreground is null ? null : _owner!.FindPause(sessionId);
        CancellationToken turnToken = default;
        AssistantStreamEvent? leaseError = null;
        try { turnToken = turnRegistry.Register(sessionId, turnId); }
        catch (AssistantContributionException expected) when (expected.InnerException is null)
        {
            // Only the default registry's busy refusal is known to precede any write. Any other
            // registration failure leaves the claim unresolved; the owner never infers that nothing was written.
            if (foreground is not null && turnRegistry is AssistantTurnRegistry) _owner!.Release(foreground);
            leaseError = Error("assistant.turn.busy", "This session already has an active foreground turn.", 409);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception cause) { throw boundary.Capture("register-turn", cause); }
        if (leaseError is not null)
        {
            yield return leaseError;
            yield break;
        }

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, turnToken);
        var token = linked.Token;
        // Only the registry's own cancellation, which the cancel route requests, is the owner's stop; a dropped stream is
        // not, and neither is the cancellation of a turn whose session this process lost to another.
        string? UserStopped() => turnToken.IsCancellationRequested && !cancellationToken.IsCancellationRequested
            && !(turnRegistry is AssistantTurnRegistry registry && registry.IsSuperseded(sessionId, turnId)) ? AssistantMessageStatusReasons.UserStop : null;
        // The status this turn last observed or set on its source prompt. Its final status is a compare-and-set from it, so
        // a status another process recorded meanwhile (for example, interrupted after a takeover) is never overwritten.
        var sourceStatus = AssistantMessageStatus.Pending;
        PreparedAssistantTurn? prepared = null;
        AssistantMessage? preparationSource = null;
        var paused = false;
        var completed = false;
        var assistant = new StringBuilder();
        var observedResults = new List<AssistantToolResult>();
        var disclosures = new AssistantDisclosureHistory();
        var checkpoint = new AssistantDisclosureCheckpoint();
        var providerEntered = false;
        string? pausedProposalId = null;
        var assistantJournaled = false;
        var sourceMoved = false;
        AssistantError? disclosureStop = null;
        Task<T> TrackAsync<T>(Func<Task<T>> pending)
            => boundary.CallAsync("admit-disclosure", pending, token);
        Task<AssistantError?> TrackPauseAsync(Func<Task<AssistantError?>> action)
            => boundary.CallAsync("save-paused-turn", action, token);
        try
        {
            var preparationCancelled = false;
            try
            {
                prepared = await TrackAsync(async () => await preparation.PrepareAsync(session, token, (source, continuation, proposalId) =>
                {
                    pausedProposalId = proposalId;
                    // Remember lifecycle ownership before a replaceable authority can throw.
                    // A retained receipt pause stays intact; a new prompt must leave Pending.
                    preparationSource = source;
                    sourceStatus = source.Status;
                    paused = continuation;
                }));
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { preparationCancelled = true; }
            if (preparationCancelled)
            {
                // An already accepted receipt remains resumable. A cancelled new prompt must not
                // strand the session's pending-message gate while an abandoned source finishes.
                paused = await boundary.CallAsync("find-cancelled-pause", () => stateStore.FindAsync(sessionId, CancellationToken.None)) is not null;
                if (!paused)
                {
                    var cancelledPrompt = (await boundary.CallAsync("list-cancelled-prompts", () => sessions.ListMessagesAsync(sessionId, CancellationToken.None)))
                        .LastOrDefault(x => x.Role == AssistantMessageRole.User && x.Status == AssistantMessageStatus.Pending);
                    if (cancelledPrompt is not null)
                        await boundary.CallAsync("cancel-prompt", () => SetStoppedStatusAsync(sessionId, cancelledPrompt.Id, cancelledPrompt.Status,
                            AssistantMessageStatus.Cancelled, UserStopped()));
                }
                yield return Lifecycle(AssistantStreamEventKind.TurnCancelled, new AssistantTurnStarted(turnId, boundary.Call("read-turn-options", () => Math.Max(1, options.Value.MaxSteps), token)));
                yield break;
            }
            if (prepared is null) yield break;
            if (prepared.Error is not null)
            {
                paused = prepared.KeepPause;
                yield return Lifecycle(AssistantStreamEventKind.ContextAdmitted, new AssistantContextContribution([], prepared.Diagnostics));
                yield return prepared.Error;
                yield break;
            }
            observedResults.AddRange(prepared.DisclosureResults);
            if (boundary.Call("retain-disclosure-history", () => disclosures.Add(prepared.DisclosureHistory), token) is { } retainedError)
            {
                yield return Error(retainedError);
                yield break;
            }
            checkpoint.History = disclosures.Snapshots;
            var source = prepared.Source!;
            if (_owner is null)
                await boundary.CallAsync("start-prompt", () => sessions.SetMessageStatusAsync(sessionId, source.Id, AssistantMessageStatus.Streaming, token), token);
            // Start is a compare-and-set from the status this turn observed, so it cannot overwrite a concurrent withdraw.
            else if (!await boundary.CallAsync("start-prompt", () => _owner.TrySetMessageStatusAsync(sessionId, source.Id, source.Status,
                         AssistantMessageStatus.Streaming, cancellationToken: token), token))
            {
                // Another transition moved the prompt first. This turn never started it and leaves its status alone.
                sourceMoved = true;
                yield return Error("assistant.message.not_pending", "The prompt is no longer pending; it was not started.", 409);
                yield break;
            }
            sourceStatus = AssistantMessageStatus.Streaming;
            var maxSteps = boundary.Call("read-turn-options", () => Math.Max(1, options.Value.MaxSteps), token);
            yield return Lifecycle(AssistantStreamEventKind.Started, new AssistantTurnStarted(turnId, maxSteps));
            yield return Lifecycle(AssistantStreamEventKind.ContextAdmitted, new AssistantContextContribution(prepared.Context, prepared.Diagnostics));

            var receiptOnly = prepared.IsContinuation;
            var guardedInvoker = new ProviderToolInvoker(toolInvoker, () => receiptOnly, async (invocation, dispatchToken) =>
            {
                // Delegated SDK functions capture their initial context, and a host provider can
                // request several calls in one batch. Neither snapshot admits a later operation.
                var messages = await TrackAsync(() => sessions.ListMessagesAsync(sessionId, dispatchToken));
                // One authorization pass, up to the checkpoint write below.
                var beforeWrite = new AssistantAdmissionPass();
                var historical = await TrackAsync(async () => await admission.AuthorizeHistoryAsync(session, messages, beforeWrite, dispatchToken));
                if (historical is not null) return new(null, historical, true);
                historical = await TrackAsync(async () => await admission.AuthorizeDisclosuresAsync(session, disclosures.Snapshots, beforeWrite, dispatchToken));
                if (historical is not null) return new(null, historical, true);
                var admitted = await TrackAsync(async () => await admission.AdmitAsync(session, source.Context, observedResults, false, false, beforeWrite, dispatchToken));
                if (!admitted.Succeeded || admitted.Value is null) return new(null, admitted.Error, true);
                prepared = prepared with { Context = admitted.Value.Attachments, Diagnostics = admitted.Value.Diagnostics };
                var admittedTools = await boundary.CallAsync("discover-current-tools", () => admission.GetAdmittedToolsAsync(session, prepared, dispatchToken), dispatchToken);
                var descriptor = admittedTools.FirstOrDefault(x => string.Equals(x.Descriptor.Name, invocation.ToolName, StringComparison.OrdinalIgnoreCase))?.Descriptor;
                if (descriptor is null)
                    return new(null, new("assistant.tool.not_admitted", "This tool is not admitted for the current turn.", 403));
                // An allowed projection can refresh evidence without authorizing this accepted
                // turn to move to another resource or revision. Fresh intent must establish that.
                if (AssistantTurnAdmission.OriginalTargetsMissing(descriptor.ModuleId, source.Context, prepared.Context)
                    || AssistantTurnAdmission.OriginalTargetsMissing(descriptor.ModuleId, invocation.Context, prepared.Context))
                    return new(null, new("assistant.tool.context_changed", "The admitted resource context changed. Submit fresh context before another operation.", 409));
                if (boundary.Call("retain-disclosure-snapshot", () => disclosures.Add(prepared.Context, []), dispatchToken) is { } boundError) return new(null, boundError, true);
                if (await TrackAsync(async () => await journal.CheckpointAsync(sessionId, source, observedResults, disclosures.Snapshots, checkpoint, dispatchToken)) is { } checkpointError)
                    return new(null, checkpointError, true);
                // Persistence can await arbitrary store I/O. It grants no authority to use the
                // earlier projection after that await, and cannot silently refresh this intent:
                // the write ended the pass, and a new one admits everything again.
                var afterWrite = new AssistantAdmissionPass();
                var current = await TrackAsync(async () => await admission.AdmitAsync(session, source.Context, observedResults, false, false, afterWrite, dispatchToken));
                if (!current.Succeeded || current.Value is null) return new(null, current.Error, true);
                if (!AssistantTurnAdmission.SameContextBindings(current.Value.Attachments, prepared.Context))
                    return new(null, new("assistant.tool.context_changed", "The admitted resource context changed. Submit fresh context before another operation.", 409), true);
                admittedTools = await boundary.CallAsync("discover-current-tools", () => admission.GetAdmittedToolsAsync(session, prepared, dispatchToken), dispatchToken);
                if (!admittedTools.Any(tool => string.Equals(tool.Descriptor.Name, invocation.ToolName, StringComparison.OrdinalIgnoreCase)))
                    return new(null, new("assistant.tool.not_admitted", "This tool is not admitted for the current turn.", 403));
                if (await TrackAsync(async () => await admission.AuthorizeDisclosuresAsync(session, checkpoint.History, afterWrite, dispatchToken)) is { } postWriteDenial)
                    return new(null, postWriteDenial, true);
                return new(invocation with { Context = prepared.Context }, null);
            }, async (invocation, result, dispatchToken) =>
            {
                // Record the real observation before attempting another disclosure. Cancellation,
                // provider errors and an empty assistant response cannot erase its provenance.
                await boundary.CallAsync("record-tool-result", () => journal.RecordToolResultAsync(sessionId, invocation.Context, result));
                observedResults.Add(result);
                var messages = await TrackAsync(() => sessions.ListMessagesAsync(sessionId, dispatchToken));
                // The tool execution and its recorded result ended the earlier pass; this one lasts until the checkpoint write.
                var beforeWrite = new AssistantAdmissionPass();
                var historical = await TrackAsync(async () => await admission.AuthorizeHistoryAsync(session, messages, beforeWrite, dispatchToken));
                if (historical is not null) return historical;
                historical = await TrackAsync(async () => await admission.AuthorizeDisclosuresAsync(session, disclosures.Snapshots, beforeWrite, dispatchToken));
                if (historical is not null) return historical;
                var admitted = await TrackAsync(async () => await admission.AdmitAsync(session, source.Context, observedResults,
                    receiptOnly || result.Receipt is not null, false, beforeWrite, dispatchToken));
                if (!admitted.Succeeded || admitted.Value is null) return admitted.Error;
                if (boundary.Call("retain-result-snapshot", () => disclosures.Add(invocation.Context, [result]), dispatchToken) is { } boundError) return boundError;
                if (await TrackAsync(async () => await journal.CheckpointAsync(sessionId, source, observedResults, disclosures.Snapshots, checkpoint, dispatchToken)) is { } checkpointError)
                    return checkpointError;
                if (await TrackAsync(async () => await admission.AuthorizeDisclosuresAsync(session, checkpoint.History, new AssistantAdmissionPass(), dispatchToken)) is { } postWriteDenial)
                    return postWriteDenial;
                receiptOnly |= result.Receipt is not null;
                prepared = prepared with { Context = admitted.Value.Attachments, Diagnostics = admitted.Value.Diagnostics, IsContinuation = receiptOnly };
                return null;
            }, failure => boundary.FailCallback(failure), error =>
            {
                Interlocked.CompareExchange(ref disclosureStop, error, null);
                // SDKs may convert function exceptions into model-visible tool text. Cancel their
                // whole foreground loop before throwing; the genuine outcome remains recorded.
                try { linked.Cancel(); }
                catch (ObjectDisposedException) { }
            });

            // A receipt continuation only reports the observed outcome. It cannot replay the original
            // request, use the old client snapshot as a fresh read, or acquire another mutation.
            IReadOnlyCollection<IAssistantTool> tools = [];
            var admissionCancelled = false;
            try { tools = await boundary.CallAsync("discover-current-tools", () => admission.GetAdmittedToolsAsync(session, prepared, token), token); }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { admissionCancelled = true; }
            if (admissionCancelled)
            {
                yield return Lifecycle(AssistantStreamEventKind.TurnCancelled, new AssistantTurnStarted(turnId, maxSteps));
                yield break;
            }

            if (provider is IAssistantHarness harness)
            {
                var dependencyError = await TrackAsync(async () => await admission.AuthorizeDisclosuresAsync(session, disclosures.Snapshots, new AssistantAdmissionPass(), token))
                    ?? boundary.Call("retain-provider-snapshot", () => disclosures.Add(prepared.Context, prepared.PendingResults), token);
                if (dependencyError is not null)
                {
                    yield return Error(dependencyError);
                    yield break;
                }
                var checkpointCancelled = false;
                AssistantError? checkpointError = null;
                paused = prepared.IsContinuation;
                try { checkpointError = await TrackAsync(async () => await journal.CheckpointAsync(sessionId, source, observedResults, disclosures.Snapshots, checkpoint, token)); }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { checkpointCancelled = true; }
                if (checkpointCancelled)
                {
                    paused = prepared.IsContinuation;
                    yield return Lifecycle(AssistantStreamEventKind.TurnCancelled, new AssistantTurnStarted(turnId, maxSteps));
                    yield break;
                }
                if (checkpointError is not null)
                {
                    yield return Error(checkpointError);
                    yield break;
                }
                // The checkpoint write ended the pass; the provider call ends this one.
                var harnessPass = new AssistantAdmissionPass();
                var currentTools = await boundary.CallAsync("discover-current-tools",
                    () => admission.GetCurrentAdmittedToolsAsync(session, prepared, source, observedResults, harnessPass, token), token);
                if (!currentTools.Succeeded || currentTools.Value is null)
                {
                    var error = currentTools.Error!;
                    yield return Error(error);
                    yield break;
                }
                tools = currentTools.Value;
                if (await TrackAsync(async () => await admission.AuthorizeDisclosuresAsync(session, checkpoint.History, harnessPass, token)) is { } postWriteDenial)
                {
                    yield return Error(postWriteDenial);
                    yield break;
                }
                paused = false;
                var request = new AssistantHarnessTurnRequest(sessionId, session.ActorId, prepared.History, prepared.Context, tools, session.Policy)
                {
                    TurnId = turnId, TenantId = session.TenantId, Client = source.Client,
                    PendingToolResults = prepared.PendingResults, IsReceiptContinuation = prepared.IsContinuation, ToolInvoker = guardedInvoker
                };
                providerEntered = true;
                await using var enumerator = boundary.Call("open-provider", () => new TrackedProviderEnumerator(harness.RunTurnAsync(request, token).GetAsyncEnumerator(token), boundary, token), token);
                while (true)
                {
                    var next = await NextAsync(enumerator, token);
                    if (boundary.CallbackFailure is { } callbackFailure) ExceptionDispatchInfo.Capture(callbackFailure).Throw();
                    if (next.Cancelled)
                    {
                        yield return disclosureStop is { } denial ? Error(denial)
                            : Lifecycle(AssistantStreamEventKind.TurnCancelled, new AssistantTurnStarted(turnId, maxSteps));
                        yield break;
                    }
                    if (!next.Moved) break;
                    var item = next.Item!;
                    if (item.Kind is AssistantStreamEventKind.Started or AssistantStreamEventKind.Completed)
                        continue;
                    if (item.Payload is AssistantProviderNotice harnessNotice)
                        await boundary.CallAsync("record-provider-notice", () => journal.RecordNoticeAsync(sessionId, turnId, provider.ProviderId, harnessNotice), token);
                    if (item.Kind == AssistantStreamEventKind.MessageDelta) assistant.Append(item.Content);
                    if (item.Kind == AssistantStreamEventKind.ContributedResult)
                        yield return Lifecycle(AssistantStreamEventKind.ContextAdmitted, new AssistantContextContribution(prepared.Context, prepared.Diagnostics));
                    if (item.Kind == AssistantStreamEventKind.ProposalCreated && item.Payload is AssistantActionProposal proposal)
                    {
                        paused = true;
                        var pauseError = await TrackPauseAsync(() => journal.SavePauseAsync(sessionId, turnId, source, proposal, prepared.History, prepared.Context, 0, observedResults, disclosures.Snapshots));
                        if (pauseError is not null)
                        {
                            yield return Error(pauseError);
                            yield break;
                        }
                        // Stop this SDK loop before another tool can be requested. Its pending
                        // result is explicit, and a later stream receives the actual stored receipt.
                        linked.Cancel();
                        yield return item;
                        yield return Lifecycle(AssistantStreamEventKind.ToolApprovalRequested, null, proposal.Id);
                        yield break;
                    }
                    yield return item;
                    if (item.Kind == AssistantStreamEventKind.Error) yield break;
                }
                assistantJournaled = true;
                var journalError = await TrackAsync(async () => await journal.RecordAssistantAsync(sessionId, source, assistant.ToString(), AssistantMessageStatus.Completed, observedResults, checkpoint.History));
                if (journalError is not null)
                {
                    disclosureStop = journalError;
                    yield return Error(journalError);
                    yield break;
                }
                completed = true;
                yield return Lifecycle(AssistantStreamEventKind.Completed, null);
                yield break;
            }

            var history = prepared.History;
            var pending = prepared.PendingResults;
            for (var step = prepared.StartStep; step < maxSteps; step++)
            {
                if (token.IsCancellationRequested)
                {
                    yield return disclosureStop is { } denial ? Error(denial)
                        : Lifecycle(AssistantStreamEventKind.TurnCancelled, new AssistantTurnStarted(turnId, maxSteps));
                    yield break;
                }
                var messages = await TrackAsync(() => sessions.ListMessagesAsync(sessionId, token));
                // The previous provider call or tool execution ended the earlier pass; this one lasts until the checkpoint write.
                var stepPass = new AssistantAdmissionPass();
                var historical = await TrackAsync(async () => await admission.AuthorizeHistoryAsync(session, messages, stepPass, token));
                historical ??= await TrackAsync(async () => await admission.AuthorizeDisclosuresAsync(session, disclosures.Snapshots, stepPass, token));
                var refreshed = historical is null
                    ? await TrackAsync(async () => await admission.AdmitAsync(session, source.Context, observedResults, prepared.IsContinuation, false, stepPass, token))
                    : new AssistantResult<AssistantContextContribution>(null, historical);
                if (!refreshed.Succeeded || refreshed.Value is null)
                {
                    var denial = refreshed.Error!;
                    yield return Lifecycle(AssistantStreamEventKind.ContextAdmitted, new AssistantContextContribution([], [new("host", denial.Code, denial.Message, true)]));
                    yield return Error(denial);
                    yield break;
                }
                prepared = prepared with { Context = refreshed.Value.Attachments, Diagnostics = refreshed.Value.Diagnostics };
                tools = await boundary.CallAsync("discover-current-tools", () => admission.GetAdmittedToolsAsync(session, prepared, token), token);
                if (disclosures.Add(prepared.Context, pending) is { } boundError)
                {
                    yield return Error(boundError);
                    yield break;
                }
                var checkpointCancelled = false;
                AssistantError? checkpointError = null;
                paused = prepared.IsContinuation;
                try { checkpointError = await TrackAsync(async () => await journal.CheckpointAsync(sessionId, source, observedResults, disclosures.Snapshots, checkpoint, token)); }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { checkpointCancelled = true; }
                if (checkpointCancelled)
                {
                    paused = prepared.IsContinuation;
                    yield return Lifecycle(AssistantStreamEventKind.TurnCancelled, new AssistantTurnStarted(turnId, maxSteps));
                    yield break;
                }
                if (checkpointError is not null)
                {
                    yield return Error(checkpointError);
                    yield break;
                }
                // The checkpoint write ended the step's pass; everything is admitted again until the provider call.
                var providerPass = new AssistantAdmissionPass();
                var currentTools = await boundary.CallAsync("discover-current-tools",
                    () => admission.GetCurrentAdmittedToolsAsync(session, prepared, source, observedResults, providerPass, token), token);
                if (!currentTools.Succeeded || currentTools.Value is null)
                {
                    var error = currentTools.Error!;
                    yield return Error(error);
                    yield break;
                }
                tools = currentTools.Value;
                if (await TrackAsync(async () => await admission.AuthorizeDisclosuresAsync(session, checkpoint.History, providerPass, token)) is { } postWriteDenial)
                {
                    yield return Error(postWriteDenial);
                    yield break;
                }
                paused = false;
                yield return Lifecycle(AssistantStreamEventKind.ContextAdmitted, new AssistantContextContribution(prepared.Context, prepared.Diagnostics));
                yield return Lifecycle(AssistantStreamEventKind.StepStarted, new AssistantStepDescriptor(step, maxSteps));
                var context = new AssistantTurnContext(sessionId, sessionId, history, pending, tools.Select(x => x.Descriptor).ToList(), prepared.Context, step, maxSteps);
                var calls = new List<AssistantToolCallRequest>();
                var stepText = new StringBuilder();
                providerEntered = true;
                await using (var enumerator = boundary.Call("open-provider", () => new TrackedProviderEnumerator(provider.ContinueTurnAsync(context, token).GetAsyncEnumerator(token), boundary, token), token))
                    while (true)
                    {
                        var next = await NextAsync(enumerator, token);
                        if (next.Cancelled)
                        {
                            yield return Lifecycle(AssistantStreamEventKind.TurnCancelled, new AssistantTurnStarted(turnId, maxSteps));
                            yield break;
                        }
                        if (!next.Moved) break;
                        var item = next.Item!;
                        if (item.Kind is AssistantStreamEventKind.Started or AssistantStreamEventKind.Completed) continue;
                        if (item.Payload is AssistantProviderNotice stepNotice)
                            await boundary.CallAsync("record-provider-notice", () => journal.RecordNoticeAsync(sessionId, turnId, provider.ProviderId, stepNotice), token);
                        if (item.Kind == AssistantStreamEventKind.ToolCallRequested && item.Payload is AssistantToolCallRequest call) calls.Add(call);
                        if (item.Kind == AssistantStreamEventKind.MessageDelta) { stepText.Append(item.Content); assistant.Append(item.Content); }
                        yield return item;
                        if (item.Kind == AssistantStreamEventKind.Error) yield break;
                        if (item.Kind == AssistantStreamEventKind.ClarificationRequested)
                        {
                            assistantJournaled = true;
                            var clarificationJournalError = await TrackAsync(async () => await journal.RecordAssistantAsync(sessionId, source, assistant.ToString(), AssistantMessageStatus.Completed, observedResults, checkpoint.History));
                            if (clarificationJournalError is not null)
                            {
                                disclosureStop = clarificationJournalError;
                                yield return Error(clarificationJournalError);
                                yield break;
                            }
                            completed = true;
                            yield return Lifecycle(AssistantStreamEventKind.Completed, null);
                            yield break;
                        }
                    }
                yield return Lifecycle(AssistantStreamEventKind.StepCompleted, new AssistantStepDescriptor(step, maxSteps));
                if (stepText.Length > 0) history = [.. history, new(AssistantMessageRole.Assistant, stepText.ToString())];
                if (calls.Count == 0)
                {
                    assistantJournaled = true;
                    var finalJournalError = await TrackAsync(async () => await journal.RecordAssistantAsync(sessionId, source, assistant.ToString(), AssistantMessageStatus.Completed, observedResults, checkpoint.History));
                    if (finalJournalError is not null)
                    {
                        disclosureStop = finalJournalError;
                        yield return Error(finalJournalError);
                        yield break;
                    }
                    completed = true;
                    yield return Lifecycle(AssistantStreamEventKind.Completed, null);
                    yield break;
                }
                var results = new List<AssistantToolResult>();
                foreach (var call in calls)
                {
                    yield return Lifecycle(AssistantStreamEventKind.ToolCallStarted, call);
                    AssistantToolDispatch dispatch;
                    if (!tools.Any(x => string.Equals(x.Descriptor.Name, call.ToolName, StringComparison.OrdinalIgnoreCase)))
                        dispatch = AssistantToolDispatch.Denied(new("assistant.tool.not_admitted", "This tool is not admitted for the current turn.", 403));
                    else if (!TryParseArguments(call.Arguments, out var arguments))
                        dispatch = AssistantToolDispatch.Denied(new("assistant.tool.invalid_arguments", "Tool arguments must be a JSON object with unique property names.", 400));
                    else
                    {
                        AssistantToolDispatch? observedDispatch = null;
                        try { observedDispatch = await guardedInvoker.DispatchAsync(new(call.ToolCallId, call.ToolName, sessionId, session.ActorId, arguments, prepared.Context)
                        {
                            TurnId = turnId, TenantId = session.TenantId, Client = source.Client, AllowMutations = !prepared.IsContinuation
                        }, session.Policy, token); }
                        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
                        if (boundary.CallbackFailure is { } callbackFailure) ExceptionDispatchInfo.Capture(callbackFailure).Throw();
                        if (observedDispatch is null)
                        {
                            yield return disclosureStop is { } denial ? Error(denial)
                                : Lifecycle(AssistantStreamEventKind.TurnCancelled, new AssistantTurnStarted(turnId, maxSteps));
                            yield break;
                        }
                        dispatch = observedDispatch;
                    }
                    if (dispatch.Outcome == AssistantToolDispatchOutcome.ProposalCreated)
                    {
                        var proposal = dispatch.Proposal!;
                        paused = true;
                        var pauseError = await TrackPauseAsync(() => journal.SavePauseAsync(sessionId, turnId, source, proposal, history, prepared.Context, step + 1, observedResults, disclosures.Snapshots));
                        if (pauseError is not null)
                        {
                            yield return Error(pauseError);
                            yield break;
                        }
                        yield return new(NewId(), AssistantStreamEventKind.ProposalCreated, null, proposal.Id, null, DateTimeOffset.UtcNow, AssistantResultKind.Proposal, proposal);
                        yield return Lifecycle(AssistantStreamEventKind.ToolApprovalRequested, null, proposal.Id);
                        yield break;
                    }
                    var result = dispatch.Result ?? new AssistantToolResult(call.ToolCallId, call.ToolName, false, dispatch.Error?.Message ?? "Tool refused.");
                    results.Add(result);
                    history = [.. history, ToolResultMessages.Create(result)];
                    if (dispatch.Result is not null)
                        yield return Lifecycle(AssistantStreamEventKind.ContextAdmitted, new AssistantContextContribution(prepared.Context, prepared.Diagnostics));
                    yield return Lifecycle(AssistantStreamEventKind.ToolCallCompleted, new AssistantToolCallOutcome(result.ToolCallId, result.ToolName, result.Succeeded, result.Content, result));
                    yield return new(NewId(), AssistantStreamEventKind.ContributedResult, result.Content, null, null, DateTimeOffset.UtcNow, AssistantResultKind.ModuleResult, result);
                }
                pending = results;
            }
            assistantJournaled = true;
            var limitJournalError = await TrackAsync(async () => await journal.RecordAssistantAsync(sessionId, source, assistant.ToString(), AssistantMessageStatus.Completed, observedResults, checkpoint.History));
            if (limitJournalError is not null)
            {
                disclosureStop = limitJournalError;
                yield return Error(limitJournalError);
                yield break;
            }
            completed = true;
            yield return new(NewId(), AssistantStreamEventKind.MessageDelta, "The assistant reached its step limit before finishing. Send a new prompt to continue.", null, null, DateTimeOffset.UtcNow, AssistantResultKind.Message);
            yield return Lifecycle(AssistantStreamEventKind.Completed, null);
        }
        finally
        {
            var cleanupFailures = new List<Exception>();
            void RecordCleanupFailure(string operation, Exception cause)
                => cleanupFailures.Add(new AssistantContributionException(
                    $"Assistant disclosure '{operation}' for session '{sessionId}' could not complete.", cause));
            try
            {
                if ((prepared is null ? preparationSource : prepared.Source) is { } source && !paused && !sourceMoved)
                {
                    try
                    {
                        // A failed pre-disclosure checkpoint must not journal its unexposed projection
                        // later. Only the last verified checkpoint can describe prior provider input.
                        if (!assistantJournaled && providerEntered && boundary.Failure is null && (assistant.Length > 0 || checkpoint.History.Count > 0))
                        {
                            var interruptedJournalError = await TrackAsync(async () => await journal.RecordAssistantAsync(sessionId, source, assistant.ToString(),
                                AssistantMessageStatus.Failed, observedResults, checkpoint.History));
                            disclosureStop ??= interruptedJournalError;
                        }
                    }
                    finally
                    {
                        try
                        {
                            await stateStore.RemoveAsync(sessionId, CancellationToken.None);
                            // The continuation consumed the paused proposal's outcome. A client-scope
                            // uncertainty retained its claim until now; the observed pause follows it.
                            if (foreground is not null && pausedProposalId is not null) _owner!.ReleaseProposal(sessionId, pausedProposalId);
                            if (observedPause is not null) _owner!.Release(observedPause);
                        }
                        catch (Exception cause) { RecordCleanupFailure("remove-turn-state", cause); }
                        try
                        {
                            await SetStoppedStatusAsync(sessionId, source.Id, sourceStatus,
                                completed ? AssistantMessageStatus.Completed : disclosureStop is not null ? AssistantMessageStatus.Failed
                                    : token.IsCancellationRequested ? AssistantMessageStatus.Cancelled : AssistantMessageStatus.Failed,
                                UserStopped());
                        }
                        catch (Exception cause) { RecordCleanupFailure("set-source-status", cause); }
                    }
                }
            }
            finally
            {
                // A verified pause is claimed before foreground is released, so there is no idle gap.
                if (paused && foreground is not null)
                {
                    // Ensuring the claim can hydrate and fail (for example after a takeover). That failure must neither
                    // skip unregistering the turn and releasing its foreground claim nor replace the primary cause.
                    try { await _owner!.EnsurePauseAsync(sessionId, CancellationToken.None); }
                    catch (Exception cause) { RecordCleanupFailure("ensure-pause", cause); }
                }
                var unregistered = false;
                try { turnRegistry.Unregister(sessionId, turnId); unregistered = true; }
                catch (Exception cause) { RecordCleanupFailure("release-turn", cause); }
                // Released only after actual Unregister; an unknown failure leaves it unresolved.
                if (unregistered && foreground is not null) _owner!.Release(foreground);
                if (cleanupFailures.Count > 0)
                {
                    // Cleanup failures must neither replace the original causal failure nor
                    // prevent the other cleanup operations. The transport caller owns logging.
                    if (boundary.Failure is { } primaryFailure) cleanupFailures.Insert(0, primaryFailure);
                    throw new AssistantContributionException($"Assistant disclosure 'cleanup-turn' for session '{sessionId}' could not complete.",
                        new AggregateException("Assistant disclosure cleanup encountered retained failures.", cleanupFailures));
                }
            }
        }
    }

    private static async Task<(bool Moved, AssistantStreamEvent? Item, bool Cancelled)> NextAsync(IAsyncEnumerator<AssistantStreamEvent> enumerator, CancellationToken token)
    {
        try { return await enumerator.MoveNextAsync() ? (true, enumerator.Current, false) : (false, null, false); }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return (false, null, true); }
    }

    private static bool TryParseArguments(string json, out IReadOnlyDictionary<string, object?> arguments)
    {
        try
        {
            using var document = JsonDocument.Parse(string.IsNullOrWhiteSpace(json) ? "{}" : json);
            if (document.RootElement.ValueKind == JsonValueKind.Object)
            {
                arguments = document.RootElement.EnumerateObject().ToDictionary(x => x.Name, x => (object?)x.Value.Clone(), StringComparer.Ordinal);
                return true;
            }
        }
        catch (Exception error) when (error is JsonException or ArgumentException) { }
        arguments = new Dictionary<string, object?>();
        return false;
    }

    /// <summary>
    /// Records a turn's terminal prompt status; a Cancelled prompt the owner stopped records reason <c>user-stop</c>. With
    /// the default owner it is a compare-and-set from <paramref name="expected"/>, the status this turn last observed.
    /// </summary>
    private Task SetStoppedStatusAsync(string sessionId, string messageId, AssistantMessageStatus expected, AssistantMessageStatus status, string? reason)
        => _owner is not null
            ? _owner.TrySetMessageStatusAsync(sessionId, messageId, expected, status, status == AssistantMessageStatus.Cancelled ? reason : null, CancellationToken.None)
            : sessions.SetMessageStatusAsync(sessionId, messageId, status, CancellationToken.None);
}
