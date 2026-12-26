import { StudioButton } from "@elsa-workflows/studio-ui";
import React from "react";
import type { StudioAssistantPromptStarterContribution } from "@elsa-workflows/studio-sdk";

export function AssistantPromptStarters({
  prompts,
  disabled,
  onSelect
}: {
  prompts: StudioAssistantPromptStarterContribution[];
  disabled?: boolean;
  onSelect(prompt: string, capabilityId?: string): void;
}) {
  if (prompts.length === 0) {
    return null;
  }

  return (
    <div className="assistant-prompt-starters" aria-label="Suggested prompts">
      {prompts.map(prompt => (
        <StudioButton key={prompt.id} type="button" disabled={disabled} onClick={() => onSelect(prompt.prompt, prompt.requiredCapabilities?.[0])}>
          {prompt.label}
        </StudioButton>
      ))}
    </div>
  );
}
