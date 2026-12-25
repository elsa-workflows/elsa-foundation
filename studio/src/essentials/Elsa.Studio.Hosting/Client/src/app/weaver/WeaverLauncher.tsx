import { StudioButton } from "@elsa-workflows/studio-ui";
import React from "react";
import { Sparkles } from "lucide-react";
import { WeaverSessionIndicator, type WeaverSessionIndicatorSession } from "./WeaverSessionIndicator";
import "./weaverControls.css";

export function WeaverLauncher({
  open,
  disabled,
  sessions = [],
  onClick
}: {
  open: boolean;
  disabled?: boolean;
  sessions?: WeaverSessionIndicatorSession[];
  onClick(): void;
}) {
  return (
    <StudioButton
      type="button"
      className="weaver-launcher"
      aria-expanded={open}
      aria-controls="studio-weaver-panel"
      disabled={disabled}
      onClick={onClick}
    >
      <Sparkles size={16} />
      <span>Weaver</span>
      <WeaverSessionIndicator sessions={sessions} />
    </StudioButton>
  );
}
