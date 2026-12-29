import { StudioButton } from "@elsa-workflows/studio-ui";
import React from "react";
import { Sparkles } from "lucide-react";
import { AssistantSessionIndicator, type AssistantSessionIndicatorSession } from "./AssistantSessionIndicator";
import { ASSISTANT_PANEL_ID } from "./AssistantSurface";
import "./assistantLauncher.css";

export function AssistantLauncher({
  open,
  disabled,
  sessions = [],
  ref,
  onClick
}: {
  open: boolean;
  disabled?: boolean;
  sessions?: AssistantSessionIndicatorSession[];
  ref?: React.Ref<HTMLButtonElement>;
  onClick(): void;
}) {
  return (
    <StudioButton
      ref={ref}
      type="button"
      className="assistant-launcher"
      aria-expanded={open}
      aria-controls={open ? ASSISTANT_PANEL_ID : undefined}
      disabled={disabled}
      onClick={onClick}
    >
      <Sparkles size={16} />
      <span>Assistant</span>
      <AssistantSessionIndicator sessions={sessions} />
    </StudioButton>
  );
}
