import { useStudioTimeZone, formatStudioDate, formatStudioShortDate } from "@elsa-workflows/studio-sdk";
import { AnchoredPopover, enabledMenuIndexes, focusIndexedItem, stepEnabledIndex, StudioAlert, StudioButton, StudioIconButton, StudioResultState } from "@elsa-workflows/studio-ui";
import React, { useEffect, useId, useMemo, useRef, useState } from "react";
import { Check, ChevronDown, History, Plus, Sparkles, X } from "lucide-react";
import type { ElsaStudioModuleApi, StudioAssistantPromptRequest, StudioAssistantSurface } from "@elsa-workflows/studio-sdk";
import type { AssistantClient } from "./assistantClient";
import { AssistantContextChips } from "./AssistantContextChips";
import { AssistantPromptStarters } from "./AssistantPromptStarters";
import { AssistantToolResults } from "./AssistantToolResults";
import { AssistantProposalReview } from "./AssistantProposalReview";
import type { subscribeAssistantSessionStream } from "./assistantStream";
import type { AssistantSessionIndicatorSession } from "./AssistantSessionIndicator";
import type { AssistantRecoveryMode, AssistantSessionSummary } from "./assistantTypes";
import { AssistantComposer } from "./AssistantComposer";
import { AssistantMessageList } from "./AssistantMessageList";
import { AssistantTimeline } from "./AssistantTimeline";
import { useFollowEnd } from "./useFollowEnd";
import { useAssistantSession, ASSISTANT_AUTO_APPLY_LABELS, type UseAssistantSession, type AssistantAutoApplyMode, type AssistantAutoApplyNotice, type AssistantAutoApplyState, type AssistantRecoveryNotice } from "./useAssistantSession";

/** The widths at which assistant.css lays the panel over the page. */
const OVERLAY_QUERY = "(max-width: 1280px)";

/** The dock's element id: its launcher names it, and the host moves the focus to it. */
export const ASSISTANT_PANEL_ID = "studio-assistant-panel";

const AUTO_APPLY_LABELS = ASSISTANT_AUTO_APPLY_LABELS;

// Tooltip copy for the autonomy menu.
const AUTO_APPLY_HINTS: Record<AssistantAutoApplyMode, string> = {
  "manual": "Every change is proposed for your review before anything is applied.",
  "auto-read-only": "Steps that only read run automatically. Every change is still proposed for your review.",
  "full-auto": "The assistant applies safe changes and runs tasks autonomously, deferring only genuinely risky edits for review."
};

