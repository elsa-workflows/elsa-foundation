import { expect, type Locator, type Page, type TestInfo } from "@playwright/test";
import { writeFileSync } from "node:fs";
import { dashboardBackend } from "./dashboardJourneySupport";
import { executeWorkflow } from "./executeWorkflow.mjs";
import type { WorkflowInstanceDetails } from "../../src/essentials/Elsa.Studio.Workflows/Client/src/workflowTypes";

type Capture = (page: Page, info: TestInfo, name: string) => Promise<void>;

/**
 * #6212: an operator cancels waiting runs of a published Delay from the run header and from its Runs row.
 * #6745: a run cancelled elsewhere while its header menu is open keeps keyboard focus inside the menu.
 */
export async function runCancellationJourney(page: Page, info: TestInfo, capture: Capture,
  registerCleanup: (cleanup: () => Promise<void>) => void) {
  const backend = process.env.ELSA_WORKBENCH_URL;
  if (!backend) throw new Error("ELSA_WORKBENCH_URL is required");
  const api = async <T>(path: string, method = "GET", data?: unknown): Promise<T> => {
    const response = await page.request.fetch(`${backend}${path}`, { method, data, timeout: 15_000 });
    expect(response.ok(), `${method} ${path}: ${response.status()} ${await response.text()}`).toBe(true);
    return response.status() === 204 ? undefined as T : await response.json() as T;
  };
  await api("/_elsa/identity/login", "POST", { username: "admin", password: "Password123!" });
  const type = "Elsa.Delay";
  const catalog = await api<{ items: { definition: { activityTypeKey: string; headVersionId: string } }[] }>(
    `/design/activities/definitions?search=${encodeURIComponent(type)}`);
  const delay = catalog.items.find(item => item.definition.activityTypeKey === type)?.definition.headVersionId;
  expect(delay, "The stock Workbench registers the kernel Delay activity").toBeTruthy();
  const submitted = await api<{ definition: { id: string }; version: { id: string } }>("/design/workflows/definitions/submit", "POST", {
    name: `Cancel runs ${info.project.name} ${crypto.randomUUID().slice(0, 8)}`,
    state: { variables: [], inputs: [], outputs: [], strategyOptions: { persistenceMode: "Durable" },
      rootActivity: { nodeId: "wait", activityVersionId: delay, outputs: [],
        inputs: [{ referenceKey: "Duration", value: { expressionType: "Literal", value: "00:30:00" } }] } }
  });
  const runs: string[] = [];
  const runPath = (id: string) => `/runtime/workflows/instances/${encodeURIComponent(id)}`;
  // Ends every run this journey started, whatever step failed, before the definition is deleted.
  registerCleanup(async () => {
    for (const id of runs) {
      const response = await page.request.post(`${backend}${runPath(id)}/cancel`, { timeout: 5_000 });
      if (![200, 404, 409].includes(response.status())) throw new Error(`Cancel cleanup for ${id}: ${response.status()}`);
    }
    await api(`/design/workflows/definitions/${submitted.definition.id}`, "DELETE");
  });
  const published = await api<{ artifactId: string; sourceReferenceId: string }>(
    `/publishing/workflows/${submitted.version.id}/publish`, "POST", {});
  const start = async () => {
    const { workflowExecutionId } = await executeWorkflow<{ workflowExecutionId: string }>(
      (p, d) => page.request.fetch(`${backend}${p}`, { method: "POST", data: d, timeout: 15_000 }),
      `/runtime/workflows/executables/${published.artifactId}/execute`, { sourceReferenceId: published.sourceReferenceId });
    runs.push(workflowExecutionId);
    return workflowExecutionId;
  };
  const headerRun = await start();
  const rowRun = await start();
  const keptRun = await start();
  // An accepted start reads as 404 until its first durable commit. A run waiting on its timer reads as Running;
  // Suspended is reserved for a run an operator suspended.
  const readStatus = async (id: string) => {
    const response = await page.request.get(`${backend}${runPath(id)}`, { timeout: 15_000 });
    if (response.status() === 404) return "not committed";
    expect(response.status(), `GET ${runPath(id)}`).toBe(200);
    return (await response.json() as WorkflowInstanceDetails).instance.status;
  };
  for (const id of runs)
    await expect.poll(() => readStatus(id), { timeout: 30_000 }).toBe("Running");

  const confirm = async (id: string, name?: string) => {
    const dialog = page.getByRole("dialog", { name: `Cancel workflow run ${id}?`, exact: true });
    await expect(dialog).toContainText("The run stops now and is marked Cancelled.");
    await expect(dialog.getByRole("button", { name: "Keep running", exact: true })).toBeVisible();
    if (name) await capture(page, info, name);
    await dialog.getByRole("button", { name: "Cancel run", exact: true }).click();
    await expect(dialog).toHaveCount(0);
  };

  // From the open run: the header's ⋯ menu.
  await page.goto(`/workflows/instances/${encodeURIComponent(headerRun)}`);
  const header = page.getByRole("group", { name: "Run workspace actions", exact: true });
  await expect(header.locator(".wf-detail-header__identity")).toContainText("Running");
  const more = header.getByRole("button", { name: "More run actions", exact: true });
  await more.click();
  const headerMenu = page.getByRole("menu", { name: "More run actions", exact: true });
  const headerCancel = headerMenu.getByRole("menuitem", { name: "Cancel run", exact: true });
  await expect(headerCancel).toHaveAttribute("data-destructive", "true");
  await capture(page, info, "run-cancel-header-menu");
  await headerCancel.click();
  await confirm(headerRun, "run-cancel-confirmation");
  const headerNotice = header.getByRole("status").filter({ hasText: `Workflow run ${headerRun} was cancelled.` });
  await expect(headerNotice).toBeVisible();
  await expectWithinViewport(page, headerNotice, "The run page's cancel notice");
  await expect(header.locator(".wf-detail-header__identity")).toContainText("Cancelled");
  // Another action (Explain) may keep the menu, but an ended run offers no Cancel.
  if (await more.count()) {
    await more.click();
    await expect(headerMenu.getByRole("menuitem", { name: "Cancel run", exact: true })).toHaveCount(0);
    await page.keyboard.press("Escape");
    await expect(headerMenu).toBeHidden();
  }
  await capture(page, info, "run-cancelled");

  // On a touch screen the same header actions grow to 44px.
  const devtools = await page.context().newCDPSession(page);
  await devtools.send("Emulation.setTouchEmulationEnabled", { enabled: true });
  await expect.poll(() => page.evaluate(() => matchMedia("(pointer: coarse)").matches)).toBe(true);
  for (const name of ["Playback", "Refresh execution", "Open definition", "More run actions"]) {
    // The size change is animated, so wait for it to settle.
    await expect.poll(async () => {
      const box = await header.getByRole("button", { name, exact: true }).boundingBox();
      return box ? Math.min(box.width, box.height) : 0;
    }, { message: `${name} is easy to tap` }).toBeGreaterThanOrEqual(44);
  }
  await capture(page, info, "run-touch-actions");
  await devtools.send("Emulation.setTouchEmulationEnabled", { enabled: false });
  await devtools.detach();
  // In the event filter, Search is as tall as the field beside it.
  const timelineTab = page.getByRole("tab", { name: "Timeline", exact: true });
  if (await timelineTab.count()) await timelineTab.click();
  await page.getByRole("group", { name: "Timeline view", exact: true }).getByRole("button", { name: "Events", exact: true }).click();
  await page.getByRole("region", { name: "Run timeline", exact: true }).getByRole("button", { name: "Filter events", exact: true }).click();
  const eventFilter = page.getByRole("dialog", { name: "Filter events", exact: true });
  const submitSearch = eventFilter.getByRole("button", { name: "Search", exact: true });
  await expect(submitSearch).toBeInViewport({ ratio: 1 });
  const searchField = eventFilter.getByRole("searchbox", { name: "Search recorded events", exact: true }).locator("..");
  const heights = [(await submitSearch.boundingBox())!.height, (await searchField.boundingBox())!.height];
  expect(Math.abs(heights[0] - heights[1]), `Search and its field are equally tall: ${heights.join(" and ")}`).toBeLessThanOrEqual(1);
  await capture(page, info, "run-event-filter");
  await page.keyboard.press("Escape");

  // From Runs: the row's ⋯ menu, scoped to this journey's workflow.
  const definitionId = (await api<WorkflowInstanceDetails>(runPath(rowRun))).instance.definitionId;
  await page.goto(`/workflows/instances?definitionId=${encodeURIComponent(definitionId)}`);
  const rows = page.getByRole("row", { name: /^Inspect workflow run / });
  const row = (id: string) => page.getByRole("row", { name: new RegExp(`^Inspect workflow run ${id} · `) });
  await expect(rows).toHaveCount(3);
  await expect(row(headerRun)).toHaveAccessibleName(/ · Cancelled · /);
  const rowActions = page.getByRole("button", { name: `Actions for workflow run ${rowRun}`, exact: true });
  await rowActions.click();
  const rowMenu = page.getByRole("menu", { name: `Actions for workflow run ${rowRun}`, exact: true });
  const rowCancel = rowMenu.getByRole("menuitem", { name: "Cancel run", exact: true });
  await expect(rowCancel).toHaveAttribute("data-destructive", "true");
  await capture(page, info, "run-cancel-row-menu");
  await rowCancel.click();
  await confirm(rowRun);
  const rowNotice = page.getByRole("status").filter({ hasText: `Workflow run ${rowRun} was cancelled.` });
  await expect(rowNotice).toBeVisible();
  await expectWithinViewport(page, rowNotice, "The Runs list's cancel notice");
  await expect(row(rowRun)).toHaveAccessibleName(/ · Cancelled · /);
  await expect(row(keptRun)).toHaveAccessibleName(/ · Running · /);

  // Status › Cancelled lists exactly the two cancelled runs.
  await page.getByRole("button", { name: /^More filters/ }).click();
  await page.getByRole("combobox", { name: "Workflow run status", exact: true }).selectOption("Cancelled");
  await page.getByRole("button", { name: "Apply filters", exact: true }).click();
  await expect(page).toHaveURL(/[?&]status=Cancelled(&|$)/);
  await expect(rows).toHaveCount(2);
  await expect(row(headerRun)).toBeVisible();
  await expect(row(rowRun)).toBeVisible();
  await expect(row(keptRun)).toHaveCount(0);
  await capture(page, info, "runs-cancelled-filter");

  // #6745: another operator cancels the run while this page's header menu is open with Cancel focused. The live poll
  // removes Cancel; focus moves to Explain, so the open menu still answers the keyboard.
  const polledRun = await start();
  await expect.poll(() => readStatus(polledRun), { timeout: 30_000 }).toBe("Running");
  await page.goto(`/workflows/instances/${encodeURIComponent(polledRun)}`);
  await expect(header.locator(".wf-detail-header__identity")).toContainText("Running");
  await more.click();
  const polledCancel = headerMenu.getByRole("menuitem", { name: "Cancel run", exact: true });
  await expect(headerMenu.getByRole("menuitem").first()).toBeFocused();
  // The stock Workbench offers Explain, which keeps the menu mounted once Cancel goes away.
  await expect(headerMenu.getByRole("menuitem", { name: "Explain", exact: true }), "Explain keeps the menu open").toBeVisible();
  await page.keyboard.press("End");
  await expect(polledCancel).toBeFocused();
  await capture(page, info, "run-menu-cancel-focused");
  const elsewhere = await page.request.post(`${backend}${runPath(polledRun)}/cancel`, { timeout: 15_000 });
  expect(elsewhere.status(), `Cancel ${polledRun} through the API`).toBe(200);
  await expect(header.locator(".wf-detail-header__identity")).toContainText("Cancelled", { timeout: 30_000 });
  await expect(polledCancel).toHaveCount(0);
  await expect(headerMenu).toBeVisible();
  await expect(headerMenu.getByRole("menuitem", { name: "Explain", exact: true })).toBeFocused();
  await capture(page, info, "run-menu-focus-after-cancel-elsewhere");
  await page.keyboard.press("Escape");
  await expect(headerMenu).toBeHidden();
  await expect(more).toBeFocused();

  await runHealthCounts(page, info, capture, registerCleanup);

  const settled = Object.fromEntries(await Promise.all(runs.map(async id =>
    [id, (await api<WorkflowInstanceDetails>(runPath(id))).instance.status] as const)));
  expect(settled).toEqual({ [headerRun]: "Cancelled", [rowRun]: "Cancelled", [keptRun]: "Running", [polledRun]: "Cancelled" });
  const oraclePath = info.outputPath("run-cancellation.json");
  writeFileSync(oraclePath, JSON.stringify({ sourceSha: process.env.UX_SOURCE_SHA, definitionId, published,
    cancelledFromHeader: headerRun, cancelledFromRow: rowRun, keptWaiting: keptRun, cancelledElsewhere: polledRun, settled }, null, 2));
  await info.attach("run-cancellation.json", { path: oraclePath, contentType: "application/json" });
}

