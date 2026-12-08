import * as keyboardUi from "./dashboardKeyboard";
import { expect, type APIRequestContext, type Page, type Request, type TestInfo } from "@playwright/test";
import { writeFileSync } from "node:fs";
import { runStatus } from "./runStatus";
import { executeWorkflow } from "./executeWorkflow.mjs";

const pendingDashboardCleanup = new WeakMap<Page, () => Promise<void>>();

/** Teardown runs in afterEach's own budget even if an interaction used its test timeout. */
export function registerDashboardCleanup(page: Page, cleanup: () => Promise<void>) {
  pendingDashboardCleanup.set(page, cleanup);
}
export async function cleanupDashboardJourney(page: Page) {
  const cleanup = pendingDashboardCleanup.get(page);
  if (cleanup) { await cleanup(); pendingDashboardCleanup.delete(page); }
}

export type Capture = (page: Page, info: TestInfo, name: string) => Promise<void>;
export type Resource = { id: string; revision: string; name: string; description: string; definition?: unknown; definitionState: string; ownerId: string; capabilities: { canRead: boolean; canEdit: boolean; canShare: boolean; canDelete: boolean }; tiles: { id: string; questionId?: string; size: string; referenceState: string }[] };
export type Result = { outcome: string; coverage: { status: string }; rows: { values: Record<string, { value: string | null }>; drill?: unknown }[] };

/** Every call reaches the owned source-built backend, using its normal password/token protocol. */
export async function dashboardBackend(request: APIRequestContext) {
  const base = process.env.UX_BACKEND_URL;
  if (!base || process.env.UX_ACCEPTANCE_OWNED !== "1") throw new Error("Owned backend URL is required");
  const login = await request.post(`${base}/_elsa/identity/login`, { data: { username: "admin", password: "Password123!" } });
  expect(login.ok()).toBe(true);
  const exchanged = await request.get(`${base}/_elsa/identity/token`); expect(exchanged.ok()).toBe(true);
  const { accessToken } = await exchanged.json() as { accessToken: string };
  expect(typeof accessToken).toBe("string");
  const headers = { Authorization: `Bearer ${accessToken}` };
  return {
    base,
    async response(path: string, method = "GET", data?: unknown, extra?: Record<string, string>) {
      return request.fetch(`${base}${path}`, { method, data, headers: { ...headers, ...extra } });
    },
    async api<T>(path: string, method = "GET", data?: unknown, extra?: Record<string, string>): Promise<T> {
      const response = await request.fetch(`${base}${path}`, { method, data, headers: { ...headers, ...extra } });
      expect(response.ok(), `${method} ${path}: ${response.status()} ${await response.text()}`).toBe(true);
      return response.status() === 204 ? undefined as T : await response.json() as T;
    }
  };
}

export type Backend = Awaited<ReturnType<typeof dashboardBackend>>;
export const tag = (revision: string) => ({ "If-Match": `"${revision}"` });

/** Native JSON writes optional nulls and UTC offsets; these preserve declarative meaning. */
export function canonicalDashboardDefinition(value: unknown): unknown {
  const optional = (item: unknown): unknown => Array.isArray(item) ? item.map(optional) : item && typeof item === "object"
    ? Object.fromEntries(Object.entries(item).filter(([, member]) => member != null).map(([key, member]) => [key, optional(member)])) : item;
  const result = optional(value) as { query?: { time?: Record<string, unknown>; comparison?: Record<string, unknown> } };
  for (const period of [result.query?.time, result.query?.comparison])
    for (const key of ["from", "to"])
      if (typeof period?.[key] === "string") period[key] = period[key].replace(/\+00:00$/, "Z").replace(/\.([0-9]*?)0+Z$/, (_match, digits: string) => digits ? `.${digits}Z` : "Z");
  return result;
}

/** No direct store writes or intercepted query responses: publish and execute three actual runs. */
export async function seedDashboardRuns(backend: Backend, suffix: string) {
  const key = "Elsa.Activities.Primitives.Activities.WriteLine";
  const catalog = await backend.api<{ items: { definition: { activityTypeKey: string; headVersionId: string } }[] }>(`/design/activities/definitions?search=${encodeURIComponent(key)}`);
  const activity = catalog.items.find(item => item.definition.activityTypeKey === key); expect(activity).toBeTruthy();
  const submitted = await backend.api<{ definition: { id: string }; version: { id: string } }>("/design/workflows/definitions/submit", "POST", {
    name: `Dashboard native oracle ${suffix}`, state: { variables: [], inputs: [], outputs: [], rootActivity: {
      nodeId: "native-oracle", activityVersionId: activity!.definition.headVersionId,
      inputs: [{ referenceKey: "text", value: { expressionType: "Literal", value: "Owned Dashboard qualification run" } }], outputs: []
    } }
  });
  try {
    const published = await backend.api<{ artifactId: string; sourceReferenceId: string }>(`/publishing/workflows/${submitted.version.id}/publish`, "POST", {});
    const ids: string[] = [];
    const observedInstances: { workflowExecutionId: string; status: string }[] = [];
    for (let index = 0; index < 3; index++) {
      const run = await executeWorkflow<{ workflowExecutionId: string }>((p, d) => backend.response(p, "POST", d), `/runtime/workflows/executables/${published.artifactId}/execute`, { sourceReferenceId: published.sourceReferenceId });
      ids.push(run.workflowExecutionId);
      await expect.poll(() => runStatus(path => backend.response(path), run.workflowExecutionId), { timeout: 30_000 }).toBe("Completed");
      observedInstances.push({ workflowExecutionId: run.workflowExecutionId, status: (await backend.api<{ instance: { status: string } }>(`/runtime/workflows/instances/${run.workflowExecutionId}`)).instance.status });
    }
    return { definitionId: submitted.definition.id, executionIds: ids, observedInstances, published };
  } catch (error) {
    await backend.api(`/design/workflows/definitions/${submitted.definition.id}`, "DELETE"); throw error;
  }
}