export function AssistantSurface({
  api,
  surface,
  variant,
  onClose,
  client,
  subscribeStream,
  onSessionIndicatorChange,
  incomingPrompt,
  onPromptConsumed
}: {
  api: ElsaStudioModuleApi;
  surface: StudioAssistantSurface;
  variant: "dock" | "full";
  onClose?(): void;
  client?: AssistantClient;
  subscribeStream?: typeof subscribeAssistantSessionStream;
  onSessionIndicatorChange?(sessions: AssistantSessionIndicatorSession[]): void;
  incomingPrompt?: (StudioAssistantPromptRequest & { id: string }) | null;
  onPromptConsumed?(id: string): void;
}) {

  const session = useAssistantSession({ api, surface, client, subscribeStream });
  const resultRenderers = useMemo(() => api.assistant.resultRenderers.list(), [api]);
  const resultControls = useMemo(() => api.assistant.resultControls?.list() ?? [], [api]);
  const started = session.messages.length > 0;
  const conversation = useRef<HTMLDivElement>(null);
  const followEnd = useFollowEnd(conversation, started);
  const ask = (prompt: Parameters<UseAssistantSession["send"]>[0]) => {
    followEnd();
    session.send(prompt);
  };
  const askRef = useRef(ask);
  askRef.current = ask;
  const lastPromptIdRef = useRef<string | null>(null);
  const autoApplyStatusId = useId();
  const autoApplyStatus = describeAutoApplyStatus(session.autoApplyState, session.pendingAutoApplyMode, session.autoApplyUnsupported, session.autoApplyNotice);
  const recoveryScope = describeRecoveryScope(session.bootstrap?.recovery);

  // Memoize on the underlying state (not the per-render session object) to avoid an update loop.
  const indicatorSessions = useMemo(
    () => toIndicatorSessions(session),
    // eslint-disable-next-line react-hooks/exhaustive-deps
    [session.sessionId, session.proposals, session.error, session.busy]
  );

  useEffect(() => {
    onSessionIndicatorChange?.(indicatorSessions);
  }, [onSessionIndicatorChange, indicatorSessions]);

  useEffect(() => () => onSessionIndicatorChange?.([]), [onSessionIndicatorChange]);

  useEffect(() => {
    if (incomingPrompt && incomingPrompt.id !== lastPromptIdRef.current && session.bootstrap !== null) {
      lastPromptIdRef.current = incomingPrompt.id;
      onPromptConsumed?.(incomingPrompt.id);
      askRef.current(incomingPrompt);
    }
  }, [incomingPrompt, onPromptConsumed, session.bootstrap, session.ready]);

  const changePending = session.chatState === "awaiting-review" || session.chatState === "awaiting-confirmation";
  // An unacknowledged mode change blocks dependent prompts, including module actions routed through send().
  const composerDisabled = !session.ready || changePending || session.autoApplyBlocked;

  const unavailability = session.bootstrap && !session.ready ? describeUnavailability(session.bootstrap) : null;

  const panel = useRef<HTMLElement>(null);

  // An action often disables or removes the control that started it. The panel then keeps the focus.
  const hadFocus = useRef(false);
  useEffect(() => {
    const active = document.activeElement;
    if (!hadFocus.current || !panel.current || !(active === document.body || active?.matches(":disabled"))) return;
    const proposals = panel.current.querySelectorAll<HTMLElement>(".assistant-proposal");
    const target = panel.current.querySelector<HTMLElement>("textarea:enabled") ?? proposals[proposals.length - 1] ?? panel.current;
    target.focus({ preventScroll: true });
  });

  const onKeyDown = (event: React.KeyboardEvent) => {
    if (event.key !== "Escape" || event.defaultPrevented || event.nativeEvent.isComposing || !window.matchMedia(OVERLAY_QUERY).matches) return;
    event.preventDefault();
    onClose?.();
  };

  return (
    <section id={ASSISTANT_PANEL_ID} tabIndex={-1} className="assistant-surface" data-variant={variant} data-unavailable={!started && unavailability ? "true" : undefined} aria-label="Assistant" aria-busy={session.busy}
      ref={panel}
      onKeyDown={onKeyDown}
      onFocus={() => { hadFocus.current = true; }}
      onBlur={event => { if (event.target.isConnected && !event.target.matches(":disabled")) hadFocus.current = false; }}
    >
      <header className="assistant-surface-header">
        <h2>Assistant</h2>
        {session.ready ? <AssistantAutoApplyMenu
          value={session.autoApplyMode}
          modes={session.allowedAutoApplyModes}
          state={session.autoApplyState}
          pendingMode={session.pendingAutoApplyMode}
          disabled={session.autoApplyUnsupported !== null}
          statusId={autoApplyStatus ? autoApplyStatusId : undefined}
          onChange={session.setAutoApplyMode}
        /> : null}
        {session.sessionId !== null && session.chatState !== "streaming" ? <StudioIconButton variant="ghost" size="sm" aria-label="New conversation" title="New conversation" onClick={session.startNewConversation}><Plus size={16} /></StudioIconButton> : null}
        {onClose ? <StudioIconButton variant="ghost" size="sm" aria-label="Close assistant" onClick={onClose}><X size={16} /></StudioIconButton> : null}
      </header>

      <div className="assistant-scroll" ref={conversation}>
        <AssistantRecentSessions session={session} />
        {started ? null : unavailability ? (
          <div className="assistant-unavailable-card" role="status">
            <span className="assistant-unavailable-icon" aria-hidden="true"><Sparkles size={18} /></span>
            <div className="assistant-unavailable-copy">
              <h3>{unavailability.title}</h3>
              <p>{session.error ?? unavailability.description}</p>
            </div>
          </div>
        ) : session.ready ? (
          <StudioResultState icon={<Sparkles size={24} />} title="Ask about this screen" description={describeAbilities(session)} />
        ) : <StudioResultState title="Connecting to the assistant…" />}
        <AssistantMessageList
          messages={session.messages}
          streaming={session.busy}
          onFeedback={session.submitFeedback}
          canStart={session.sessionId !== null && session.chatState === "idle" && !session.autoApplyBlocked && !session.reopening}
          changePending={changePending}
          pendingActionIds={session.pendingProposalIds}
          onStart={session.startRecordedTurn}
          onWithdraw={session.withdrawMessage}
        />
        <AssistantTimeline entries={session.timeline} plan={session.plan} />
        <AssistantToolResults results={session.toolResults} renderers={resultRenderers} controls={resultControls} />
        <AssistantProposalReview
          proposals={session.proposals}
          disabled={session.busy}
          pendingProposalIds={session.pendingProposalIds}
          resultRenderers={resultRenderers}
          resultControls={resultControls}
          onApprove={session.approveProposal}
          onDeny={session.denyProposal}
          onExecute={session.executeProposal}
          onRetryConfirmation={session.retryConfirmation}
          onResolve={session.resolveProposal}
          resolveDisabled={session.autoApplyBlocked}
        />
        <AssistantPromptStarters prompts={session.promptStarters} disabled={composerDisabled || session.busy} onSelect={ask} />
      </div>

      {/* What blocks or explains the composer stands beside it, also while the conversation is scrolled. */}
      <footer className="assistant-surface-footer">
        {session.error && (started || !unavailability) ? <StudioAlert tone="danger">{session.error}</StudioAlert> : null}
        {started && unavailability ? <StudioAlert>{unavailability.title}. {unavailability.description}</StudioAlert> : null}
        {autoApplyStatus ? (
          <div className="assistant-mode-status" id={autoApplyStatusId} role="status" aria-label="Auto-apply mode status" data-autonomy-state={session.autoApplyState}>
            <span>{autoApplyStatus}</span>
            {session.autoApplyState === "unresolved" ? <StudioButton size="sm" onClick={session.retryAutoApplyMode}>Retry</StudioButton> : null}
          </div>
        ) : null}
        <AssistantRecoveryStatus session={session} />
        {changePending ? <p className="assistant-composer-note">Finish the proposed change above to continue.</p> : null}
        <AssistantContextChips attachments={session.attachments} />
        {session.contextDiagnostics.length ? <div role="status" aria-label="Context limitations">{session.contextDiagnostics.map((item, index) => <p key={`${item.contributorId}-${index}`}>{item.contributorId}: {item.message}</p>)}</div> : null}
        <AssistantComposer
          disabled={composerDisabled}
          busy={session.busy || (session.chatState !== "idle" && session.pendingProposalIds.size > 0)}
          followups={session.followups}
          onSubmit={ask}
          onStop={session.stop}
          onRemoveFollowup={session.removeFollowup}
        />
        {session.ready && recoveryScope ? <p className="assistant-composer-note" role="note" data-recovery={session.bootstrap?.recovery}>{recoveryScope}</p> : null}
      </footer>
    </section>
  );
}

