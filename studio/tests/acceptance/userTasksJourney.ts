import { confirmNewResource } from "../newResourceDialog";
import { expect, type APIRequestContext, type Page, type TestInfo } from "@playwright/test";
import { studioBackendLink } from "./studioBackendLink";
import { runStatus } from "./runStatus";
import { executeWorkflow } from "./executeWorkflow.mjs";

type Capture = (page: Page, info: TestInfo, name: string) => Promise<void>;

// Only called by the owned-host suite. Seed via real authoring/publication/runtime APIs;
// the task is never inserted directly into a store and no response is intercepted.
export async function userTasksJourney(page: Page, info: TestInfo, capture: Capture) {
  const base = process.env.UX_BACKEND_URL;
  if (!base || process.env.UX_ACCEPTANCE_OWNED !== "1") throw new Error("Owned backend URL is required");
  const request: APIRequestContext = page.request;
  async function get(path: string) {
    const response = await request.get(`${base}${path}`); expect(response.ok()).toBe(true); return response.json();
  }
  async function post(path: string, data: unknown) {
    const response = await request.post(`${base}${path}`, { data }); expect(response.ok(), await response.text()).toBe(true); return response.json();
  }
  // #4198: names arrive with the tasks, so showing who holds the work never reads the manager-only assignment-target directory.
  const directoryReads: string[] = [];
  const watchDirectory = (sent: { url(): string }) => { if (new URL(sent.url()).pathname.endsWith("/runtime/user-task-targets")) directoryReads.push(sent.url()); };
  page.on("request", watchDirectory);
  const signedInBackend = new URL(page.url()).searchParams.get("backend");
  const operate = page.locator(".sidebar").getByRole("navigation", { name: "Operate", exact: true });
  const operateToggle = operate.getByRole("button", { name: "Operate", exact: true });
  if (await operateToggle.getAttribute("aria-expanded") === "false") await operateToggle.click();
  await operate.getByRole("link", { name: "User tasks", exact: true }).click();
  await expect(page).toHaveURL(/\/user-tasks(?:\?|$)/);
  expect(new URL(page.url()).searchParams.get("backend")).toBe(signedInBackend);
  await expect(page.getByRole("heading", { name: "No tasks here", exact: true })).toBeVisible();
  await expect(page.getByRole("region", { name: "User tasks management", exact: true }).getByRole("complementary")).toHaveCount(0);
  await capture(page, info, "tasks-empty");
  const who = await get("/runtime/user-task-identity");
  const suffix = `${info.project.name}-${Date.now()}`;
  const title = `Review purchase ${suffix}`;
  const form = { id: `purchase-${suffix}`, version: "1", name: "Purchase response", provider: "elsa.basic-forms/1", fields: [
    { key: "Note", label: "Note", kind: "multiline", required: true, readOnly: false }
  ] };
  await post("/runtime/user-task-forms", form);
  const key = "Elsa.Activities.Primitives.Activities.CreateUserTask";
  const catalog = await get(`/design/activities/definitions?search=${encodeURIComponent(key)}`);
  const activity = catalog.items.find((item: { definition: { activityTypeKey: string } }) => item.definition.activityTypeKey === key);
  expect(activity).toBeTruthy();
  const values = { Title: title, AssigneeId: who.userId, Actions: ["Approve", "Reject"], FormId: form.id, FormVersion: "1" };
  const definition = await post("/design/workflows/definitions/submit", { name: `Task UX ${suffix}`, state: { variables: [], inputs: [], outputs: [], rootActivity: {
    nodeId: "review", activityVersionId: activity.definition.headVersionId, inputs: Object.entries(values).map(([referenceKey, value]) => ({ referenceKey, value: { expressionType: "Literal", value } })), outputs: []
  } } });
  try {
    const published = await post(`/publishing/workflows/${definition.version.id}/publish`, {});
    const run = await executeWorkflow<{ workflowExecutionId: string }>((p, d) => page.request.post(`${base}${p}`, { data: d }), `/runtime/workflows/executables/${published.artifactId}/execute`, { sourceReferenceId: published.sourceReferenceId });
    let id = "";
    await expect.poll(async () => {
      const tasks = await get("/runtime/user-tasks?view=mine&limit=100");
      id = tasks.items.find((item: { workflowExecutionId: string; id: string }) => item.workflowExecutionId === run.workflowExecutionId)?.id ?? "";
      return id;
    }, { timeout: 30_000 }).not.toBe("");
    const named = await get(`/runtime/user-tasks/${id}`);
    expect(named.assigneeId).toBe(who.userId); expect(typeof named.assigneeName).toBe("string"); expect(named.assigneeName).not.toBe("");
    await page.getByRole("button", { name: "Refresh tasks", exact: true }).click();
    const row = page.getByRole("link", { name: title, exact: true });
    await expect(row).toBeVisible();
    // #4068: the assignee reads as a person, and no column is clipped or hidden off the side at 360 px.
    const taskRow = page.getByRole("row").filter({ has: row });
    await expect(taskRow.getByRole("cell").last()).toHaveText("You");
    const fitsWidth = (region: string) => page.getByRole("region", { name: region, exact: true }).evaluate(element => element.scrollWidth <= element.clientWidth);
    expect(await fitsWidth("Task inbox")).toBe(true);
    await capture(page, info, "tasks-list");
    await page.getByRole("searchbox", { name: "Search tasks", exact: true }).fill("Review purchase");
    // #4068: the search shell draws the only focus ring; the inner input adds none.
    await expect(page.getByRole("searchbox", { name: "Search tasks", exact: true })).toHaveCSS("outline-style", "none");
    await expect(page.getByRole("searchbox", { name: "Search tasks", exact: true })).toHaveCSS("box-shadow", "none");
    await expect(row).toBeVisible();
    await row.press("Enter");
    await expect(page).toHaveURL(new RegExp(`/user-tasks/${id}(?:\\?|$)`));
    await expect(page.getByRole("searchbox", { name: "Search tasks", exact: true })).toHaveCount(0);
    await expect(page.getByRole("region", { name: "Task inbox", exact: true })).toHaveCount(0);
    const detail = page.getByRole("region", { name: title, exact: true });
    const taskHeading = detail.getByRole("heading", { name: title, exact: true });
    const note = detail.getByRole("textbox", { name: /^Note/ });
    await note.fill("Reviewed purchase request");
    expect(new URL(page.url()).searchParams.get("backend")).toBe(signedInBackend);
    const retainedNote = await note.elementHandle();
    await page.getByRole("button", { name: "New tab", exact: true }).click();
    const accessRefresh = page.waitForResponse(response => new URL(response.url()).pathname.endsWith("/runtime/user-task-identity"));
    await page.getByRole("tablist", { name: "Open screens", exact: true }).getByRole("tab", { name: new RegExp(title) }).click();
    await (await accessRefresh).finished();
    await page.evaluate(() => new Promise<void>(resolve => requestAnimationFrame(() => requestAnimationFrame(() => resolve()))));
    expect(await retainedNote!.evaluate(element => element.isConnected)).toBe(true);
    await expect(note).toHaveValue("Reviewed purchase request");
    await capture(page, info, "task-tab-return");
    await page.getByRole("navigation", { name: "Breadcrumb", exact: true }).getByRole("button", { name: "User tasks", exact: true }).click();
    await page.getByRole("dialog", { name: "Discard task response?", exact: true }).getByRole("button", { name: "Keep editing", exact: true }).click();
    await expect(note).toHaveValue("Reviewed purchase request");
    await taskHeading.scrollIntoViewIfNeeded(); await capture(page, info, "task-detail");
    await detail.getByRole("button", { name: "Approve", exact: true }).scrollIntoViewIfNeeded(); await capture(page, info, "task-actions");
    await detail.getByRole("button", { name: "Approve", exact: true }).press("Enter");
    await expect.poll(async () => (await get(`/runtime/user-tasks/${id}`)).status, { timeout: 30_000 }).toBe("Completed");
    await expect.poll(() => runStatus(path => request.get(`${base}${path}`), run.workflowExecutionId), { timeout: 30_000 }).toBe("Completed");
    const completed = await get(`/runtime/user-tasks/${id}`);
    expect(completed.history.filter((entry: { operation: string }) => entry.operation === "accepted")).toHaveLength(1);
    expect(completed.history.filter((entry: { operation: string }) => entry.operation === "completed")).toHaveLength(1);
    expect(completed.decision.response.data).toEqual({ Note: "Reviewed purchase request" });
    expect(completed.history.find((entry: { operation: string }) => entry.operation === "completed").actorName).toBe(named.assigneeName);
    await detail.getByRole("button", { name: "Refresh task", exact: true }).click();
    await expect(detail.getByText("Completed", { exact: true })).toBeVisible();
    await detail.getByText("History", { exact: true }).click();
    const history = page.getByRole("dialog", { name: "Task history", exact: true });
    const lastHistoryEntry = history.getByRole("listitem").last();
    // #4068: history names the person, never the raw user ID.
    await expect(lastHistoryEntry).toContainText("completed · Approve · You");
    await expect(history).not.toContainText(who.userId);
    await lastHistoryEntry.scrollIntoViewIfNeeded(); await capture(page, info, "task-history");
    await history.getByRole("button", { name: "Close", exact: true }).click();
    page.off("request", watchDirectory);
    expect(directoryReads).toEqual([]);
    // #4068: a completed response reads as a record, with no required marker, resize handle or empty action row.
    const record = detail.getByRole("textbox", { name: "Note", exact: true });
    await expect(record).toBeDisabled(); await expect(record).toHaveCSS("resize", "none");
    expect(await record.evaluate(element => { const frame = element.closest(".studio-form-control"); const style = frame ? getComputedStyle(frame) : null; return { border: style?.borderTopWidth, opacity: style?.opacity }; })).toEqual({ border: "0px", opacity: "1" });
    await expect(detail.locator(".user-task-actions")).toHaveCount(0);
    await taskHeading.scrollIntoViewIfNeeded(); await capture(page, info, "completed");
    await expect(page.getByRole("navigation", { name: "Breadcrumb", exact: true }).getByRole("button", { name: "User tasks", exact: true })).toBeEnabled();
    await page.getByRole("navigation", { name: "Breadcrumb", exact: true }).getByRole("button", { name: "User tasks", exact: true }).click();
    await expect(page.getByRole("region", { name: title, exact: true })).toHaveCount(0);
    await expect(page.getByRole("searchbox", { name: "Search tasks", exact: true })).toHaveValue("Review purchase");
    await expect(row).toHaveCount(0);
    await expect(page.getByRole("heading", { name: "No matching tasks", exact: true })).toBeVisible();
    await expect(page.getByRole("button", { name: "Clear search", exact: true })).toHaveCount(1);
    expect(new URL(page.url()).searchParams.get("backend")).toBe(signedInBackend);
    await capture(page, info, "tasks-return");
    await page.goto(studioBackendLink(page, `/user-tasks/absent-${suffix}`));
    await expect(page.getByRole("heading", { name: "Task not found", exact: true })).toBeVisible();
    await expect(page.getByRole("searchbox", { name: "Search tasks", exact: true })).toHaveCount(0);
    // The missing task preserves the collection return path in the active shell.
    await expect(page.getByRole("navigation", { name: "Breadcrumb", exact: true }).getByRole("button", { name: "User tasks", exact: true })).toHaveCount(1);
    await capture(page, info, "task-not-found");
    await page.getByRole("navigation", { name: "Breadcrumb", exact: true }).getByRole("button", { name: "User tasks", exact: true }).last().click();
    await expect(page.getByRole("searchbox", { name: "Search tasks", exact: true })).toBeVisible();
    await page.goto(studioBackendLink(page, "/user-tasks/forms"));
    const formTable = page.getByRole("table", { name: "Task forms", exact: true });
    const publishedForm = formTable.getByRole("row", { name: `Open reusable task form ${form.name}`, exact: true });
    await expect(publishedForm.getByText(form.id, { exact: true })).toBeVisible();
    await expect(publishedForm.getByText("Published · v1", { exact: true })).toBeVisible();
    await capture(page, info, "task-forms");
    await publishedForm.press("Enter");
    await page.getByRole("tab", { name: "Versions", exact: true }).click();
    await expect(page.getByRole("heading", { name: "Published version 1", exact: true })).toBeVisible();
    const fields = page.getByLabel("Published form versions preview", { exact: true });
    await expect(fields.getByRole("term").filter({ hasText: /^Note$/ })).toBeVisible();
    await capture(page, info, "task-form-versions");
    await page.goto(studioBackendLink(page, "/user-tasks/forms"));
    await page.getByRole("button", { name: "New form", exact: true }).first().press("Enter");
    await confirmNewResource(page, "form", "New form");
    const properties = page.getByRole("button", { name: "Expand properties panel", exact: true });
    if (await properties.isVisible()) await properties.click();
    await expect(page.getByLabel("Form ID", { exact: true })).toBeVisible();
    await capture(page, info, "task-form-editor");
    await page.getByRole("button", { name: "Publish", exact: true }).scrollIntoViewIfNeeded();
    await capture(page, info, "task-form-actions");
  } finally {
    // This definition belongs to this test's disposable host; keep the reference
    // collection empty for the next project without affecting any developer store.
    const deleted = await request.delete(`${base}/design/workflows/definitions/${definition.definition.id}`);
    expect(deleted.ok()).toBe(true);
  }
}
