import { expect, type Page, type TestInfo } from "@playwright/test";
import { executeWorkflow } from "./executeWorkflow.mjs";
import { runStatus } from "./runStatus";

type Capture = (page: Page, info: TestInfo, name: string) => Promise<void>;
type Node = { nodeId: string; structure?: { payload: { mode?: string; cases: { match: string; caseId: string; activity?: Node; condition: unknown }[]; default?: Node } } };
type Draft = { state: { rootActivity: { structure: { payload: { activities: Node[] } } } } };
type Published = { artifactId: string; sourceReferenceId: string; definitionVersionId: string };

/** Actual shared editor, persisted draft, publication and runtime; no intercepted requests or Code view. */
export async function switchMatchAnyJourney(page: Page, info: TestInfo, capture: Capture, cleanup: (action: () => Promise<void>) => void) {
  const base = process.env.ELSA_WORKBENCH_URL!;
  async function api<T>(path: string, method = "GET", data?: unknown): Promise<T> {
    const response = await page.request.fetch(`${base}${path}`, { method, data, timeout: 30_000 });
    const text = await response.text();
    expect(response.ok(), `${method} ${path}: ${response.status()} ${text}`).toBe(true);
    return text ? JSON.parse(text) as T : undefined as T;
  }
  await api("/_elsa/identity/login", "POST", { username: "admin", password: "Password123!" });
  async function version(key: string) {
    const result = await api<{ items: { definition: { activityTypeKey: string; headVersionId: string } }[] }>(`/design/activities/definitions?search=${encodeURIComponent(key)}`);
    const item = result.items.find(item => item.definition.activityTypeKey === key);
    expect(item, key).toBeTruthy();
    return item!.definition.headVersionId;
  }
  const sequence = await version("Elsa.Sequence");
  const switchVersion = await version("Elsa.Switch");
  const line = await version("Elsa.WriteLine");
  // NEXT LINE is a native blank/default mode, even though JavaScript trim() does not remove it.
  const submitted = await api<{ definition: { id: string }; draftId: string }>("/design/workflows/definitions/submit", "POST", {
    name: `Switch matches ${info.project.name} ${Date.now()}`,
    state: { inputs: [], outputs: [], variables: [], rootActivity: { nodeId: "root", activityVersionId: sequence, inputs: [], outputs: [],
      structure: { kind: "elsa.sequence.structure", schemaVersion: "1.0.0", payload: { activities: [
        { nodeId: "switch", activityVersionId: switchVersion, inputs: [], outputs: [], structure: { kind: "elsa.switch.structure", schemaVersion: "2.0.0", payload: { cases: [], mode: "\u0085" } } },
        { nodeId: "after", activityVersionId: line, inputs: [{ referenceKey: "text", value: { expressionType: "Literal", value: "after all matches" } }], outputs: [] }
      ] } } } }
  });
  cleanup(async () => { await api(`/design/workflows/definitions/${submitted.definition.id}`, "DELETE"); });
  const editorUrl = new URL(page.url());
  editorUrl.pathname = "/workflows/definitions";
  editorUrl.searchParams.set("definition", submitted.definition.id);
  const cases = () => page.getByRole("region", { name: "Cases", exact: true });
  async function canvas() {
    // At phone width an open inspector is a sheet over the canvas (#4779): it hides the steps and the editor view tabs.
    const back = page.getByRole("button", { name: "Back to canvas", exact: true });
    if (!await back.isVisible()) return;
    await back.click();
    // Back to canvas moves focus to the canvas selection in the next animation frame; a key pressed before it lands there.
    await page.evaluate(() => new Promise(resolve => requestAnimationFrame(() => resolve(null))));
  }
  async function selectOwner() {
    await canvas();
    await page.locator('.wf-sequence-step[data-id="switch"]').press("Enter");
    const inspector = page.getByRole("complementary", { name: "Inspector panel", exact: true });
    const expand = inspector.getByRole("button", { name: "Expand inspector panel", exact: true });
    if (await expand.isVisible()) await expand.press("Enter");
    await inspector.getByRole("tab", { name: "Inspector", exact: true }).press("Enter");
    // A captured Test Run opens Run data; configuration is the read-only authoring surface.
    const configuration = inspector.getByRole("tab", { name: "Configuration", exact: true });
    if (await configuration.count()) await configuration.press("Enter");
    await page.getByRole("tab", { name: "Slots", exact: true }).click();
    await expect(cases().getByRole("combobox", { name: "Match mode", exact: true })).toBeVisible();
  }
  async function returnToOwner() {
    await canvas();
    const designer = page.getByRole("tab", { name: "Designer", exact: true });
    if (await designer.isVisible() && await designer.getAttribute("aria-selected") !== "true") await designer.press("Enter");
    // A primitive is selected in the current canvas; a container creates a navigable scope crumb.
    const root = page.getByRole("button", { name: "Root", exact: true });
    if (await root.count()) await root.press("Enter");
    await selectOwner();
  }
  async function open() {
    await page.goto(editorUrl.toString());
    await selectOwner();
  }
  async function condition(index: number, value: boolean) {
    const row = cases().locator(".wf-slot-collection-item").nth(index);
    const syntax = row.getByRole("button", { name: /Condition expression syntax:/ });
    if (!(await syntax.getAttribute("aria-label"))?.includes("JavaScript")) {
      await syntax.click(); await page.getByRole("option", { name: /JavaScript/ }).click();
      await expect(row.locator(".cm-content").first()).toBeFocused();
    } else {
      const preview = row.getByRole("button", { name: "JavaScript expression. Activate to edit.", exact: true });
      if (await preview.isVisible()) await preview.click();
    }
    const editor = row.locator(".cm-content").first();
    await editor.fill(String(value)); await editor.press("Escape");
  }
  async function stored() {
    const draft = await api<Draft>(`/design/workflows/drafts/${submitted.draftId}`);
    return draft.state.rootActivity.structure.payload.activities[0];
  }
  async function save() {
    const persisted = page.waitForResponse(response => response.request().method() === "PUT"
      && new URL(response.url()).pathname === `/design/workflows/drafts/${submitted.draftId}`);
    await page.getByRole("button", { name: "Save", exact: true }).click();
    expect((await persisted).ok()).toBe(true);
    await expect(page.getByRole("button", { name: "Save", exact: true })).toBeEnabled();
    return stored();
  }
  async function configureBody(text: string) {
    await page.getByRole("complementary", { name: "Inspector panel", exact: true }).getByRole("tab", { name: "Inputs", exact: true }).click();
    const row = page.getByRole("group", { name: "Text property", exact: true });
    const editor = row.getByRole("textbox").first();
    await editor.fill(text); await editor.press("Tab");
  }
  async function publishAndRun(expected: string[], selected: string[], outcomesCapture?: string) {
    const response = page.waitForResponse(item => item.request().method() === "POST" && item.url().endsWith("/publish"));
    await page.getByRole("button", { name: "Review & publish", exact: true }).click();
    const review = page.getByRole("dialog", { name: "Publish workflow", exact: true });
    await expect(review.getByRole("button", { name: "Publish", exact: true })).toBeEnabled({ timeout: 60_000 });
    await review.getByRole("button", { name: "Publish", exact: true }).click();
    const published = await (await response).json() as Published;
    await page.getByRole("dialog", { name: "Published", exact: true }).getByRole("button", { name: "Close", exact: true }).click();
    const run = await executeWorkflow<{ workflowExecutionId: string }>(
      (path, data) => page.request.fetch(`${base}${path}`, { method: "POST", data, timeout: 30_000 }),
      `/runtime/workflows/executables/${published.artifactId}/execute`,
      { sourceReferenceId: published.sourceReferenceId });
    const instance = `/runtime/workflows/instances/${run.workflowExecutionId}`;
    await expect.poll(() => runStatus(path => page.request.fetch(`${base}${path}`, { timeout: 30_000 }), run.workflowExecutionId), { timeout: 30_000 }).toBe("Completed");
    const executions = await api<{ items: { execution: { activityExecutionId: string; authoredActivityId: string; status: string; startedAt: string; completedAt: string; outcomeNames: string[] } }[] }>(`${instance}/activity-executions`);
    await info.attach(`run-${expected.length}.json`, { body: JSON.stringify({ published, run, executions }, null, 2), contentType: "application/json" });
    expect(executions.items.map(item => item.execution.authoredActivityId).sort()).toEqual(["root", "switch", "after", ...expected].sort());
    expect(executions.items.every(item => item.execution.status === "Completed")).toBe(true);
    const owner = executions.items.find(item => item.execution.authoredActivityId === "switch")!.execution;
    const successor = executions.items.find(item => item.execution.authoredActivityId === "after")!.execution;
    expect(owner.outcomeNames).toEqual(selected);
    expect(Date.parse(successor.startedAt)).toBeGreaterThanOrEqual(Date.parse(owner.completedAt));
    for (const id of expected) expect(Date.parse(owner.completedAt)).toBeGreaterThanOrEqual(Date.parse(executions.items.find(item => item.execution.authoredActivityId === id)!.execution.completedAt));
    if (outcomesCapture) {
      await page.goto(`/workflows/instances/${run.workflowExecutionId}?selected=${encodeURIComponent(owner.activityExecutionId)}`);
      const details = page.getByRole("complementary", { name: "Run details panel", exact: true });
      await details.getByRole("tab", { name: "Activity", exact: true }).click();
      const outcomes = details.locator(".wf-activity-outcomes");
      await expect(outcomes).toHaveAttribute("data-state", "recorded", { timeout: 30_000 });
      await expect(outcomes.getByRole("listitem")).toHaveText(selected);
      await outcomes.scrollIntoViewIfNeeded();
      await capture(page, info, outcomesCapture);
    }
    // Publication reloads the source editor and clears its inspector selection. Reopen the actual persisted
    // draft before the next edit, instead of addressing controls on the previous selection.
    await open();
    return published;
  }
  await open();
  await capture(page, info, "reference");
  const mode = cases().getByRole("combobox", { name: "Match mode", exact: true });
  await expect(mode).toHaveValue("MatchFirst");
  await mode.selectOption("MatchAny");
  await expect(mode).toHaveValue("MatchAny");
  await page.getByRole("button", { name: "Undo", exact: true }).click();
  await selectOwner(); await expect(mode).toHaveValue("MatchFirst");
  await page.getByRole("button", { name: "Redo", exact: true }).click();
  await selectOwner(); await expect(mode).toHaveValue("MatchAny");
  await capture(page, info, "mode-history");
  for (const [index, label] of ["Approved", "Notify"].entries()) {
    await cases().getByRole("button", { name: "Add case", exact: true }).click();
    const name = cases().getByRole("textbox", { name: `Case ${index + 1} label`, exact: true });
    await name.fill(index ? "Approved" : label); await name.press("Enter");
    if (index) {
      const duplicate = cases().getByRole("alert");
      await expect(duplicate).toContainText("already used");
      await duplicate.scrollIntoViewIfNeeded();
      await capture(page, info, "invalid-label");
      await name.fill(label); await name.press("Enter");
      await expect(cases().getByRole("alert")).toHaveCount(0);
    }
    await condition(index, true);
    await cases().getByRole("button", { name: `Choose ${label} activity`, exact: true }).click();
    await page.getByRole("option", { name: "Write Line Primitives", exact: true }).click();
    await configureBody(label);
    await returnToOwner();
  }
  const authored = await save();
  expect(authored.structure!.payload.mode).toBe("MatchAny");
  const bodies = authored.structure!.payload.cases.map(item => item.activity!.nodeId);
  expect(new Set(bodies).size).toBe(2);
  await capture(page, info, "match-any-authored");
  await open();
  await expect(cases().getByRole("combobox", { name: "Match mode", exact: true })).toHaveValue("MatchAny");
  expect(await stored()).toEqual(authored);
  await capture(page, info, "match-any-reopened");
  await publishAndRun(bodies, ["Approved", "Notify"]);
  await cases().getByRole("combobox", { name: "Match mode", exact: true }).selectOption("MatchFirst");
  const first = await save();
  expect(first.structure!.payload.cases).toEqual(authored.structure!.payload.cases);
  await capture(page, info, "match-first");
  await publishAndRun([bodies[0]], ["Approved"]);
  await cases().getByRole("combobox", { name: "Match mode", exact: true }).selectOption("MatchAny");
  // An authored selected case with no body must appear in inspection without a child row.
  await cases().getByRole("button", { name: "Add case", exact: true }).click();
  const emptyLabel = cases().getByRole("textbox", { name: "Case 3 label", exact: true });
  await emptyLabel.fill("Empty"); await emptyLabel.press("Enter");
  await condition(2, true);
  const withEmpty = await save();
  expect(withEmpty.structure!.payload.cases[2]).toMatchObject({ match: "Empty" });
  expect(withEmpty.structure!.payload.cases[2].activity ?? null).toBeNull();
  await capture(page, info, "match-any-empty-authored");
  await publishAndRun(bodies, ["Approved", "Notify", "Empty"], "recorded-outcomes");
  await condition(0, false); await condition(1, false); await condition(2, false);
  await save();
  await capture(page, info, "no-match");
  await publishAndRun([], ["Default"]);
  await page.getByRole("button", { name: "Choose Default activity", exact: true }).click();
  await page.getByRole("option", { name: "Write Line Primitives", exact: true }).click();
  await configureBody("fallback");
  await returnToOwner();
  const fallback = (await save()).structure!.payload.default!.nodeId;
  await capture(page, info, "default");
  await publishAndRun([fallback], ["Default"]);
  // Read-only authoring is the captured Test Run snapshot, rather than the ordinary editable draft route.
  await page.getByRole("button", { name: "Test Run", exact: true }).click();
  await page.getByRole("button", { name: "Start Test Run", exact: true }).click();
  const inspector = page.getByRole("complementary", { name: "Inspector panel", exact: true });
  await inspector.getByRole("tab", { name: "Runtime", exact: true }).click();
  await page.getByRole("group", { name: "Execution controls", exact: true }).getByRole("button", { name: "Return to editing", exact: true }).click();
  await selectOwner();
  await cases().getByRole("combobox", { name: "Match mode", exact: true }).selectOption("MatchFirst");
  await save();
  await inspector.getByRole("tab", { name: "Runtime", exact: true }).click();
  await page.getByRole("group", { name: "Execution controls", exact: true }).getByRole("button", { name: "Inspect captured snapshot", exact: true }).click();
  // On narrow layouts the execution panel owns focus until the canvas is restored.
  await returnToOwner();
  await expect(cases().getByRole("combobox", { name: "Match mode", exact: true })).toBeDisabled();
  await expect(cases().getByRole("combobox", { name: "Match mode", exact: true })).toHaveValue("MatchAny");
  await expect(cases()).toContainText("All matching cases run");
  await expect(cases().getByRole("textbox", { name: "Case 1 label", exact: true })).toHaveAttribute("readonly", "");
  await capture(page, info, "read-only");
  await inspector.getByRole("tab", { name: "Runtime", exact: true }).click();
  await page.getByRole("group", { name: "Execution controls", exact: true }).getByRole("button", { name: "Return to editing", exact: true }).click();
  await returnToOwner();
  await expect(cases().getByRole("combobox", { name: "Match mode", exact: true })).toBeEnabled();
  await expect(cases().getByRole("combobox", { name: "Match mode", exact: true })).toHaveValue("MatchFirst");
  expect((await stored()).structure!.payload.mode).toBeUndefined();
}