/** Preview (#3441): what reopening a conversation found. */
function AssistantRecoveryStatus({ session }: { session: UseAssistantSession }) {
  if (session.reopening) return <p className="assistant-recovery-notice" role="status">Reading the conversation's recorded state…</p>;
  const notice = session.recoveryNotice;
  if (!notice) return null;
  return (
    <div className="assistant-recovery-notice" role="status" data-kind={notice.kind} data-limit={notice.kind === "limit" ? notice.limit : undefined}>
      <span>{describeRecoveryNotice(notice)}</span>
      {notice.kind === "owned-elsewhere" || notice.kind === "lost" ? (
        // A reread waits while a mode change is unconfirmed, as prompts and recorded actions do.
        <StudioButton size="sm" disabled={session.autoApplyBlocked} onClick={() => session.reopenSession(notice.sessionId)}>Retry</StudioButton>
      ) : null}
      {notice.kind === "limit" ? (
        <StudioButton size="sm" disabled={session.busy || session.pendingProposalIds.has("continue-session")} onClick={session.continueInNewSession}>Continue in a new session</StudioButton>
      ) : null}
    </div>
  );
}

/**
 * Preview (#3441): the owner's recent sessions. Reopening one reads the recorded state only; a prompt, decision or
 * resolution always needs its own explicit action.
 */
