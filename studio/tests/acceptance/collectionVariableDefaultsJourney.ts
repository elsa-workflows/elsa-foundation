import { expect, type Page, type TestInfo } from "@playwright/test";
import { executeWorkflow } from "./executeWorkflow.mjs";
import { studioBackendLink } from "./studioBackendLink";

type Capture = (page: Page, info: TestInfo, name: string) => Promise<void>;
type Variable = {
  referenceKey: string; name: string; type: { alias: string; collectionKind: string };
  storageDriverType: null; default: { expressionType: string; value: string } | null;
};
type State = { rootActivity: Record<string, unknown>; variables: Variable[]; inputs: unknown[]; outputs: unknown[] };

export async function collectionVariableDefaultsJourney(page: Page, info: TestInfo, capture: Capture) {
  const base = process.env.ELSA_WORKBENCH_URL;
  if (!base || process.env.UX_ACCEPTANCE_OWNED !== "1") throw new Error("Owned Workbench is required");
  async function api<T>(path: string, method = "GET", data?: unknown): Promise<T> {
    const response = await page.request.fetch(`${base}${path}`, { method, data });
    expect(response.ok(), `${method} ${path}: ${response.status()} ${await response.text()}`).toBe(true);
    return response.status() === 204 ? undefined as T : await response.json() as T;
  }
  const sequenceType = "Elsa.Sequence";
  const catalog = await api<{ items: { definition: { activityTypeKey: string; headVersionId: string } }[] }>(`/design/activities/definitions?search=${encodeURIComponent(sequenceType)}`);
  const sequence = catalog.items.find(item => item.definition.activityTypeKey === sequenceType)!.definition.headVersionId;
  const variable = (key: string, name: string, alias: string, kind: string, value: string | null): Variable => ({
    referenceKey: key, name, type: { alias, collectionKind: kind }, storageDriverType: null,
    default: value === null ? null : { expressionType: "Literal", value }
  });
  const readOutput = (key: string, name: string, alias: string, kind: string) => ({
    nodeId: `read-${key}`, activityVersionId: "elsa.intrinsic.set-output@1", outputs: [],
    intrinsic: { kind: "SetOutput", valueType: { alias, collectionKind: kind } },
    inputs: [
      { referenceKey: "name", value: { expressionType: "Literal", value: name } },
      { referenceKey: "value", value: { expressionType: "Variable", value: { referenceKey: key, declaringScopeId: "workflow" } } }
    ]
  });
  const exactJson = '{"Id":9007199254740993,"amount":1234567890.123456789012345}';
  const state: State = {
    inputs: [],
    outputs: [
      { referenceKey: "strings-output", name: "Strings", type: { alias: "String", collectionKind: "List" }, isNullable: false },
      { referenceKey: "numbers-output", name: "Numbers", type: { alias: "Int32", collectionKind: "Array" }, isNullable: false }
    ],
    variables: [
      variable("strings", "Items", "String", "List", null),
      variable("numbers", "Counts", "Int32", "Array", "[1,2]"),
      variable("tags", "Tags", "String", "HashSet", '["one","two"]'),
      variable("flags", "Flags", "Boolean", "List", '["true",false]'),
      variable("dates", "Dates", "DateOnly", "Array", '["2026-99-99","2026-02-30","2025-02-29"]'),
      variable("json", "JSON", "Any", "Array", `[${exactJson}]`),
      variable("legacy", "Legacy", "String", "Array", "a, b")
    ],
    rootActivity: { nodeId: "root", activityVersionId: sequence, inputs: [], outputs: [], structure: {
      kind: "elsa.sequence.structure", schemaVersion: "1.0.0",
      payload: { activities: [readOutput("strings", "Strings", "String", "List"), readOutput("numbers", "Numbers", "Int32", "Array")], variables: [] }
    } }
  };
  // Invalid legacy defaults can be opened and fixed in an ordinary draft without publishing them.
  const { definition, draft } = await api<{ definition: { id: string }; draft: { id: string } }>("/design/workflows/definitions", "POST", {
    name: `Collection defaults ${info.project.name} ${Date.now()}`, initialState: state, layout: [], activityPresentation: []
  });
  const draftPath = `/design/workflows/drafts/${draft.id}`;
  const editorPath = `/workflows/definitions?definition=${definition.id}`;
  const row = (name: string) => page.locator(".wf-properties-table tbody tr").filter({ has: page.locator(`input[aria-label='Variable name'][value='${name}']`) });
  async function showVariables() {
    for (const name of ["Collapse activities panel", "Collapse inspector panel"]) {
      const collapse = page.getByRole("button", { name, exact: true });
      if (info.project.name.startsWith("narrow") && await collapse.isVisible()) await collapse.click();
    }
    await page.getByRole("tablist", { name: "Editor view tabs", exact: true }).getByRole("tab", { name: "Variables", exact: true }).click();
    await expect(row("Items")).toBeVisible();
  }
  try {
    await page.goto(studioBackendLink(page, editorPath));
    await showVariables();
    const actions = page.getByRole("button", { name: "More workflow actions", exact: true });
    await actions.click();
    const autosave = page.getByRole("menuitemcheckbox", { name: /Autosave/ });
    if (await autosave.getAttribute("aria-checked") === "true") await autosave.click();
    await page.keyboard.press("Escape");

    await expect(row("Items").getByText("No items yet.", { exact: true })).toBeVisible();
    const addItem = row("Items").getByRole("button", { name: "Add Variable default value item", exact: true });
    const addBounds = await addItem.boundingBox();
    const pane = await page.locator(".wf-properties-view").boundingBox();
    expect(addBounds).not.toBeNull();
    expect(pane).not.toBeNull();
    expect(addBounds!.x + addBounds!.width).toBeLessThanOrEqual(pane!.x + pane!.width);
    await capture(page, info, "collection-empty");
    const legacy = row("Legacy");
    await legacy.scrollIntoViewIfNeeded();
    await expect(legacy.getByRole("textbox", { name: "Variable default value", exact: true })).toHaveValue("a, b");
    await expect(legacy.getByRole("alert")).toContainText("JSON array");
    await capture(page, info, "collection-invalid");
    await legacy.getByRole("textbox", { name: "Variable default value", exact: true }).fill('["kept,as one item"]');

    const flags = row("Flags");
    const rawFlag = flags.getByRole("textbox", { name: "Variable default value item 1", exact: true });
    await rawFlag.scrollIntoViewIfNeeded();
    await expect(rawFlag).toHaveValue('"true"');
    await expect(rawFlag).toHaveAttribute("aria-invalid", "true");
    await expect(flags.getByRole("alert")).toContainText('JSON boolean (true or false). Stored JSON: "true"');
    await expect(flags.getByRole("checkbox", { name: "Variable default value item 1", exact: true })).toHaveCount(0);
    await capture(page, info, "collection-invalid-items");
    await rawFlag.fill("true");
    await expect(rawFlag).toBeFocused();
    await expect(flags.getByRole("alert")).toHaveCount(0);
    await rawFlag.press("Tab");
    await expect(flags.getByRole("checkbox", { name: "Variable default value item 1", exact: true })).toBeChecked();

    const dates = row("Dates");
    for (const [index, value] of ["2026-99-99", "2026-02-30", "2025-02-29"].entries()) {
      const rawDate = dates.getByRole("textbox", { name: `Variable default value item ${index + 1}`, exact: true });
      await expect(rawDate).toHaveValue(JSON.stringify(value));
      await expect(rawDate).toHaveAttribute("aria-invalid", "true");
      const description = await rawDate.getAttribute("aria-describedby");
      expect(description).toBeTruthy();
      await expect(dates.locator(`[id="${description}"]`)).toContainText(`Stored JSON: ${JSON.stringify(value)}`);
    }
    await expect(dates.getByRole("alert")).toHaveCount(3);
    await dates.getByRole("group", { name: "Variable default value", exact: true }).scrollIntoViewIfNeeded();
    await capture(page, info, "collection-invalid-dates");
    for (let index = 1; index <= 3; index += 1) {
      const rawDate = dates.getByRole("textbox", { name: `Variable default value item ${index}`, exact: true });
      await rawDate.fill('"2024-02-29"');
      await expect(rawDate).toBeFocused();
      await expect(rawDate).toHaveValue('"2024-02-29"');
      await rawDate.press("Tab");
      const nativeDate = dates.getByLabel(`Variable default value item ${index}`, { exact: true });
      await expect(nativeDate).toHaveAttribute("type", "date");
      await expect(nativeDate).toHaveValue("2024-02-29");
      if (info.project.name.startsWith("narrow"))
        await expect.poll(() => nativeDate.evaluate(input => {
          const item = input.closest("li")!;
          return item.getBoundingClientRect().width - input.getBoundingClientRect().width;
        })).toBeLessThanOrEqual(2);
    }
    await expect(dates.getByRole("alert")).toHaveCount(0);
    await capture(page, info, "collection-dates-recovered");

    const strings = row("Items");
    const add = strings.getByRole("button", { name: "Add Variable default value item", exact: true });
    await add.press("Enter");
    await expect(strings.getByRole("textbox", { name: "Variable default value item 1", exact: true })).toBeFocused();
    await strings.getByRole("textbox", { name: "Variable default value item 1", exact: true }).fill("first,second");
    await add.click();
    await strings.getByRole("textbox", { name: "Variable default value item 2", exact: true }).fill('quoted "value"');
    await add.click();
    await strings.getByRole("button", { name: "Remove Variable default value item 3", exact: true }).press("Enter");
    await expect(strings.getByRole("textbox", { name: "Variable default value item 2", exact: true })).toBeFocused();
    const number = row("Counts").getByRole("spinbutton", { name: "Variable default value item 2", exact: true });
    await number.fill("");
    await expect(number).toBeFocused();
    await expect(number).toHaveAttribute("aria-invalid", "true");
    await expect(row("Counts").getByRole("alert")).toContainText('Stored JSON: ""');
    await capture(page, info, "collection-incomplete-number");
    await number.fill("3");
    await expect(number).toBeFocused();
    await expect(row("Counts").getByRole("alert")).toHaveCount(0);
    await flags.getByRole("checkbox", { name: "Variable default value item 2", exact: true }).check();
    const tags = row("Tags");
    await expect(tags.getByRole("combobox", { name: "Variable collection kind" })).toHaveValue("HashSet");
    await tags.getByRole("textbox", { name: "Variable default value item 2", exact: true }).fill("three");
    await strings.scrollIntoViewIfNeeded();
    await capture(page, info, "collection-populated");
    const json = row("JSON");
    await json.scrollIntoViewIfNeeded();
    const jsonItem = json.getByRole("textbox", { name: "Variable default value item 1", exact: true });
    await expect(jsonItem).toHaveValue(exactJson);
    await jsonItem.fill("1,2");
    await expect(jsonItem).toHaveAttribute("aria-invalid", "true");
    await jsonItem.fill(exactJson);
    await expect(jsonItem).not.toHaveAttribute("aria-invalid", "true");
    await expect.poll(() => jsonItem.evaluate(input => {
      const field = input.closest("fieldset")!;
      const label = field.querySelector("legend label")!;
      return Math.ceil(label.getBoundingClientRect().bottom - input.getBoundingClientRect().top
        - Number.parseFloat(getComputedStyle(input).paddingTop));
    })).toBeLessThanOrEqual(1);
    await expect.poll(() => jsonItem.evaluate(input => input.scrollHeight - input.clientHeight)).toBeLessThanOrEqual(1);
    await capture(page, info, "collection-json");

    await page.getByRole("button", { name: "Save", exact: true }).click();
    await expect.poll(async () => (await api<{ state: State }>(draftPath)).state.variables.find(item => item.referenceKey === "strings")!.default?.value).toBe(JSON.stringify(["first,second", 'quoted "value"']));
    const saved = await api<{ state: State }>(draftPath);
    expect(saved.state.variables.find(item => item.referenceKey === "numbers")!.default).toEqual({ expressionType: "Literal", value: "[1,3]" });
    expect(saved.state.variables.find(item => item.referenceKey === "tags")).toMatchObject({
      type: { alias: "String", collectionKind: "HashSet" },
      default: { expressionType: "Literal", value: '["one","three"]' }
    });
    expect(saved.state.variables.find(item => item.referenceKey === "flags")!.default).toEqual({ expressionType: "Literal", value: "[true,true]" });
    expect(saved.state.variables.find(item => item.referenceKey === "dates")!.default).toEqual({ expressionType: "Literal", value: '["2024-02-29","2024-02-29","2024-02-29"]' });
    expect(saved.state.variables.find(item => item.referenceKey === "json")!.default?.value).toBe(`[${exactJson}]`);
    await page.reload();
    await showVariables();
    await expect(row("Items").getByRole("textbox", { name: "Variable default value item 1", exact: true })).toHaveValue("first,second");
    await expect(row("Legacy").getByRole("textbox", { name: "Variable default value item 1", exact: true })).toHaveValue("kept,as one item");
    await expect(tags.getByRole("textbox", { name: "Variable default value item 2", exact: true })).toHaveValue("three");
    await expect(row("Dates").getByLabel("Variable default value item 1", { exact: true })).toHaveAttribute("type", "date");
    await expect(row("Dates").getByLabel("Variable default value item 1", { exact: true })).toHaveValue("2024-02-29");
    await row("Items").scrollIntoViewIfNeeded();
    await capture(page, info, "collection-reopened");

    const version = await api<{ id: string }>(`${draftPath}/promote`, "POST", { operationKey: crypto.randomUUID() });
    const published = await api<{ artifactId: string; sourceReferenceId: string }>(`/publishing/workflows/${version.id}/publish`, "POST", {});
    const run = await executeWorkflow<{ workflowExecutionId: string }>(
      (path, data) => page.request.fetch(`${base}${path}`, { method: "POST", data }),
      `/runtime/workflows/executables/${published.artifactId}/execute`,
      { sourceReferenceId: published.sourceReferenceId });
    type Instance = {
      instance: { status: string; workflowExecutionId: string; artifactId: string; definitionVersionId: string; sourceReferenceId: string };
      incidents: unknown[];
      outputs: Record<string, { value: unknown; isRedacted: boolean }>;
    };
    const instancePath = `/runtime/workflows/instances/${run.workflowExecutionId}`;
    await expect.poll(async () => {
      // An accepted Actor execution can precede its first committed turn.
      const response = await page.request.get(`${base}${instancePath}`);
      if (response.status() === 404) return "NotRecordedYet";
      expect(response.status(), `GET ${instancePath}`).toBe(200);
      return (await response.json() as Instance).instance.status;
    }, { timeout: 30_000 }).toBe("Completed");
    const completed = await api<Instance>(instancePath);
    expect(completed.instance).toMatchObject({
      workflowExecutionId: run.workflowExecutionId,
      artifactId: published.artifactId,
      definitionVersionId: version.id,
      sourceReferenceId: published.sourceReferenceId
    });
    expect(completed.incidents).toHaveLength(0);
    expect(completed.outputs.Strings).toMatchObject({ isRedacted: false, value: ["first,second", 'quoted "value"'] });
    expect(completed.outputs.Numbers).toMatchObject({ isRedacted: false, value: [1, 3] });
    await info.attach("collection-runtime.json", { body: JSON.stringify(completed, null, 2), contentType: "application/json" });
    // A promoted version URL still opens a working draft. Inspect the captured Test Run after an edit.
    await page.getByRole("button", { name: "Test Run", exact: true }).click();
    const updateTest = page.getByRole("button", { name: "Update test", exact: true });
    if (await updateTest.isVisible()) await updateTest.click();
    await page.getByRole("button", { name: "Start Test Run", exact: true }).click();
    const runtime = page.getByRole("region", { name: "Test run summary", exact: true });
    await expect(runtime.getByText("Workflow execution completed.", { exact: true })).toBeVisible();
    const executionControls = page.getByRole("group", { name: "Execution controls", exact: true });
    await executionControls.getByRole("button", { name: "Return to editing", exact: true }).click();
    await showVariables();
    const firstItem = row("Items").getByRole("textbox", { name: "Variable default value item 1", exact: true });
    await firstItem.fill("new draft value");
    const expandInspector = page.getByRole("button", { name: "Expand inspector panel", exact: true });
    if (await expandInspector.isVisible()) await expandInspector.click();
    await page.getByRole("tab", { name: "Runtime", exact: true }).click();
    await page.getByRole("button", { name: "Inspect captured snapshot", exact: true }).click();
    await expect(executionControls).toContainText("Captured snapshot · read only");
    const startNotice = page.locator(".studio-toast").filter({ hasText: "Test run started" });
    if (await startNotice.isVisible()) await startNotice.getByRole("button", { name: "Dismiss notification", exact: true }).click();
    await expect(executionControls.getByRole("button", { name: "Return to editing", exact: true })).toBeVisible();
    await executionControls.scrollIntoViewIfNeeded();
    await capture(page, info, "collection-snapshot-mode");
    await showVariables();
    await expect(firstItem).toHaveValue("first,second");
    await expect(firstItem).toBeDisabled();
    await expect(row("Dates").getByLabel("Variable default value item 1", { exact: true })).toBeDisabled();
    await capture(page, info, "collection-read-only");
    if (await expandInspector.isVisible()) await expandInspector.click();
    await executionControls.getByRole("button", { name: "Return to editing", exact: true }).click();
    await showVariables();
    await expect(firstItem).toHaveValue("new draft value");
    await expect(firstItem).toBeEnabled();
  } finally {
    await api(`/design/workflows/definitions/${definition.id}`, "DELETE");
  }
}
