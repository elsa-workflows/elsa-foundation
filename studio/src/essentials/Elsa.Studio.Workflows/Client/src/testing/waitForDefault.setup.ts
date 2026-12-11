import { vi } from "vitest";

// On a busy machine, such as a full suite running beside another, some correct waits need more than vi.waitFor's default
// of one second (#6445, #6449). A wait that passes still returns as soon as its check holds, so only a wait that is going
// to fail takes longer to say so. A timeout given in the call still wins.
export const workflowsWaitForTimeout = 5_000;
const waitFor = vi.waitFor.bind(vi);
vi.waitFor = ((callback, options) => waitFor(callback,
  typeof options === "number" ? options : { timeout: workflowsWaitForTimeout, ...options })) as typeof vi.waitFor;
