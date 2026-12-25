import type { StudioWeaverRegistry, StudioAiPromptActionContribution } from "@elsa-workflows/studio-sdk";

export function findAiAction(ai: StudioWeaverRegistry, id: string) {
  return ai.promptActions.list().find(action => action.id === id) ?? null;
}

export function dispatchAiAction<TContext>(ai: StudioWeaverRegistry, action: StudioAiPromptActionContribution<TContext>, context: TContext) {
  const prompt = action.createPrompt(context);
  if (!prompt) return false;

  ai.dispatchPrompt(prompt);
  return true;
}
