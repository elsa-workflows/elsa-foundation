import { useMay, type StudioAssistantRegistry, type StudioAiPromptActionContribution } from "@elsa-workflows/studio-sdk";

/** An action of the assistant, or null where the module or the user's access to the assistant is missing. */
export function useAiAction(ai: StudioAssistantRegistry, id: string) {
  if (!useMay()("assistant:use")) return null;
  return ai.promptActions.list().find(action => action.id === id) ?? null;
}

export function dispatchAiAction<TContext>(ai: StudioAssistantRegistry, action: StudioAiPromptActionContribution<TContext>, context: TContext) {
  const prompt = action.createPrompt(context);
  if (!prompt) return false;

  ai.dispatchPrompt(prompt);
  return true;
}
