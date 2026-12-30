import { writeFileSync } from "node:fs";
import { expect, type Page, type TestInfo } from "@playwright/test";
import { studioBackendLink } from "./studioBackendLink";
import { executeWorkflow } from "./executeWorkflow.mjs";
import { runRow } from "./runRow";
import { closeSidePanels, editorViews, expectSaved, openInspector, reviewPublication } from "../workflowEditor";
import { declarationPanel, declarationRow, openDeclaration, typeField } from "../workflowData";

type Capture = (page: Page, info: TestInfo, name: string) => Promise<void>;
type Binding = { expressionType: string; value: unknown };
type Draft = { state: {
  rootActivity: { structure: { payload: { activities: { nodeId: string; inputs: { referenceKey: string; value: Binding }[] }[] } } };
  variables: { referenceKey: string; default?: Binding | null }[];
  inputs: { referenceKey: string; defaultValue?: unknown; defaultSyntax?: string | null }[];
} };

// #3190: an Object variable's default is JSON. Setup seeds the workflow over REST; the default is authored in Studio's
// Variables editor, survives reopening, is published through Studio, and the run hands the variable to a workflow output.
// An Object workflow input default uses the same JSON editor and reaches the run as an object as well. The JSON input of an
// activity saves its text as JSON too.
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
  async function headVersion(typeKey: string) {
    const catalog = await api<{ items: { definition: { activityTypeKey: string; headVersionId: string } }[] }>(
      `/design/activities/definitions?search=${encodeURIComponent(typeKey)}`);
    const version = catalog.items.find(item => item.definition.activityTypeKey === typeKey)?.definition.headVersionId;
    expect(version, typeKey).toBeTruthy();
    return version!;
  }

  const objectType = { alias: "Object", collectionKind: "Single" };
  // Object is an older name the server reads as Any, the JSON type (spec 1228 FR-017, FR-018).
  const jsonType = { alias: "Any", collectionKind: "Single" };
  const referenceJson = '{"kind":"reference"}';
  const variables = [
    { referenceKey: "payload", name: "Payload", type: objectType, storageDriverType: "elsa.json", default: null },
    // The JSON type already had the JSON editor; its row is the reference an Object row now matches.
    { referenceKey: "reference", name: "Reference", type: jsonType, storageDriverType: "elsa.json", default: { expressionType: "Object", value: referenceJson } }
  ];
  const setOutput = (nodeId: string, name: string, value: Binding) => ({
    nodeId, activityVersionId: "elsa.intrinsic.set-output@1", outputs: [],
    intrinsic: { kind: "SetOutput", valueType: objectType },
    inputs: [{ referenceKey: "name", value: { expressionType: "Literal", value: name } }, { referenceKey: "value", value }]
  });
  const observed = setOutput("observed", "Payload", { expressionType: "Variable", value: { referenceKey: "payload", declaringScopeId: "workflow" } });
  // A workflow's inputs are its request members, keyed by name; with no request value the input's default applies.
  const observedOrder = setOutput("observed-order", "Order", { expressionType: "WorkflowRequest", value: { memberKey: "Order", path: null } });
  const announced = { nodeId: "announced", activityVersionId: await headVersion("Elsa.PublishEvent"), outputs: [],
    inputs: [{ referenceKey: "EventName", value: { expressionType: "Literal", value: "order-placed" } }] };
  const state = {
    rootActivity: { nodeId: "root", activityVersionId: await headVersion("Elsa.Sequence"), inputs: [], outputs: [],
      structure: { kind: "elsa.sequence.structure", schemaVersion: "1.0.0", payload: { activities: [observed, observedOrder, announced], variables: [] } } },
    inputs: [{ referenceKey: "order", name: "Order", displayName: "Order", type: objectType, isRequired: false, isNullable: true }],
    variables,
    outputs: [
      { referenceKey: "payload-output", name: "Payload", type: objectType, isNullable: true },
      { referenceKey: "order-output", name: "Order", type: objectType, isNullable: true }
    ]
  };
  const created = await api<{ definition: { id: string }; draftId: string }>("/design/workflows/definitions/submit", "POST", {
    name: `Object variable default ${info.project.name} ${Date.now()}`, state
  });
  registerCleanup(async () => { await api(`/design/workflows/definitions/${created.definition.id}`, "DELETE"); });
  // The proof is written at cleanup, so a failed run still attaches what it reached.
  const proof: Record<string, unknown> = { sourceSha: process.env.UX_SOURCE_SHA, project: info.project.name, definitionId: created.definition.id, completed: false };
  registerCleanup(async () => {
    const path = info.outputPath("object-variable-default-proof.json");
    writeFileSync(path, JSON.stringify(proof, null, 2));
    await info.attach("object-variable-default-proof.json", { path, contentType: "application/json" });
  });
  const savedDraft = async () => (await api<Draft>(`/design/workflows/drafts/${created.draftId}`)).state;
  const savedDefault = async () => (await savedDraft()).variables.find(item => item.referenceKey === "payload")?.default ?? null;
  const savedInputDefault = async () => {
    const input = (await savedDraft()).inputs.find(item => item.referenceKey === "order");
    return { defaultValue: input?.defaultValue, defaultSyntax: input?.defaultSyntax };
  };

  const savedPayload = async () => (await savedDraft()).rootActivity.structure.payload.activities
    .find(item => item.nodeId === "announced")?.inputs.find(item => item.referenceKey === "Payload")?.value;

  const views = editorViews(page);
  const payloadPanel = declarationPanel(page, "Payload");
  const field = payloadPanel.getByRole("textbox", { name: "Default", exact: true });
  const referenceField = declarationPanel(page, "Reference").getByRole("textbox", { name: "Default", exact: true });
  async function openVariables() {
    await page.goto(studioBackendLink(page, `/workflows/definitions?definition=${created.definition.id}`));
    await expect(page.locator('.wf-sequence-step[data-id="observed"]').first()).toBeAttached();
    await views.getByRole("tab", { name: "Variables", exact: true }).click();
    await expect(declarationRow(page, "Payload")).toContainText("JSON");
    await expect(declarationRow(page, "Reference")).toContainText("JSON");
  }

  await openVariables();
  // The JSON editor is a multi-line text area, the same one the JSON row has; Object used to get a single-line input.
  await openDeclaration(page, "Reference");
  expect(await referenceField.evaluate(element => element.tagName)).toBe("TEXTAREA");
  await expect(referenceField).toHaveValue(referenceJson);
  await openDeclaration(page, "Payload");
  expect(await field.evaluate(element => element.tagName)).toBe("TEXTAREA");
  // Keyboard order runs from the type straight into the default.
  await typeField(payloadPanel).focus();
  await page.keyboard.press("Tab");
  await expect(field).toBeFocused();
  await field.fill('{"customer":{"id":42');
  const invalid = payloadPanel.getByRole("alert").filter({ hasText: "Enter a valid JSON value." });
  await expect(invalid).toBeVisible();
  await expect(field).toHaveAttribute("aria-invalid", "true");
  await expect(field).toHaveAccessibleDescription(/Enter a valid JSON value\./);
  await capture(page, info, "object-default-invalid");

  const json = '{\n  "customer": { "id": 42, "name": "Ada" },\n  "tags": ["new", "priority"]\n}';
  const expected = { customer: { id: 42, name: "Ada" }, tags: ["new", "priority"] };
  await field.fill(json);
  await expect(invalid).toHaveCount(0);
  await expect(field).not.toHaveAttribute("aria-invalid", "true");
  await expect(field).toBeFocused();
  // Studio saves the JSON text under the Object syntax, which publication compiles to structured data.
  await expect.poll(savedDefault, { timeout: 30_000 }).toEqual({ expressionType: "Object", value: json });
  proof.savedDefault = await savedDefault();
  await expectSaved(page);
  await capture(page, info, "object-default-json");

  await openVariables();
  await openDeclaration(page, "Payload");
  await expect(field).toHaveValue(json);
  await expect(invalid).toHaveCount(0);
  await capture(page, info, "object-default-reopened");

  await views.getByRole("tab", { name: "Inputs", exact: true }).click();
  const order = await openDeclaration(page, "Order");
  await order.getByRole("checkbox", { name: "Has a default", exact: true }).check();
  const inputField = order.getByRole("textbox", { name: "Default", exact: true });
  expect(await inputField.evaluate(element => element.tagName)).toBe("TEXTAREA");
  await expect(inputField).toHaveValue("{}");
  const orderJson = '{ "id": "A-17", "lines": [{ "sku": "X", "qty": 2 }] }';
  const expectedOrder = { id: "A-17", lines: [{ sku: "X", qty: 2 }] };
  await inputField.fill(orderJson);
  await expect(inputField).not.toHaveAttribute("aria-invalid", "true");
  // A workflow input default is stored as the parsed value.
  await expect.poll(savedInputDefault, { timeout: 30_000 }).toEqual({ defaultValue: expectedOrder, defaultSyntax: "Literal" });
  proof.savedInputDefault = await savedInputDefault();
  await expectSaved(page);
  await capture(page, info, "object-input-default");

  await views.getByRole("tab", { name: "Designer", exact: true }).click();
  await page.locator('.wf-sequence-step[data-id="announced"]').first().click();
  await openInspector(page);
  const eventPayload = page.getByRole("textbox", { name: "Payload JSON value", exact: true });
  await expect(eventPayload).toHaveValue("");
  // An empty expression that is switched back to Literal leaves the input without a value.
  const payloadSyntax = page.getByRole("button", { name: /^Payload expression syntax:/ });
  await payloadSyntax.click();
  await page.getByRole("option", { name: "JavaScript", exact: true }).click();
  await expect.poll(async () => (await savedPayload())?.expressionType, { timeout: 30_000 }).toBe("JavaScript");
  await payloadSyntax.click();
  await page.getByRole("option", { name: "Literal", exact: true }).click();
  await expect.poll(savedPayload, { timeout: 30_000 }).toBeUndefined();
  await eventPayload.fill('{"id":');
  await expect(page.getByText(/^Enter a valid JSON value\./)).toBeVisible();
  await eventPayload.fill(json);
  // An activity input that takes JSON stores what the author types as JSON, not as a text that looks like it.
  await expect.poll(savedPayload, { timeout: 30_000 }).toEqual({ expressionType: "Object", value: json });
  await capture(page, info, "object-activity-input");
  await closeSidePanels(page);
  await reviewPublication(page);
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
  proof.publication = publication;
  const run = await executeWorkflow<{ workflowExecutionId: string }>((p, d) => page.request.fetch(base + p, { method: "POST", data: d, timeout: 15_000 }), `/runtime/workflows/executables/${publication.artifactId}/execute`,
    { inputs: {}, sourceReferenceId: publication.sourceReferenceId });
  const instance = `/runtime/workflows/instances/${run.workflowExecutionId}`;
  proof.workflowExecutionId = run.workflowExecutionId;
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
  proof.payloadOutput = output;
  const orderOutput = completed.outputs.Order;
  proof.orderOutput = orderOutput;
  expect(orderOutput, "The finished run's Order output").toBeTruthy();
  expect(orderOutput.isRedacted).toBe(false);
  expect(orderOutput.value).toEqual(expectedOrder);

  const id = run.workflowExecutionId;
  await page.goto(studioBackendLink(page, `/workflows/instances?workflowExecutionId=${encodeURIComponent(id)}`));
  const row = runRow(page, id);
  await expect(row).toHaveCount(1);
  await row.getByRole("link").click();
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
  // Studio shows a structured value as JSON.stringify(value, null, 2) and a string as its own text. The authored text
  // kept "customer" on one line, so matching the re-indented text exactly shows the run held the object.
  const disclosure = payload.locator("details");
  await expect(disclosure).toHaveCount(1);
  await disclosure.locator("summary").click();
  await expect(disclosure.locator("pre")).toBeVisible();
  expect(await disclosure.locator("pre").evaluate(element => element.textContent)).toBe(JSON.stringify(expected, null, 2));
  await payload.scrollIntoViewIfNeeded();
  await capture(page, info, "object-default-run");
  if (maximizedByJourney) {
    await page.getByRole("button", { name: "Restore run details panel", exact: true }).click();
    await expect(maximize).toBeVisible();
  }

  proof.completed = true;
}
