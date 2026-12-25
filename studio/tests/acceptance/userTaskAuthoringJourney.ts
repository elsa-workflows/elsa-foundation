import { expect, type Locator, type Page, type TestInfo } from "@playwright/test";
import { runStatus } from "./runStatus";
import { executeWorkflow } from "./executeWorkflow.mjs";

type Capture = (page: Page, info: TestInfo, name: string) => Promise<void>;
// Spec 1228 (S-8): the type list offers the dynamic kind as "JSON", stored under the Any alias.
const jsonAlias = "Any";

/**
 * An author adds a task and its result to a workflow, publishes it, answers the task and reads the workflow's output.
 * Designing the form is userTaskFormsJourney; the assignment and form pickers are userTaskGroupedInputsJourney.
 * The graph is wired at desktop size; the inspectors, the task and the run use the project's size.
 */
export async function userTaskAuthoringJourney(page: Page, info: TestInfo, capture: Capture, registerDefinition: (id: string) => void, registerCleanup: (cleanup: () => Promise<void>) => void) {
  const base = process.env.UX_BACKEND_URL;
  if (!base || process.env.UX_ACCEPTANCE_OWNED !== "1") throw new Error("Owned backend URL is required");
  const get = async (path: string) => { const response = await page.request.get(`${base}${path}`); expect(response.ok(), await response.text()).toBe(true); return response.json(); };
  const post = async (path: string, data: unknown) => { const response = await page.request.post(`${base}${path}`, { data }); expect(response.ok(), await response.text()).toBe(true); return response.json(); };
  const projectViewport = page.viewportSize()!;
  const editorViews = page.getByRole("tablist", { name: "Editor view tabs", exact: true });
  const inspectorSections = page.getByRole("tablist", { name: "Activity inspector sections", exact: true });
  const suffix = `${info.project.name}-${Date.now()}`;
  const formId = `approval-${suffix}`;
  const title = `Approval ${suffix}`;
  const who = await get("/runtime/user-task-identity");
  let runId: string | null = null;
  // A failure between starting the run and Approve would leave an open task in admin's inbox, and the next
  // project's inbox journey starts from "No tasks here". Close any task this run still holds open.
  registerCleanup(async () => {
    if (!runId) return;
    const listed = await page.request.get(`${base}/runtime/user-tasks?view=mine&limit=100`, { timeout: 5_000 });
    if (!listed.ok()) throw new Error(`Cleanup could not list user tasks: HTTP ${listed.status()}`);
    const open = ((await listed.json()).items as Array<{ id: string; workflowExecutionId: string; status: string; revision: number }>)
      .filter(item => item.workflowExecutionId === runId && (item.status === "Open" || item.status === "Claimed"));
    for (const task of open) {
      const closed = await page.request.post(`${base}/runtime/user-tasks/${encodeURIComponent(task.id)}/complete`, {
        timeout: 5_000,
        data: { revision: task.revision, requestId: `acceptance-cleanup-${task.id}`, action: "Reject", data: { Note: "Closed by acceptance cleanup" } }
      });
      if (!closed.ok()) throw new Error(`Cleanup could not close open user task ${task.id}: HTTP ${closed.status()}`);
    }
  });
  const save = async () => {
    const response = page.waitForResponse(item => item.request().method() === "PUT" && item.url().includes("/design/workflows/drafts/"));
    await page.getByRole("button", { name: "Save", exact: true }).click();
    expect((await response).ok()).toBe(true);
    // An in-flight autosave can answer the wait above. "Saved" appears only once the explicit save covers the
    // live draft, and nothing is pending, so a reload cannot drop the final layout or meet the unsaved-changes guard.
    const saveStatus = page.locator(".wf-editor-save-status");
    await expect(saveStatus).toHaveText(/Saved$/);
    await expect(saveStatus).not.toHaveAttribute("data-pending");
  };
  const selectVariable = async (select: Locator) => {
    await expect(select).toBeEnabled();
    await expect.poll(() => select.locator("option").evaluateAll(options => options.find(item => item.textContent?.startsWith("Review data"))?.getAttribute("value") ?? "")).not.toBe("");
    const choice = await select.locator("option").evaluateAll(options => options.find(item => item.textContent?.startsWith("Review data"))!.getAttribute("value")!);
    await select.selectOption(choice);
    await expect(select.locator("option:checked")).not.toContainText("incompatible");
  };
  const captureInspector = async (name: string, target: Locator) => {
    if (projectViewport.width < 800) await page.getByRole("button", { name: "Maximize inspector panel", exact: true }).click();
    await page.setViewportSize(projectViewport); await target.scrollIntoViewIfNeeded(); await capture(page, info, name);
    await page.setViewportSize({ width: 1600, height: 1100 });
    if (projectViewport.width < 800) await page.getByRole("button", { name: "Restore inspector panel", exact: true }).click();
  };
  const form = { id: formId, version: "1", name: title, provider: "elsa.basic-forms/1", fields: [{ key: "Note", label: "Note", kind: "text", required: true, readOnly: false }] };
  await post("/runtime/user-task-forms", form);

  await page.setViewportSize({ width: 1600, height: 1100 });
  await page.goto("/workflows/definitions");
  await page.getByRole("button", { name: "New workflow" }).first().click();
  const dialog = page.getByRole("dialog", { name: "New workflow", exact: true });
  await dialog.getByLabel("Display name").fill(title);
  const rootKind = dialog.getByRole("radio", { name: "Flowchart", exact: true });
  await expect(rootKind).toBeEnabled(); await rootKind.press("Space"); await expect(rootKind).toBeChecked();
  const created = page.waitForResponse(response => response.request().method() === "POST" && /\/design\/workflows\/definitions$/.test(response.url()));
  await dialog.getByRole("button", { name: "Create", exact: true }).click();
  const definitionId: string = (await (await created).json()).definition.id;
  registerDefinition(definitionId);
  const palette = page.getByRole("searchbox", { name: "Search activity palette" });
  await palette.fill("Create User Task"); await page.getByRole("treeitem", { name: /^Create User Task,/ }).click();
  const taskNode = page.locator(".react-flow__node").filter({ hasText: "Create User Task" });
  const taskNodeId = await taskNode.getAttribute("data-id");
  await page.getByRole("textbox", { name: "Title", exact: true }).fill(title);
  const assignTo = page.getByLabel("Assign to", { exact: true });
  await assignTo.selectOption(`person:${who.userId}`);
  await expect(assignTo).toHaveValue(`person:${who.userId}`);
  await captureInspector("task-assignment", assignTo);
  const formPicker = page.locator(".user-task-form-picker__disclosure > summary");
  await formPicker.press("Enter");
  await page.locator(".user-task-form-picker").getByRole("button", { name: `Select ${title} version 1`, exact: true }).click();
  await expect(formPicker).toHaveAttribute("aria-label", `Task form: ${title} · Version 1`);
  await captureInspector("task-authoring", page.getByLabel("Action 1", { exact: true }));

  await palette.fill("Set Output"); await page.getByRole("treeitem", { name: /^Set Output,/ }).click();
  const outputNode = page.locator(".react-flow__node").filter({ hasText: "Set Output" });
  const outputNodeId = await outputNode.getAttribute("data-id");
  await editorViews.getByRole("tab", { name: "Outputs", exact: true }).click();
  const outputSave = page.waitForResponse(response => response.request().method() === "PUT" && response.url().includes("/design/workflows/drafts/") && (response.request().postDataJSON().state?.outputs?.length ?? 0) > 0);
  await page.getByRole("button", { name: "Add output", exact: true }).click();
  const added = await outputSave; expect(added.status()).toBe(200);
  expect(added.request().postDataJSON().state.outputs[0]).not.toHaveProperty("isNullable");
  await page.getByLabel("Output name", { exact: true }).fill("ReviewData");
  // A remounted editor briefly uses the text fallback while its descriptor catalog loads.
  // This composed host provides the catalog; wait for its native picker before selecting JSON.
  await page.getByRole("combobox", { name: "Output type", exact: true }).selectOption(jsonAlias);
  await editorViews.getByRole("tab", { name: "Variables", exact: true }).click();
  await page.getByRole("button", { name: "Add variable", exact: true }).click();
  await page.getByLabel("Variable name", { exact: true }).fill("Review data");
  await page.getByRole("combobox", { name: "Variable type", exact: true }).selectOption(jsonAlias);
  await page.getByLabel("Variable storage driver", { exact: true }).selectOption("elsa.json");
  await page.getByLabel("Variable default value", { exact: true }).fill("{}");
  await expect(page.getByLabel("Variable type", { exact: true })).toHaveValue(jsonAlias);
  await expect(page.getByLabel("Variable storage driver", { exact: true })).toHaveValue("elsa.json");
  await editorViews.getByRole("tab", { name: "Outputs", exact: true }).click();
  await expect(page.getByLabel("Output type", { exact: true })).toHaveValue(jsonAlias);
  await page.setViewportSize(projectViewport);
  await capture(page, info, "json-output-definitions");
  await page.setViewportSize({ width: 1600, height: 1100 });
  await editorViews.getByRole("tab", { name: "Designer", exact: true }).click();
  await page.getByRole("combobox", { name: "Output Name", exact: true }).selectOption("ReviewData");
  const valueRow = page.locator(".wf-property-row").filter({ has: page.locator(".studio-field-label, .wf-property-row-header > span", { hasText: /^Value$/ }) });
  await valueRow.locator("button.wf-syntax-picker-trigger").click(); await page.getByRole("option", { name: /^Variable/ }).click();
  await selectVariable(page.getByRole("combobox", { name: "Variable reference", exact: true }));
  await captureInspector("output-picker", page.getByRole("combobox", { name: "Output Name", exact: true }));
  await taskNode.click(); await inspectorSections.getByRole("tab", { name: "Outputs", exact: true }).click();
  await selectVariable(page.locator('select[aria-label="Capture Data into a variable"]'));
  await inspectorSections.getByRole("tab", { name: "Inputs", exact: true }).click();
  await page.getByRole("button", { name: "Auto-layout", exact: true }).click(); await page.getByRole("button", { name: "Fit View", exact: true }).click();
  await taskNode.locator('.source[data-handleid="Approve"]').dragTo(page.locator(`.react-flow__node[data-id="${outputNodeId}"] .target`));
  await expect(page.locator(".react-flow__edge")).toHaveCount(1);
  // Lay out the completed graph, rather than saving the disconnected palette placement.
  await page.getByRole("button", { name: "Auto-layout", exact: true }).click();
  await save(); await page.reload();
  const savedTask = page.locator(`.react-flow__node[data-id="${taskNodeId}"]`);
  await savedTask.click(); await expect(page.locator(".user-task-form-picker__disclosure > summary")).toHaveAttribute("aria-label", `Task form: ${title} · Version 1`);
  const publication = page.waitForResponse(response => response.request().method() === "POST" && response.url().endsWith("/publish"));
  await page.getByRole("button", { name: "Review & publish", exact: true }).click();
  const review = page.getByRole("dialog", { name: "Publish workflow", exact: true });
  await expect(review.getByRole("button", { name: "Publish", exact: true })).toBeEnabled({ timeout: 60_000 });
  await review.getByRole("button", { name: "Publish", exact: true }).click();
  const published = await (await publication).json();
  await page.getByRole("dialog", { name: "Published", exact: true }).getByRole("button", { name: "Close", exact: true }).click();
  runId = (await executeWorkflow<{ workflowExecutionId: string }>((p, d) => page.request.post(`${base}${p}`, { data: d }), `/runtime/workflows/executables/${published.artifactId}/execute`, { sourceReferenceId: published.sourceReferenceId })).workflowExecutionId;
  let taskId = "";
  await expect.poll(async () => { taskId = (await get("/runtime/user-tasks?view=mine&limit=100")).items.find((item: { workflowExecutionId: string }) => item.workflowExecutionId === runId)?.id ?? ""; return taskId; }, { timeout: 30_000 }).not.toBe("");
  // Publishing a later form leaves this open task's original snapshot intact.
  await post("/runtime/user-task-forms", { ...form, version: "2", fields: [{ ...form.fields[0], key: "Changed", label: "Changed" }] });
  const frozen = await get(`/runtime/user-tasks/${taskId}`); expect(frozen.form.version).toBe("1"); expect(frozen.form.fields[0].key).toBe("Note");
  await page.setViewportSize(projectViewport); await page.goto(`/user-tasks/${taskId}`);
  await page.getByLabel(/^Note/).fill("Approved with case preserved"); await capture(page, info, "frozen-task-form");
  await page.getByRole("button", { name: "Approve", exact: true }).click();
  await expect.poll(() => runStatus(path => page.request.get(`${base}${path}`), runId!), { timeout: 30_000 }).toBe("Completed");
  await page.getByRole("button", { name: "Refresh task", exact: true }).click();
  await expect(page.getByRole("navigation", { name: "Breadcrumb", exact: true }).getByRole("button", { name: "User tasks", exact: true })).toBeEnabled();
  await page.goto(`/workflows/instances/${runId}`);
  if (page.viewportSize()!.width <= 600) await page.getByRole("tablist", { name: "Run workspace views", exact: true }).getByRole("tab", { name: "Diagram", exact: true }).click();
  await page.locator(`.react-flow__node[data-id="${taskNodeId}"]`).press("Enter");
  await page.getByRole("tab", { name: "Details", exact: true }).click();
  const maximize = page.getByRole("button", { name: "Maximize run details panel", exact: true });
  if (await maximize.isVisible()) await maximize.click();
  const result = page.getByRole("region", { name: "Workflow outputs", exact: true });
  await expect(result).toContainText("ReviewData"); await expect(result).toContainText("Approved with case preserved");
  await result.locator("summary").first().click();
  const resultValue = result.getByText("Approved with case preserved").last();
  expect((await resultValue.boundingBox())!.width).toBeGreaterThan(150);
  await result.scrollIntoViewIfNeeded(); await capture(page, info, "workflow-result");
}
