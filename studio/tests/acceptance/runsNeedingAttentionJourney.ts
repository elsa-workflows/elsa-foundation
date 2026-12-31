import { expect, type Page, type TestInfo } from "@playwright/test";
import type { ActivityNode, WorkflowInstanceDetails } from "../../../modules/Workflows/studio/Elsa.Studio.Workflows/Client/src/workflow-model/workflowTypes";
import { executeWorkflow } from "./executeWorkflow.mjs";
import { runRow } from "./runRow";

type Capture = (page: Page, info: TestInfo, name: string) => Promise<void>;

/**
 * #7161: the Runs page answers which runs wait for a person. A bulk dispatch starts a child that faults, and its own
 * failed item then waits for a retry, so one start gives both kinds: a faulted run and a running one.
 */
export async function runsNeedingAttentionJourney(page: Page, info: TestInfo, capture: Capture,
  registerCleanup: (cleanup: () => Promise<void>) => void) {
  const backend = process.env.ELSA_WORKBENCH_URL;
  if (!backend) throw new Error("ELSA_WORKBENCH_URL is required");
  const api = async <T>(path: string, method = "GET", data?: unknown): Promise<T> => {
    const response = await page.request.fetch(`${backend}${path}`, { method, data, timeout: 15_000 });
    expect(response.ok(), `${method} ${path}: ${response.status()} ${await response.text()}`).toBe(true);
    return response.status() === 204 ? undefined as T : await response.json() as T;
  };
  await api("/_elsa/identity/login", "POST", { username: "admin", password: "Password123!" });

  const node = async (nodeId: string, type: string, inputs: Record<string, unknown> = {}): Promise<ActivityNode> => {
    const catalog = await api<{ items: { definition: { activityTypeKey: string; headVersionId: string } }[] }>(
      `/design/activities/definitions?search=${encodeURIComponent(type)}`);
    const activityVersionId = catalog.items.find(item => item.definition.activityTypeKey === type)?.definition.headVersionId;
    expect(activityVersionId, type).toBeTruthy();
    return { nodeId, activityVersionId: activityVersionId!, outputs: [],
      inputs: Object.entries(inputs).map(([referenceKey, value]) => ({ referenceKey, value: { expressionType: "Literal", value } })) };
  };
  const suffix = `${info.project.name} ${crypto.randomUUID().slice(0, 8)}`;
  const publish = async (name: string, rootActivity: ActivityNode) => {
    const submitted = await api<{ definition: { id: string }; version: { id: string } }>("/design/workflows/definitions/submit", "POST", {
      name: `${name} ${suffix}`, state: { variables: [], inputs: [], outputs: [], strategyOptions: { persistenceMode: "Durable" }, rootActivity }
    });
    registerCleanup(() => api(`/design/workflows/definitions/${submitted.definition.id}`, "DELETE"));
    const published = await api<{ artifactId: string; sourceReferenceId: string }>(`/publishing/workflows/${submitted.version.id}/publish`, "POST", {});
    return { definitionId: submitted.definition.id, ...published };
  };

  // Its own message gives each project its own executable: equal workflows share one.
  const child = await publish("Failing order", await node("fail", "Elsa.Fault", { message: `${suffix}: the order has no address.` }));
  const parent = await publish("Order batch", {
    ...await node("batch", "Elsa.BulkDispatchWorkflows", { Items: ["order-1"], RetryFailedItems: true }),
    structure: { kind: "elsa.bulk-dispatch-workflows.structure", schemaVersion: "1.0.0", payload: {
      dispatch: await node("dispatch", "Elsa.DispatchWorkflow", { WorkflowDefinitionId: child.definitionId, WaitForCompletion: true }),
      childFaulted: await node("report", "Elsa.Fault", { message: "An order failed." })
    } }
  });
  const { workflowExecutionId: batchRun } = await executeWorkflow<{ workflowExecutionId: string }>(
    (path, data) => page.request.fetch(`${backend}${path}`, { method: "POST", data, timeout: 15_000 }),
    `/runtime/workflows/executables/${parent.artifactId}/execute`, { sourceReferenceId: parent.sourceReferenceId });
  registerCleanup(async () => {
    const response = await page.request.post(`${backend}/runtime/workflows/instances/${encodeURIComponent(batchRun)}/cancel`, { timeout: 5_000 });
    if (![200, 404, 409].includes(response.status())) throw new Error(`Cancel cleanup for ${batchRun}: ${response.status()}`);
  });

  // An accepted start reads as 404 until its first durable commit.
  const readRun = async () => {
    const response = await page.request.get(`${backend}/runtime/workflows/instances/${encodeURIComponent(batchRun)}`, { timeout: 15_000 });
    return response.status() === 404 ? undefined : (await response.json() as WorkflowInstanceDetails).instance;
  };
  await expect.poll(readRun, { timeout: 30_000 }).toMatchObject({ status: "Running", needsAttention: true });
  const { items: [childRun] } = await api<{ items: { workflowExecutionId: string }[] }>(
    `/runtime/workflows/instances/page?needsAttention=true&definitionId=${encodeURIComponent(child.definitionId)}`);

  await page.goto("/workflows/instances");
  await page.getByRole("tab", { name: "Needs attention", exact: true }).click();
  await expect(page).toHaveURL(/[?&]needsAttention=true(&|$)/);
  await expect(runRow(page, batchRun)).toContainText("Running");
  await expect(runRow(page, batchRun)).toContainText("Retry needed");
  await expect(runRow(page, childRun!.workflowExecutionId)).toContainText("Faulted");
  await capture(page, info, "runs-needing-attention");

  // Nothing was fixed, so the activity fails again. That is another incident, which waits for a new retry.
  const waitingIncident = async () => (await api<{ activityRetries?: { incidentId: string }[] }>(
    `/runtime/workflows/instances/${encodeURIComponent(batchRun)}/recovery`)).activityRetries?.[0]?.incidentId;
  const firstIncident = await waitingIncident();
  await runRow(page, batchRun).getByRole("link").first().click();
  await expect(page.getByRole("status").filter({ hasText: "1 failed activity waits for a retry. Fix the cause first." })).toBeVisible();
  await capture(page, info, "run-with-failed-activity");
  await page.getByRole("button", { name: "Retry", exact: true }).click();
  await expect(page.getByRole("status").filter({ hasText: "After the retry, 1 failed activity waits for a retry." })).toBeVisible({ timeout: 30_000 });
  expect(await waitingIncident()).not.toBe(firstIncident);
  await capture(page, info, "run-after-retry");
  await page.getByRole("button", { name: /1 incident/ }).last().click();
  await page.getByRole("tab", { name: /^Issues/ }).click();
  // Both failures have the same text. Their times tell them apart.
  const times = await page.locator(".wf-instance-incident-summary time").allTextContents();
  expect(times).toHaveLength(2);
  expect(new Set(times).size).toBe(2);
  await page.getByRole("button", { name: "Open incident details", exact: true }).last().click();
  await expect(page.getByRole("dialog")).toContainText("retry it at the top of this run");
  await page.goto("/workflows/instances?needsAttention=true");

  // The list retries the failed activities of selected runs. A run that ended has none to retry.
  const secondIncident = await waitingIncident();
  expect(secondIncident).toBeTruthy();
  await runRow(page, batchRun).getByRole("checkbox").check();
  await runRow(page, childRun!.workflowExecutionId).getByRole("checkbox").check();
  await capture(page, info, "runs-selected-for-retry");
  await page.getByRole("button", { name: "Retry failed activities (1 of 2 runs)", exact: true }).click();
  await expect(page.getByRole("status").filter({ hasText: "Retry requested for 1 run." })).toBeVisible();
  await capture(page, info, "runs-asked-to-retry");
  // No activity waits while the retry runs, so the list may have refreshed itself too early to show the outcome.
  await expect.poll(async () => [undefined, secondIncident].includes(await waitingIncident()), { timeout: 30_000 }).toBe(false);
  await page.getByRole("button", { name: "Refresh runs", exact: true }).click();
  await expect(runRow(page, batchRun)).toContainText("Retry needed");
  await capture(page, info, "runs-after-retry-from-list");

  // A cancelled run no longer waits for anybody.
  await runRow(page, batchRun).getByRole("button", { name: /^Actions for / }).click();
  await page.getByRole("menuitem", { name: "Cancel run", exact: true }).click();
  await page.getByRole("dialog").getByRole("button", { name: "Cancel run", exact: true }).click();
  await expect(page.getByRole("status").filter({ hasText: `Workflow run ${batchRun} was cancelled.` })).toBeVisible();
  await expect(runRow(page, batchRun)).toHaveCount(0);
  await expect(runRow(page, childRun!.workflowExecutionId)).toBeVisible();
  await capture(page, info, "runs-needing-attention-after-cancel");
}
