import { StudioButton, StudioIconButton, TechnicalDetails } from "@elsa-workflows/studio-ui";
import React from "react";
import { Bot, Play, ThumbsDown, ThumbsUp, Undo2, User } from "lucide-react";
import ReactMarkdown, { type Components } from "react-markdown";
import remarkGfm from "remark-gfm";
import type { AssistantMessageViewModel } from "./assistantTypes";
import { ASSISTANT_AUTO_APPLY_LABELS } from "./useAssistantSession";

const PLACEHOLDER = "Awaiting assistant response…";

// Code/JSON blocks beyond either threshold are collapsed behind a disclosure so long, technical
// payloads (e.g. an activity-catalog dump) don't flood the conversation. Tuned for the narrow dock.
const COLLAPSE_LINE_THRESHOLD = 12;
const COLLAPSE_CHAR_THRESHOLD = 600;

// react-markdown renders fenced code as <pre><code>…</code></pre>; overriding <pre> lets us wrap the
// whole block with the shared disclosure.
const markdownComponents: Components = {
  pre({ children, ...props }) {
    const text = extractCodeText(children);
    const lineCount = text.replace(/\n+$/, "").split("\n").length;
    const block = <pre {...props}>{children}</pre>;
    if (lineCount <= COLLAPSE_LINE_THRESHOLD && text.length <= COLLAPSE_CHAR_THRESHOLD) return block;
    return (
      <TechnicalDetails label={`${lineCount} line${lineCount === 1 ? "" : "s"} of code`}>
        {block}
      </TechnicalDetails>
    );
  }
};

function extractCodeText(node: React.ReactNode): string {
  if (node === null || node === undefined || typeof node === "boolean") return "";
  if (typeof node === "string" || typeof node === "number") return String(node);
  if (Array.isArray(node)) return node.map(extractCodeText).join("");
  if (React.isValidElement(node)) return extractCodeText((node.props as { children?: React.ReactNode }).children);
  return "";
}

export function AssistantMessageList({
  messages,
  streaming,
  onFeedback,
  canStart = false,
  pendingActionIds,
  onStart,
  onWithdraw
}: {
  messages: AssistantMessageViewModel[];
  streaming: boolean;
  onFeedback?(messageId: string, rating: "positive" | "negative"): void;
  /** Preview (#3441): whether a recorded prompt may be started now; nothing ever starts on its own. */
  canStart?: boolean;
  pendingActionIds?: ReadonlySet<string>;
  onStart?(messageId: string): void;
  onWithdraw?(messageId: string): void;
}) {
  if (messages.length === 0) {
    return (
      <div className="assistant-empty">
        <Bot size={24} />
        <strong>Ask the assistant about the current Studio context.</strong>
        <span>The assistant can read context, run tools, and propose reviewable changes in the current Studio context.</span>
      </div>
    );
  }

  return (
    <ol className="assistant-messages" aria-live="polite">
      {messages.map(message => (
        <li
          key={message.id}
          className="assistant-message"
          data-message-id={message.id}
          data-role={message.role}
          data-status={message.status}
          data-accepted-policy-revision={message.acceptedPolicy?.revision}
          data-accepted-autonomy-mode={message.acceptedPolicy?.autonomyMode}
          data-status-reason={message.statusReason}
          data-notice={message.noticeCode}
        >
          <span className="assistant-message-avatar" aria-hidden="true">
            {message.role === "user" ? <User size={15} /> : <Bot size={15} />}
          </span>
          <div className="assistant-message-body">
            <AssistantMessageContent message={message} streaming={streaming} />
            {message.role === "assistant" && message.acceptedPolicy ? (
              // Attributed to the policy that admitted the turn; a later selection never relabels it.
              <small className="assistant-message-policy">
                {message.acceptedPolicy.autonomyMode
                  ? `Accepted under ${ASSISTANT_AUTO_APPLY_LABELS[message.acceptedPolicy.autonomyMode]}`
                  : `Accepted under policy revision ${message.acceptedPolicy.revision}`}
              </small>
            ) : null}
            <AssistantMessageOutcome message={message} streaming={streaming} canStart={canStart} pending={pendingActionIds?.has(`withdraw:${message.id}`) ?? false} onStart={onStart} onWithdraw={onWithdraw} />
            {message.role === "assistant" && message.status === "completed" && onFeedback ? (
              <div className="assistant-feedback" aria-label="Message feedback">
                <StudioIconButton type="button" aria-label="Helpful response" onClick={() => onFeedback(message.id, "positive")}>
                  <ThumbsUp size={13} />
                </StudioIconButton>
                <StudioIconButton type="button" aria-label="Unhelpful response" onClick={() => onFeedback(message.id, "negative")}>
                  <ThumbsDown size={13} />
                </StudioIconButton>
              </div>
            ) : null}
          </div>
        </li>
      ))}
    </ol>
  );
}

