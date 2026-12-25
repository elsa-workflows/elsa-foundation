const storageKey = (planId: string) => `elsa.activity-upgrade.${planId}`;

/**
 * The key that Studio sent with each step. Sending the same key again never applies a step twice.
 * Kept for this browser tab, so that a reload can still ask the server what became of a step.
 */
export function readStepKeys(planId: string): Record<string, string> {
  try { return JSON.parse(sessionStorage.getItem(storageKey(planId)) ?? "{}") as Record<string, string>; }
  catch { return {}; }
}

export function rememberStepKey(planId: string, stageId: string, key: string | null) {
  const { [stageId]: _previous, ...others } = readStepKeys(planId);
  try { sessionStorage.setItem(storageKey(planId), JSON.stringify(key ? { ...others, [stageId]: key } : others)); }
  catch { /* Without storage only a reload loses track of the step. */ }
}
