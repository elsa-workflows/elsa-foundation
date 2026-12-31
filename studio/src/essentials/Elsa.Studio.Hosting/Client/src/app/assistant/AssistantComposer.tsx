import { StudioButton, StudioIconButton } from "@elsa-workflows/studio-ui";
import React, { useRef, useState } from "react";
import { MessageSquarePlus, Send, Square, X } from "lucide-react";
import type { AssistantFollowup } from "./useAssistantSession";

export function AssistantComposer({
  disabled,
  busy,
  followups,
  onSubmit,
  onStop,
  onRemoveFollowup
}: {
  disabled?: boolean;
  busy: boolean;
  followups: AssistantFollowup[];
  onSubmit(message: string): void;
  onStop(): void;
  onRemoveFollowup(id: string): void;
}) {
  const [message, setMessage] = useState("");
  const input = useRef<HTMLTextAreaElement>(null);

  function submit() {
    const trimmed = message.trim();
    if (!trimmed || disabled) return;
    onSubmit(trimmed);
    setMessage("");
    input.current?.focus();
  }

  function onKeyDown(event: React.KeyboardEvent<HTMLTextAreaElement>) {
    if (event.key === "Enter" && !event.shiftKey) {
      event.preventDefault();
      submit();
    }
  }

  return (
    <div className="assistant-composer">
      {followups.length > 0 ? (
        <div className="assistant-followups" aria-label="Queued follow-ups">
          {followups.map(followup => (
            <span key={followup.id} className="assistant-followup-chip">
              <MessageSquarePlus size={12} />
              <span>{followup.message}</span>
              <StudioIconButton type="button" aria-label="Remove queued follow-up" onClick={() => onRemoveFollowup(followup.id)}>
                <X size={11} />
              </StudioIconButton>
            </span>
          ))}
        </div>
      ) : null}
      <div className="assistant-composer-input">
        <textarea
          ref={input}
          aria-label="Ask the assistant"
          value={message}
          disabled={disabled}
          rows={2}
          placeholder={busy ? "Add a follow-up to steer the assistant…" : "Ask the assistant…"}
          onChange={event => setMessage(event.target.value)}
          onKeyDown={onKeyDown}
        />
        {busy ? (
          <StudioButton aria-label="Stop the assistant" onClick={onStop}>
            <Square size={14} /> Stop
          </StudioButton>
        ) : (
          <StudioIconButton type="button" className="assistant-send" aria-label="Send message" disabled={disabled || message.trim().length === 0} onClick={submit}>
            <Send size={14} />
          </StudioIconButton>
        )}
      </div>
    </div>
  );
}