function AssistantRecentSessions({ session }: { session: UseAssistantSession }) {
  useStudioTimeZone();
  if (session.sessionId !== null || session.chatState !== "idle" || session.recentSessions.length === 0) return null;
  return (
    <div className="assistant-recent-sessions">
      <strong><History size={13} aria-hidden="true" /> Recent conversations</strong>
      <ul aria-label="Recent conversations">
        {session.recentSessions.map(item => (
          <li key={item.id}>
            <StudioButton size="sm" disabled={session.reopening} data-session-id={item.id} title={formatStudioDate(item.updatedAt)} onClick={() => session.reopenSession(item.id)}>
              {describeSessionSummary(item)}
            </StudioButton>
          </li>
        ))}
      </ul>
    </div>
  );
}

/** Preview (#3441): a short note when this backend does not recover conversations across a server restart. */
function describeRecoveryScope(recovery: AssistantRecoveryMode | undefined): string | null {
  switch (recovery) {
    case "processLifetime":
      return "Conversations survive a reload while this server runs; a server restart ends them.";
    case "unsupported":
      return "This server cannot recover conversations: a server restart ends them.";
    default:
      return null;
  }
}

function describeSessionSummary(summary: AssistantSessionSummary) {
  const updated = Number.isFinite(Date.parse(summary.updatedAt)) ? formatStudioShortDate(new Date(summary.updatedAt)) : summary.updatedAt;
  const reviews = summary.pendingReviewCount > 0 ? ` · ${summary.pendingReviewCount} awaiting review` : "";
  const status = summary.status === "active" ? "" : ` · ${summary.status}`;
  // Preview (#3441): a session at its documented limit is offered with that outcome, so reopening it is not a surprise.
  const limited = summary.recoveryState?.startsWith("limit-reached:") ? " · session limit reached" : "";
  return `${summary.title ?? "Conversation"} · ${updated}${reviews}${status}${limited}`;
}

function describeRecoveryNotice(notice: AssistantRecoveryNotice): string {
  switch (notice.kind) {
    case "owned-elsewhere":
      return `Another Studio server process is working on this conversation, so it cannot be opened here yet.${notice.retryAfterSeconds !== undefined ? ` Try again in about ${notice.retryAfterSeconds} seconds.` : " Try again shortly."}`;
    case "unavailable":
      return `This conversation's recorded state is unavailable, so nothing was opened or changed. ${notice.message}`;
    case "not-found":
      return "This conversation is not available.";
    case "closed":
      return `This conversation has ended (${notice.status}). Its recorded history is shown; your next prompt starts a new conversation.`;
    case "lost":
      return `The conversation could not be read. Nothing was changed. ${notice.message}`;
    case "action-refused":
      return notice.message;
    case "limit":
      // The server's message names the bound it reached; Studio does not restate the limits.
      return notice.message?.trim() || "Session limit reached: this conversation has no room left for more context. Continue in a new session; nothing recorded here was discarded.";
  }
}