/** A notice naming a 64-character run id must wrap inside the viewport, not run off its right edge. */
async function expectWithinViewport(page: Page, locator: Locator, what: string) {
  const box = await locator.boundingBox();
  const width = page.viewportSize()?.width ?? 0;
  expect(box, `${what} has a layout box`).not.toBeNull();
  expect(box!.x + box!.width, `${what} ends inside the ${width}px viewport`).toBeLessThanOrEqual(width);
}

type HomeLayout = { source: string; revision?: string; schemaVersion: number; value: { widgets: { id: string }[] } };

/** The runs above also count on Home. On a tablet their exact counts open inside the widget, with the numbers in view. */
async function runHealthCounts(page: Page, info: TestInfo, capture: Capture, registerCleanup: (cleanup: () => Promise<void>) => void) {
  const original = page.viewportSize()!;
  const backend = await dashboardBackend(page.request);
  const read = page.waitForResponse(response => response.request().method() === "GET" && /\/_elsa\/studio\/home-layout$/.test(response.url()));
  await page.setViewportSize({ width: 768, height: 1024 });
  await page.goto("/dashboard");
  const response = await read;
  const scope = { "X-Elsa-Studio-Host-Id": response.request().headers()["x-elsa-studio-host-id"] ?? "default" };
  const layout = await response.json() as HomeLayout;
  registerCleanup(async () => {
    await backend.api("/_elsa/studio/home-layout", "DELETE", undefined, scope);
    if (layout.source === "user") await backend.api("/_elsa/studio/home-layout", "PUT",
      { schemaVersion: layout.schemaVersion, value: layout.value }, { ...scope, "If-None-Match": "*" });
  });
  const title = "Workflow run health";
  await page.getByRole("button", { name: "Edit home", exact: true }).click();
  await page.getByRole("button", { name: "Add widget", exact: true }).first().click();
  const picker = page.getByRole("dialog", { name: "Add widget", exact: true });
  await picker.getByRole("textbox", { name: "Search widgets", exact: true }).fill(title);
  const saved = page.waitForResponse(item => item.request().method() === "PUT" && /\/_elsa\/studio\/home-layout$/.test(item.url()));
  await picker.getByRole("button", { name: title, exact: true }).click();
  expect((await saved).ok()).toBe(true);
  await page.getByRole("button", { name: "Done", exact: true }).click();

  const widget = page.locator('[data-widget-id="workflows.run-health"]');
  const details = widget.getByText("View exact bucket counts", { exact: true });
  await expect(details).toBeVisible({ timeout: 30_000 });
  await details.click();
  const counts = widget.getByRole("region", { name: "Exact bucket counts", exact: true });
  await expect(counts).toBeVisible();
  expect(await widget.locator(".workflow-run-health").evaluate(element => element.scrollWidth - element.clientWidth)).toBeLessThanOrEqual(0);
  const [region, started] = [await counts.boundingBox(), await counts.getByRole("columnheader", { name: "Started", exact: true }).boundingBox()];
  expect(started!.x + started!.width, "The Started column is in view").toBeLessThanOrEqual(region!.x + region!.width);
  await details.evaluate(element => element.scrollIntoView({ block: "center" }));
  await capture(page, info, "home-run-counts-tablet");
  await page.setViewportSize(original);
  await details.evaluate(element => element.scrollIntoView({ block: "center" }));
  await capture(page, info, "home-run-counts");
}
