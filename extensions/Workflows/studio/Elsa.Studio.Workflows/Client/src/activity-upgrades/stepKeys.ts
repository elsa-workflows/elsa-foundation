const storageKey = (planId: string) => `elsa.activity-upgrade.${planId}`;

/** Used when the browser refuses storage; then only a reload loses track of the steps. */
const unsaved = new Map<string, Record<string, string>>();

/**
 * The key that Studio sent with each step. Sending the same key again never applies a step twice.
 * Kept for this browser tab, so that a reload can still ask the server what became of a step.
 */
export function readStepKeys(planId: string): Record<string, string> {
  const kept = unsaved.get(planId);
  if (kept) return kept;
  try { return JSON.parse(sessionStorage.getItem(storageKey(planId)) ?? "{}") as Record<string, string>; }
  catch { return {}; }
}

export function rememberStepKey(planId: string, stageId: string, key: string | null) {
  const { [stageId]: _previous, ...others } = readStepKeys(planId);
  const keys = key ? { ...others, [stageId]: key } : others;
  try {
    sessionStorage.setItem(storageKey(planId), JSON.stringify(keys));
    unsaved.delete(planId);
  }
  catch { unsaved.set(planId, keys); }
}