function AssistantAutoApplyMenu({
  value,
  modes,
  state,
  pendingMode,
  disabled,
  statusId,
  onChange
}: {
  value: AssistantAutoApplyMode;
  modes: readonly AssistantAutoApplyMode[];
  state: AssistantAutoApplyState;
  pendingMode: AssistantAutoApplyMode | null;
  disabled: boolean;
  statusId?: string;
  onChange(mode: AssistantAutoApplyMode): void;
}) {

  const [open, setOpen] = useState(false);
  const trigger = useRef<HTMLButtonElement>(null);
  const menuId = useId();
  const enabledIndexes = enabledMenuIndexes(modes.map(mode => pendingMode !== null && mode !== pendingMode));
  const [focusIndex, setFocusIndex] = useState(0);
  function openMenu(index: number) {
    setFocusIndex(index);
    setOpen(true);
  }

  function closeMenu() {
    setOpen(false);
    trigger.current?.focus();
  }

  return (
    <div className="assistant-auto-apply" data-autonomy-state={state} data-pending-mode={pendingMode ?? undefined}>
      {/* The button always names the mode in effect (acknowledged); a pending request is only described. */}
      <StudioButton
        ref={trigger}
        className="assistant-mode-button"
        variant="ghost"
        aria-label="Auto-apply mode"
        aria-haspopup="menu"
        aria-expanded={open}
        aria-busy={pendingMode !== null}
        aria-describedby={statusId}
        disabled={disabled}
        title={AUTO_APPLY_HINTS[value]}
        aria-controls={open ? menuId : undefined}
        onClick={() => open ? closeMenu() : openMenu(enabledIndexes.includes(modes.indexOf(value)) ? modes.indexOf(value) : enabledIndexes[0])}
        onKeyDown={event => {
          if (event.key !== "ArrowDown" && event.key !== "ArrowUp") return;
          event.preventDefault();
          openMenu(event.key === "ArrowDown" ? enabledIndexes[0] : enabledIndexes[enabledIndexes.length - 1]);
        }}
      >
        <span>{AUTO_APPLY_LABELS[value]}</span>
        <ChevronDown size={14} aria-hidden="true" />
      </StudioButton>
      <AnchoredPopover anchorRef={trigger} open={open} className="assistant-mode-menu" minWidth={320} onDismiss={closeMenu} onPositioned={() => focusIndexedItem(menuId, focusIndex)}>
        <div id={menuId} role="menu" aria-label="Auto-apply mode" onKeyDown={event => {
          if (event.key === "Escape" || event.key === "Tab") {
            if (event.key === "Escape") {
              event.preventDefault();
              event.stopPropagation();
            }
            closeMenu();
            return;
          }
          const index = Number((event.target as HTMLElement).closest("[data-index]")?.getAttribute("data-index"));
          const target = event.key === "Home" ? enabledIndexes[0]
            : event.key === "End" ? enabledIndexes[enabledIndexes.length - 1]
            : event.key === "ArrowDown" ? stepEnabledIndex(enabledIndexes, index, 1)
            : event.key === "ArrowUp" ? stepEnabledIndex(enabledIndexes, index, -1) : undefined;
          if (target === undefined) return;
          event.preventDefault();
          focusIndexedItem(menuId, target);
        }}>
          {modes.map((mode, index) => (
            <StudioButton
              type="button"
              role="menuitemradio"
              aria-checked={mode === value}
              className="assistant-mode-option"
              key={mode}
              id={`${menuId}-item-${index}`}
              data-index={index}
              tabIndex={-1}
              // One change per conversation at a time: other modes are unavailable until it resolves.
              disabled={pendingMode !== null && mode !== pendingMode}
              title={AUTO_APPLY_HINTS[mode]}
              onClick={() => { onChange(mode); closeMenu(); }}
            >
              <span>
                <strong>{AUTO_APPLY_LABELS[mode]}</strong>
                <small>{AUTO_APPLY_HINTS[mode]}</small>
              </span>
              {mode === value ? <Check size={14} aria-hidden="true" /> : null}
            </StudioButton>
          ))}
        </div>
      </AnchoredPopover>
    </div>
  );
}

