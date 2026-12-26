import type { StudioAssistantRegistry, StudioAiPromptActionContribution } from "@elsa-workflows/studio-sdk";

export function findAiAction(ai: StudioAssistantRegistry, id: string) {
  return ai.promptActions.list().find(action => action.id === id) ?? null;
}

export function dispatchAiAction<TContext>(ai: StudioAssistantRegistry, action: StudioAiPromptActionContribution<TContext>, context: TContext) {
  const prompt = action.createPrompt(context);
  if (!prompt) return false;

  ai.dispatchPrompt(prompt);
  return true;
}
