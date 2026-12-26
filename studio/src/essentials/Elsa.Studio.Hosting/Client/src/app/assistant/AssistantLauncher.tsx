import { StudioButton } from "@elsa-workflows/studio-ui";
import React from "react";
import { Sparkles } from "lucide-react";
import { AssistantSessionIndicator, type AssistantSessionIndicatorSession } from "./AssistantSessionIndicator";
import "./assistantControls.css";

export function AssistantLauncher({
  open,
  disabled,
  sessions = [],
  onClick
}: {
  open: boolean;
  disabled?: boolean;
  sessions?: AssistantSessionIndicatorSession[];
  onClick(): void;
}) {
  return (
    <StudioButton
      type="button"
      className="assistant-launcher"
      aria-expanded={open}
      aria-controls="studio-assistant-panel"
      disabled={disabled}
      onClick={onClick}
    >
      <Sparkles size={16} />
      <span>Assistant</span>
      <AssistantSessionIndicator sessions={sessions} />
    </StudioButton>
  );
}
