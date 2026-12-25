/** What Studio sent for a step. Sending the same key again never applies the step twice. */
export interface StepRequest {
  idempotencyKey: string;
  receiptId?: string;
}

const storageKey = (planId: string) => `elsa.activity-upgrade.${planId}`;

/** Kept for this browser tab, so that a reload can still ask the server what became of a step. */
export function readStepRequests(planId: string): Record<string, StepRequest> {
  try { return JSON.parse(sessionStorage.getItem(storageKey(planId)) ?? "{}") as Record<string, StepRequest>; }
  catch { return {}; }
}

export function rememberStepRequest(planId: string, stageId: string, request: StepRequest | null) {
  const { [stageId]: _previous, ...others } = readStepRequests(planId);
  try { sessionStorage.setItem(storageKey(planId), JSON.stringify(request ? { ...others, [stageId]: request } : others)); }
  catch { /* Without storage only a reload loses track of the step. */ }
}