/** Preview (#3441): the recorded outcome of a message that did not simply complete, with its explicit actions. */
function AssistantMessageOutcome({ message, streaming, canStart, pending, onStart, onWithdraw }: {
  message: AssistantMessageViewModel;
  streaming: boolean;
  canStart: boolean;
  pending: boolean;
  onStart?(messageId: string): void;
  onWithdraw?(messageId: string): void;
}) {
  const label = describeOutcome(message, streaming);
  if (!label) return null;
  const notStarted = message.role === "user" && message.status === "pending";
  const resumable = message.role === "user" && (notStarted || message.status === "streaming") && !streaming;
  return (
    <div className="assistant-message-outcome" role="status">
      <small>{label}</small>
      {resumable && onStart ? (
        <div className="assistant-message-actions">
          <StudioButton type="button" disabled={!canStart || pending} onClick={() => onStart(message.id)}><Play size={13} /> {notStarted ? "Start" : "Continue"}</StudioButton>
          {notStarted && onWithdraw ? <StudioButton type="button" disabled={!canStart || pending} onClick={() => onWithdraw(message.id)}><Undo2 size={13} /> Withdraw</StudioButton> : null}
        </div>
      ) : null}
    </div>
  );
}

function describeOutcome(message: AssistantMessageViewModel, streaming: boolean): string | null {
  if (message.status === "cancelled") {
    if (message.statusReason === "interrupted") return "Interrupted. The turn stopped when its connection or the server ended. Nothing was sent again.";
    if (message.statusReason === "user-stop") return "Stopped by you.";
    if (message.statusReason === "withdrawn") return "Withdrawn before it started.";
    return message.role === "user" ? "Cancelled. The turn's stream closed before it finished. Nothing was sent again." : null;
  }
  if (message.role === "user" && message.status === "pending" && !streaming) return "Not started. Start runs this accepted prompt once; it is never sent again.";
  if (message.role === "user" && message.status === "streaming" && !streaming) return "Paused or still running elsewhere. Continue runs it once; it is never sent again.";
  if (message.role === "assistant" && message.status === "failed") return "Not completed. This partial answer was not accepted.";
  return null;
}

function AssistantMessageContent({ message, streaming }: { message: AssistantMessageViewModel; streaming: boolean }) {
  const isAwaiting = message.content === PLACEHOLDER || message.content.length === 0;
  const showCaret = streaming && message.role === "assistant" && message.status === "streaming";

  if (message.role === "assistant" && !isAwaiting) {
    return (
      <div className="assistant-markdown">
        <ReactMarkdown remarkPlugins={[remarkGfm]} components={markdownComponents}>{message.content}</ReactMarkdown>
        {showCaret ? <span className="assistant-caret" aria-hidden="true" /> : null}
      </div>
    );
  }

  if (isAwaiting && showCaret) {
    return <p className="assistant-message-text"><span className="assistant-caret" aria-hidden="true" /></p>;
  }

  // User, tool, error, system, and not-yet-streamed content render as plain text (no markdown / no raw-JSON surprises).
  return <p className="assistant-message-text">{isAwaiting ? "…" : message.content}</p>;
}
