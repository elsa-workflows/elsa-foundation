import { writeFileSync } from "node:fs";
import { expect, type Page, type TestInfo } from "@playwright/test";
import { studioBackendLink } from "./studioBackendLink";

type Capture = (page: Page, info: TestInfo, name: string) => Promise<void>;
type Binding = { expressionType: string; value: unknown };
type Draft = { state: { variables: { referenceKey: string; default?: Binding | null }[] } };

// #3190: an Object variable's default is JSON. Setup seeds the workflow over REST; the default is authored in Studio's
// Variables editor, survives reopening, is published through Studio, and the run hands the variable to a workflow output.
export async function objectVariableDefaultJourney(page: Page, info: TestInfo, capture: Capture, registerCleanup: (cleanup: () => Promise<void>) => void) {
  const base = process.env.ELSA_WORKBENCH_URL;
  expect(base, "Owned Workbench URL").toBeTruthy();
  async function api<T>(path: string, method = "GET", data?: unknown): Promise<T> {
    const response = await page.request.fetch(base + path, { method, data, timeout: 15_000 });
    const text = await response.text();
    expect(response.ok(), `${method} ${path}: ${response.status()} ${text}`).toBe(true);
    return text ? JSON.parse(text) as T : undefined as T;
  }
  await api("/_elsa/identity/login", "POST", { username: "admin", password: "Password123!" });
  const sequenceKey = "Elsa.Activities.Sequence.Activities.Sequence";
  const sequences = await api<{ items: { definition: { activityTypeKey: string; headVersionId: string } }[] }>(
    `/design/activities/definitions?search=${encodeURIComponent(sequenceKey)}`);
  const sequenceVersion = sequences.items.find(item => item.definition.activityTypeKey === sequenceKey)?.definition.headVersionId;
  expect(sequenceVersion, sequenceKey).toBeTruthy();

  const objectType = { alias: "Object", collectionKind: "Single" };
  const variable = { referenceKey: "payload", name: "Payload", type: objectType, storageDriverType: "elsa.json", default: null };
  const observed = {
    nodeId: "observed", activityVersionId: "elsa.intrinsic.set-output@1", outputs: [],
    intrinsic: { kind: "SetOutput", valueType: objectType },
    inputs: [
      { referenceKey: "name", value: { expressionType: "Literal", value: "Payload" } },
      { referenceKey: "value", value: { expressionType: "Variable", value: { referenceKey: "payload", declaringScopeId: "workflow" } } }
    ]
  };
  const state = {
    rootActivity: { nodeId: "root", activityVersionId: sequenceVersion, inputs: [], outputs: [],
      structure: { kind: "elsa.sequence.structure", schemaVersion: "1.0.0", payload: { activities: [observed], variables: [] } } },
    inputs: [], variables: [variable],
    outputs: [{ referenceKey: "payload-output", name: "Payload", type: objectType, isNullable: true }]
  };
  const created = await api<{ definition: { id: string }; draftId: string }>("/design/workflows/definitions/submit", "POST", {
    name: `Object variable default ${info.project.name} ${Date.now()}`, state
  });
  registerCleanup(async () => { await api(`/design/workflows/definitions/${created.definition.id}`, "DELETE"); });
  const savedDefault = async () => (await api<Draft>(`/design/workflows/drafts/${created.draftId}`)).state.variables
    .find(item => item.referenceKey === "payload")?.default ?? null;

  const views = page.getByRole("tablist", { name: "Editor view tabs", exact: true });
  const field = page.getByRole("textbox", { name: "Variable default value", exact: true });
  async function openVariables() {
    await page.goto(studioBackendLink(page, `/workflows/definitions?definition=${created.definition.id}`));
    await expect(page.locator('.wf-sequence-step[data-id="observed"]').first()).toBeAttached();
    await views.getByRole("tab", { name: "Variables", exact: true }).click();
    await expect(page.getByRole("combobox", { name: "Variable type", exact: true })).toHaveValue("Object");
    await expect(field).toBeVisible();
  }

  await openVariables();
  // The JSON editor is a multi-line text area; the text box Object used to get was a single-line input.
  expect(await field.evaluate(element => element.tagName)).toBe("TEXTAREA");
  await field.focus();
  await field.fill('{"customer":{"id":42');
  const invalid = page.getByRole("alert").filter({ hasText: "Enter a valid JSON value." });
  await expect(invalid).toBeVisible();
  await expect(field).toHaveAttribute("aria-invalid", "true");
  await capture(page, info, "object-default-invalid");

  const json = '{\n  "customer": { "id": 42, "name": "Ada" },\n  "tags": ["new", "priority"]\n}';
  const expected = { customer: { id: 42, name: "Ada" }, tags: ["new", "priority"] };
  await field.fill(json);
  await expect(invalid).toHaveCount(0);
  await expect(field).not.toHaveAttribute("aria-invalid", "true");
  await expect(field).toBeFocused();
  // Studio saves the JSON text under the Object syntax, which publication compiles to structured data.
  await expect.poll(savedDefault, { timeout: 30_000 }).toEqual({ expressionType: "Object", value: json });
  await expect(page.getByText("Autosaving...", { exact: true })).toHaveCount(0, { timeout: 30_000 });
  await capture(page, info, "object-default-json");

  await openVariables();
  await expect(field).toHaveValue(json);
  await expect(invalid).toHaveCount(0);
  await capture(page, info, "object-default-reopened");

  await views.getByRole("tab", { name: "Designer", exact: true }).click();
  await page.getByRole("button", { name: "Review & publish", exact: true }).click();
  const dialog = page.getByRole("dialog", { name: "Publish workflow", exact: true });
  await expect(dialog.getByRole("button", { name: "Publish", exact: true })).toBeEnabled({ timeout: 60_000 });
  await dialog.getByRole("button", { name: "Publish", exact: true }).click();
  const published = page.getByRole("dialog", { name: "Published", exact: true });
  await expect(published).toBeVisible({ timeout: 60_000 });
  await published.getByRole("button", { name: "Close", exact: true }).click();

  const slots = await api<{ items: { slotName: string; activeActivationId: string }[] }>(`/runtime/workflows/activation-slots/${created.definition.id}`);
  const activation = slots.items.find(slot => slot.slotName === "default")?.activeActivationId;
  expect(activation, "The published default activation").toBeTruthy();
  const publication = await api<{ artifactId: string; sourceReferenceId: string }>(`/publishing/publications/${activation}`);
  const run = await api<{ workflowExecutionId: string }>(`/runtime/workflows/executables/${publication.artifactId}/execute`, "POST",
    { inputs: {}, sourceReferenceId: publication.sourceReferenceId });
  const instance = `/runtime/workflows/instances/${run.workflowExecutionId}`;
  // An accepted Execute is readable once its first turn commits; until then the instance reads 404.
  await expect.poll(async () => {
    const response = await page.request.fetch(base + instance);
    if (response.status() === 404) return "NotRecordedYet";
    expect(response.ok(), `GET ${instance}: ${response.status()}`).toBe(true);
    return (await response.json() as { instance: { status: string } }).instance.status;
  }, { timeout: 60_000 }).toBe("Completed");
  const completed = await api<{ outputs: Record<string, { value: unknown; isRedacted: boolean }> }>(instance);
  const output = completed.outputs.Payload;
  expect(output, "The finished run's Payload output").toBeTruthy();
  expect(output.isRedacted).toBe(false);
  // The variable started as the object itself, not as the JSON text.
  expect(typeof output.value).toBe("object");
  expect(output.value).toEqual(expected);

  const id = run.workflowExecutionId;
  await page.goto(studioBackendLink(page, `/workflows/instances?workflowExecutionId=${encodeURIComponent(id)}`));
  const runName = new RegExp(`^Inspect workflow run ${id.replace(/[.*+?^${}()|[\]\\]/g, "\\$&")} · `);
  const row = page.getByRole("row", { name: runName });
  await expect(row).toHaveCount(1);
  await row.getByRole("button", { name: runName }).click();
  await expect.poll(() => new URL(page.url()).pathname).toBe(`/workflows/instances/${encodeURIComponent(id)}`);
  if (page.viewportSize()!.width < 600) {
    const diagram = page.getByRole("tablist", { name: "Run workspace views", exact: true }).getByRole("tab", { name: "Diagram", exact: true });
    await diagram.click();
    await expect(diagram).toHaveAttribute("aria-selected", "true");
  }
  const runCanvas = page.getByRole("region", { name: "Workflow run canvas", exact: true });
  await expect(runCanvas).toBeVisible();
  await runCanvas.locator('.wf-sequence-step[data-id="observed"]').first().press("Enter");
  await page.getByRole("tab", { name: "Details", exact: true }).click();
  const maximize = page.getByRole("button", { name: "Maximize run details panel", exact: true });
  const maximizedByJourney = await maximize.isVisible();
  if (maximizedByJourney) await maximize.click();
  const outputs = page.getByRole("region", { name: "Workflow outputs", exact: true });
  const payload = outputs.getByRole("listitem").filter({ has: page.getByText("Payload", { exact: true }) });
  await expect(payload).toHaveCount(1);
  // A structured value is pretty-printed behind a disclosure; text would have been shown verbatim on one line.
  const disclosure = payload.locator("details");
  await expect(disclosure).toHaveCount(1);
  await disclosure.locator("summary").click();
  await expect(disclosure.locator("pre")).toHaveText(JSON.stringify(expected, null, 2));
  await payload.scrollIntoViewIfNeeded();
  await capture(page, info, "object-default-run");
  if (maximizedByJourney) {
    await page.getByRole("button", { name: "Restore run details panel", exact: true }).click();
    await expect(maximize).toBeVisible();
  }

  const proof = info.outputPath("object-variable-default-proof.json");
  writeFileSync(proof, JSON.stringify({
    sourceSha: process.env.UX_SOURCE_SHA, project: info.project.name, definitionId: created.definition.id,
    savedDefault: await savedDefault(), publication, workflowExecutionId: id, payloadOutput: output
  }, null, 2));
  await info.attach("object-variable-default-proof.json", { path: proof, contentType: "application/json" });
}