/** Accessible copy for the selector's pending, unresolved, unavailable and settled outcomes. */
function describeAutoApplyStatus(
  state: AssistantAutoApplyState,
  pendingMode: AssistantAutoApplyMode | null,
  unsupported: "unsupported" | "unreadable" | null,
  notice: AssistantAutoApplyNotice | null
): string | null {
  if (state === "pending" && pendingMode) {
    return `Changing to ${AUTO_APPLY_LABELS[pendingMode]}. It is not in effect until the server confirms it; new prompts wait until then.`;
  }
  if (state === "unresolved" && pendingMode) {
    return `The change to ${AUTO_APPLY_LABELS[pendingMode]} was sent but not confirmed, so it is not in effect and new prompts are blocked. Retry checks the same request without applying it twice.`;
  }
  if (unsupported === "unsupported") return "This conversation cannot change its auto-apply mode. Stop and start a new conversation to use a different mode.";
  if (unsupported === "unreadable") return "This conversation cannot confirm its auto-apply mode, so the mode cannot be changed here.";
  if (!notice) return null;
  switch (notice.kind) {
    case "clamped":
      return `The server applied ${AUTO_APPLY_LABELS[notice.acknowledgedMode]} instead of ${AUTO_APPLY_LABELS[notice.requestedMode]}, within this conversation's limits.`;
    case "reconciled":
      return `The mode changed while your request was being confirmed. The server's current mode is ${AUTO_APPLY_LABELS[notice.acknowledgedMode]}.`;
    case "busy":
      return `The assistant is still working in this conversation, so the mode was not changed to ${AUTO_APPLY_LABELS[notice.requestedMode]}. Try again when it is idle.`;
    case "closed":
      return `This conversation has ended, so the mode was not changed to ${AUTO_APPLY_LABELS[notice.requestedMode]}.`;
    case "starting":
      return `The conversation is starting, so ${AUTO_APPLY_LABELS[notice.requestedMode]} was not applied. Choose it again once the conversation has started.`;
    case "conflict":
      return `The change to ${AUTO_APPLY_LABELS[notice.pendingMode]} is still being confirmed, so ${AUTO_APPLY_LABELS[notice.requestedMode]} was not sent.`;
    case "refused":
      return `The mode was not changed to ${AUTO_APPLY_LABELS[notice.requestedMode]}: ${notice.message}`;
  }
}

function describeUnavailability(bootstrap: NonNullable<UseAssistantSession["bootstrap"]>): { title: string; description: string } {
  return bootstrap.enabled !== true || bootstrap.providerStatus === "unavailable" || bootstrap.providerStatus === "disabled"
    ? { title: "The assistant is unavailable", description: "Studio works fully without it. An administrator can check the AI provider on the server." }
    : { title: "Nothing to ask on this screen", description: "The assistant has no abilities enabled here." };
}

function describeAbilities(session: UseAssistantSession): string {
  const appliesChanges = session.activeProvider?.riskProfile === "sandboxed-execution" || session.activeProvider?.supportedOperations.includes("tool-approval");
  return `The assistant sees what this screen shows, runs tools and ${appliesChanges ? "applies changes after your review" : "proposes changes for you to review"}.`;
}

function toIndicatorSessions(session: UseAssistantSession): AssistantSessionIndicatorSession[] {
  if (!session.sessionId) return [];
  const pendingProposals = session.proposals.filter(proposal => proposal.status === "awaiting-approval" || proposal.status === "approved").length;
  const pendingArtifacts = 0;
  const status: AssistantSessionIndicatorSession["status"] = session.error
    ? "failed"
    : pendingProposals > 0
      ? "waiting"
      : session.busy
        ? "active"
        : "background";
  return [{ id: session.sessionId, title: "Current session", status, pendingProposals, pendingArtifacts }];
}
