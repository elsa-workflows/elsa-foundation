import { expect, type APIResponse } from "@playwright/test";

/** What a run's status read answers before the run's first turn commits. */
export const notRecordedYet = "NotRecordedYet";

/**
 * Reads a run's status for `expect.poll`. An accepted Execute is readable once its first turn commits; until then the
 * instance reads 404. `expect.poll` stops at the first callback that throws, so the 404 is answered as a status.
 */
export async function runStatus(fetch: (path: string) => Promise<APIResponse>, workflowExecutionId: string): Promise<string> {
  const path = `/runtime/workflows/instances/${workflowExecutionId}`;
  const response = await fetch(path);
  if (response.status() === 404) return notRecordedYet;
  expect(response.ok(), `GET ${path}: ${response.status()} ${await response.text()}`).toBe(true);
  return (await response.json() as { instance: { status: string } }).instance.status;
}
