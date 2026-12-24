import { expect, type Page, type TestInfo } from "@playwright/test";
import type { Capture, CorePreviewStack, Receipt } from "./corePreviewSmokeJourney";
import { executeWorkflow } from "./executeWorkflow.mjs";

export async function corePreviewParkRecoveryJourney(page: Page, info: TestInfo, stack: CorePreviewStack,
  capture: Capture, receipt: Receipt) {
  const waitRoute = "ux-core-preview/park-recovery";
  const responseBody = "park-recovery-qualification";
  const api = async <T>(path: string, data?: object): Promise<T> => {
    const response = data ? await page.request.post(`${stack.backend}${path}`, { data }) : await page.request.get(`${stack.backend}${path}`);
    expect(response.ok(), await response.text()).toBe(true);
    return await response.json() as T;
  };
  const node = async (nodeId: string, type: string, inputs: Record<string, unknown> = {}) => {
    const catalog = await api<{ items: Array<{ definition: { activityTypeKey: string; headVersionId: string } }> }>(
      `/design/activities/definitions?search=${encodeURIComponent(type)}`);
    const activityVersionId = catalog.items.find(item => item.definition.activityTypeKey === type)?.definition.headVersionId;
    expect(activityVersionId, type).toBeTruthy();
    return { nodeId, activityVersionId, outputs: [],
      inputs: Object.entries(inputs).map(([referenceKey, value]) => ({ referenceKey, value: { expressionType: "Literal", value } })) };
  };
  const wait = await node("wait", "Elsa.HttpEndpoint",
    { Path: waitRoute, CanStartWorkflow: false, SupportedMethods: ["POST"] });
  const answer = await node("answer", "Elsa.WriteHttpResponse", { StatusCode: 200 });
  answer.inputs.push({ referenceKey: "Body", value: { expressionType: "JavaScript", value: `'${responseBody}'` } });
  const root = await node("root", "Elsa.Sequence");
  const workflow = await api<{ version: { id: string } }>("/design/workflows/definitions/submit", {
    name: "Parked HTTP workflow", state: { rootActivity: { ...root, structure: {
      kind: "elsa.sequence.structure", schemaVersion: "1.0.0", payload: { activities: [wait, answer] }
    } }, variables: [], inputs: [], outputs: [] }
  });
  const published = await api<{ artifactId: string }>(`/publishing/workflows/${encodeURIComponent(workflow.version.id)}/publish`, {});
  const started = await executeWorkflow<{ workflowExecutionId: string }>((p, d) => page.request.post(`${stack.backend}${p}`, { data: d }), `/runtime/workflows/executables/${encodeURIComponent(published.artifactId)}/execute`, {});
  const runId = encodeURIComponent(started.workflowExecutionId);
  const runPath = `/runtime/workflows/instances/${runId}`;
  const recoveryPath = `${runPath}/recovery`;
  const browserPath = `/workflows/instances/${runId}`;
  const continueRun = () => page.request.post(`${stack.backend}/workflows/http/${waitRoute}`, { data: {} });
  await expect.poll(async () => (await continueRun()).status(), { timeout: 30_000 }).toBe(500);
  await expect.poll(async () => (await api<{ status: string }>(recoveryPath)).status).toBe("Available");

  await page.goto(browserPath);
  // This HTTP reply channel has gone away. Resume and send a fresh request after recovery.
  const advanced = page.locator(".wf-park-recovery summary").filter({ hasText: /^Advanced$/ });
  const action = page.getByRole("button", { name: "Resume without retry", exact: true });
  await expect(advanced).toBeVisible();
  await expect(action).toBeHidden();
  await expect(page.getByRole("button", { name: "Retry failed delivery" })).toHaveCount(0);
  await expect(page.getByText("This run is parked. Retry is unavailable for this delivery.")).toBeVisible();
  await capture(page, info, "parked-run");

  const evidence = await api<{ faultSummary: string; deliveries: { state: string; kind: string }[] }>(`${runPath}/park`);
  const details = page.locator("summary").filter({ hasText: /^Park details$/ });
  await expect(details).toBeVisible();
  await details.focus();
  await page.keyboard.press("Enter");
  await expect(details).toBeFocused();
  await expect(page.getByText(evidence.faultSummary, { exact: true })).toBeVisible();
  if (evidence.deliveries.length) {
    const kept = page.getByRole("list", { name: "Kept deliveries" });
    await expect(kept.getByRole("listitem")).toHaveCount(evidence.deliveries.length);
    await expect(kept.getByRole("listitem").first()).toContainText(evidence.deliveries[0]!.state);
  } else {
    await expect(page.getByText("No kept deliveries.", { exact: true })).toBeVisible();
  }
  await capture(page, info, "park-evidence");
  const desktop = page.viewportSize();
  if (desktop) {
    await page.setViewportSize({ width: 390, height: 844 });
    await expect(page.getByText(evidence.faultSummary, { exact: true })).toBeVisible();
    await capture(page, info, "park-evidence-narrow");
    await page.setViewportSize(desktop);
  }
  await details.focus();
  await page.keyboard.press("Enter");

  const sameRecovery = (url: URL) => url.pathname === recoveryPath;
  let denyFirstRead = false;
  await page.route(sameRecovery, async route => {
    if (route.request().method() === "GET") {
      denyFirstRead = true;
      await route.fulfill({ status: 403, headers: {
        "Access-Control-Allow-Origin": new URL(page.url()).origin, "Access-Control-Allow-Credentials": "true"
      } });
    } else await route.continue();
  });
  await page.reload();
  await expect.poll(() => denyFirstRead).toBe(true);
  await expect(advanced).toHaveCount(0);
  await expect(action).toHaveCount(0);
  await page.unroute(sameRecovery);
  await page.getByRole("button", { name: "Refresh execution", exact: true }).click();
  await advanced.focus();
  await page.keyboard.press("Enter");
  await expect(page.getByText("Skipping the failed delivery can leave this run waiting indefinitely.")).toBeVisible();
  await expect(action).toBeVisible();

  await page.route(sameRecovery, async route => {
    if (route.request().method() === "POST") await route.continue({ postData: JSON.stringify({ mode: "Resume", token: "stale-qualification-selection" }) });
    else await route.continue();
  });
  const stale = page.waitForResponse(response => sameRecovery(new URL(response.url())) && response.request().method() === "POST");
  await action.focus();
  await page.keyboard.press("Enter");
  expect((await stale).status()).toBe(409);
  await expect(page.getByText("This run changed. Check its current state before recovering it.")).toBeVisible();
  await expect(action).toBeEnabled();
  await expect(action).toBeFocused();
  await capture(page, info, "park-recovery-stale");
  await page.unroute(sameRecovery);

  let submissions = 0;
  let failedConfirmation = false;
  await page.route(sameRecovery, async route => {
    if (route.request().method() === "POST") submissions++;
    if (route.request().method() === "GET" && submissions > 0 && !failedConfirmation) {
      failedConfirmation = true;
      await route.fulfill({ status: 503, headers: {
        "Access-Control-Allow-Origin": new URL(page.url()).origin, "Access-Control-Allow-Credentials": "true"
      } });
    } else await route.continue();
  });
  const admitted = page.waitForResponse(response => sameRecovery(new URL(response.url())) && response.request().method() === "POST");
  await action.click();
  const admission = await admitted;
  expect(admission.status()).toBe(202);
  expect(admission.request().postDataJSON()).toEqual({ mode: "Resume", token: expect.any(String) });
  const cleared = page.getByText("This run is no longer parked.");
  await expect(cleared).toBeVisible();
  expect(failedConfirmation).toBe(true);
  expect(submissions).toBe(1);
  await expect(action).toHaveCount(0);
  await expect(cleared).toBeFocused();
  await expect(details).toHaveCount(0);
  await page.unroute(sameRecovery);
  await capture(page, info, "park-recovered");
  const continued = await continueRun();
  expect(continued.status(), await continued.text()).toBe(200);
  expect(await continued.text()).toBe(responseBody);
  expect(await api<{ instance: { workflowExecutionId: string; status: string } }>(runPath)).toMatchObject({
    instance: { workflowExecutionId: started.workflowExecutionId, status: "Completed" }
  });
  await page.getByRole("button", { name: "Refresh execution", exact: true }).click();
  await expect(page.getByText("Completed", { exact: true }).first()).toBeVisible();
  await expect(cleared).toHaveCount(0);
  const activities = page.getByRole("region", { name: "Executed activities", exact: true });
  await expect(activities.locator('[data-status="Completed"]').filter({ hasText: /Write Http Response/i })).toBeVisible();
  await expect(activities.locator('[data-status="Running"]')).toHaveCount(0);
  await capture(page, info, "park-run-completed");
  await receipt(info, "park-recovery.json", { runId: started.workflowExecutionId,
    authorization: "browser visibility after controlled 403; actual server grants qualified by #6039",
    inspectedPark: { deliveryCount: evidence.deliveries.length, openedByKeyboard: true, narrowWidth: 390, hiddenAfterRecovery: true },
    mode: "Resume", stale: 409, admitted: 202, confirmationReadRetried: failedConfirmation, submissions,
    committed: "NotParked", continued: responseBody, terminal: "Completed" });
}