/** Counts only actual native browser requests that would submit a generic Weaver turn. */
export function observeNativeWeaverBoundary(page: Page) {
  const attempts: string[] = [];
  const collect = (request: Request) => {
    if (request.method() === "POST" && /\/_elsa\/weaver\/sessions\/[^/]+\/messages(?:\?|$)/.test(request.url())) attempts.push(request.url());
  };
  page.on("request", collect);
  return {
    async verify(info: TestInfo, prefix = "native") {
      expect(attempts, "Native editing/save/refresh/drill must submit no generic Weaver message").toEqual([]);
      await attachDashboardJson(info, `${prefix}-weaver-boundary.json`, { genericWeaverMessagePosts: attempts.length, provider: "disabled in private owned host", physicalAdapterCalls: "not measured by browser instrumentation" });
    },
    dispose: () => page.off("request", collect)
  };
}

export async function attachDashboardJson(info: TestInfo, name: string, value: unknown) {
  const path = info.outputPath(name); writeFileSync(path, JSON.stringify(value, null, 2));
  await info.attach(name, { path, contentType: "application/json" });
}

export async function signInDashboardReader(page: Page, info: TestInfo) {
  await page.addInitScript(mode => { localStorage.setItem("elsa-studio-theme-mode", mode); localStorage.setItem("elsa-studio-workspace-style", "linen"); }, info.project.use.colorScheme ?? "light");
  await page.goto("/questions");
  const form = page.locator('form[action="/_elsa/identity/login"]');
  await form.getByLabel(/username/i).fill("dashboard-reader");
  await form.getByLabel(/password/i).fill("Password123!");
  await keyboardUi.click(form.getByRole("button", { name: /sign in/i }));
  await expect(page.getByRole("heading", { name: "Questions", level: 2, exact: true })).toBeVisible({ timeout: 60_000 });
}

/** Close the Properties side panel when open: on narrow screens it covers the whole workspace. */
async function closeQuestionProperties(page: Page) {
  const toggle = page.getByRole("button", { name: "Properties", exact: true });
  if (await toggle.getAttribute("aria-expanded") === "true") await toggle.click();
}

/** Select a question workspace view tab (Build or Preview) unless it is already selected. */
export async function questionTab(page: Page, name: "Build" | "Preview") {
  await closeQuestionProperties(page);
  const tab = page.getByRole("tablist", { name: "Question workspace views", exact: true }).getByRole("tab", { name, exact: true });
  if (await tab.getAttribute("aria-selected") !== "true") await tab.click();
  await expect(tab).toHaveAttribute("aria-selected", "true");
}

/** Show the Build view, which holds the dataset, query controls and Validate question. */
export async function questionBuild(page: Page) { await questionTab(page, "Build"); }

/** Open the Properties side panel when it is closed and return it (Name, Description, Result presentation). */
export async function questionProperties(page: Page) {
  const toggle = page.getByRole("button", { name: "Properties", exact: true });
  if (await toggle.getAttribute("aria-expanded") !== "true") await toggle.click();
  const panel = page.getByRole("complementary", { name: "Question properties", exact: true });
  await expect(panel).toBeVisible();
  return panel;
}

/** Click the header Preview button of the question workspace; it runs the question and shows the Preview view. */
export async function previewQuestion(page: Page) {
  await closeQuestionProperties(page);
  await page.locator(".named-question-workspace").getByRole("button", { name: "Preview", exact: true }).click();
}

/** Open the More question actions menu and choose one of its items. */
export async function questionAction(page: Page, name: string) {
  await page.getByRole("button", { name: "More question actions", exact: true }).click();
  await page.getByRole("menuitem", { name, exact: true }).click();
}

/** Reach a query section: Properties for visualization paths, otherwise the Build view and its section navigation. */
export async function openQuerySection(page: Page, path: string) {
  if (path === "visualization" || path.startsWith("visualization.")) {
    const panel = await questionProperties(page);
    return panel.locator(`[data-query-path="${path}"]`).first();
  }
  await questionBuild(page);
  const section = page.locator(`[data-query-path="${path}"]`).first();
  const id = await section.getAttribute("id");
  if (id) {
    const navLink = page.locator(`.named-query-section-nav a[aria-controls="${id}"]`).first();
    if (await navLink.count()) {
      if (await navLink.getAttribute("aria-current") !== "page") await navLink.click();
      return section;
    }
  }
  const trigger = section.locator("button[aria-expanded]").first();
  if (await trigger.count() && await trigger.getAttribute("aria-expanded") !== "true") await trigger.click();
  return section;
}
