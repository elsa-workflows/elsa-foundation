import { expect, type Page, type TestInfo } from "@playwright/test";
import { attachActivityDataJson } from "./activityDataJourneySupport";
import { executeWorkflow } from "./executeWorkflow.mjs";
import { runStatus } from "./runStatus";
import { studioBackendLink } from "./studioBackendLink";
import { editorViews } from "../workflowEditor";
import { declarationRow, openDeclaration } from "../workflowData";

type Capture = (page: Page, info: TestInfo, name: string) => Promise<void>;
type Stored = { referenceKey: string; storageDriverType?: string | null };

/**
 * An author keeps a variable and an output in memory only (#7141). The choice survives saving and reopening, the run can
 * use the values, and its details say why they are not shown.
 */
export async function memoryOnlyStorageJourney(page: Page, info: TestInfo, capture: Capture, registerCleanup: (cleanup: () => Promise<void>) => void) {
  const base = process.env.ELSA_WORKBENCH_URL!;
  async function api<T>(path: string, method = "GET", data?: unknown): Promise<T> {
    const response = await page.request.fetch(`${base}${path}`, { method, data, timeout: 30_000 });
    const text = await response.text();
    expect(response.ok(), `${method} ${path}: ${response.status()} ${text}`).toBe(true);
    return text ? JSON.parse(text) as T : undefined as T;
  }
  await api("/_elsa/identity/login", "POST", { username: "admin", password: "Password123!" });
  const sequences = await api<{ items: { definition: { activityTypeKey: string; headVersionId: string } }[] }>("/design/activities/definitions?search=Elsa.Sequence");
  const sequence = sequences.items.find(item => item.definition.activityTypeKey === "Elsa.Sequence")!.definition.headVersionId;

  const type = { alias: "String", collectionKind: "Single" };
  const setOutput = (nodeId: string, name: string) => ({
    nodeId, activityVersionId: "elsa.intrinsic.set-output@1", outputs: [], intrinsic: { kind: "SetOutput", valueType: type },
    inputs: [
      { referenceKey: "name", value: { expressionType: "Literal", value: name } },
      { referenceKey: "value", value: { expressionType: "Variable", value: { referenceKey: "scratch", declaringScopeId: "workflow" } } }
    ]
  });
  const output = (referenceKey: string, name: string) => ({ referenceKey, name, type, isNullable: true, storageDriverType: null });
  const { definition, draft } = await api<{ definition: { id: string }; draft: { id: string } }>("/design/workflows/definitions", "POST", {
    name: `Memory-only storage ${info.project.name} ${Date.now()}`, layout: [], activityPresentation: [],
    initialState: {
      inputs: [], outputs: [output("temporary", "Temporary"), output("receipt", "Receipt")],
      variables: [{ referenceKey: "scratch", name: "Scratch", type, storageDriverType: null, default: { expressionType: "Literal", value: "calculated" } }],
      rootActivity: { nodeId: "root", activityVersionId: sequence, inputs: [], outputs: [],
        structure: { kind: "elsa.sequence.structure", schemaVersion: "1.0.0", payload: { variables: [], activities: [setOutput("set-temporary", "Temporary"), setOutput("set-receipt", "Receipt")] } } }
    }
  });
  registerCleanup(async () => { await api(`/design/workflows/definitions/${definition.id}`, "DELETE"); });
  const savedStorage = async (members: "variables" | "outputs") =>
    (await api<{ state: Record<typeof members, Stored[]> }>(`/design/workflows/drafts/${draft.id}`)).state[members].map(member => member.storageDriverType ?? null);

  const memoryOnly = { label: "Memory only" };
  const storage = async (name: "Scratch" | "Temporary") => (await openDeclaration(page, name)).getByRole("combobox", { name: "Storage", exact: true });
  async function show(view: "Variables" | "Outputs") {
    await editorViews(page).getByRole("tab", { name: view, exact: true }).click();
  }
  const editor = studioBackendLink(page, `/workflows/definitions?definition=${definition.id}`);
  await page.goto(editor);
  await show("Variables");
  await expect((await storage("Scratch")).locator("option:checked")).toHaveText("Default");
  await (await storage("Scratch")).selectOption(memoryOnly);
  await expect.poll(() => savedStorage("variables"), { timeout: 30_000 }).toEqual(["elsa.memory"]);
  const variableNote = page.getByText("Not saved. After the workflow waits, the value starts from its default again.", { exact: true });
  await variableNote.scrollIntoViewIfNeeded();
  await expect(variableNote).toBeVisible();
  await capture(page, info, "memory-only-variable");
  await show("Outputs");
  await (await storage("Temporary")).selectOption(memoryOnly);
  await expect.poll(() => savedStorage("outputs"), { timeout: 30_000 }).toEqual(["elsa.memory", null]);
  const outputNote = page.getByText("Not saved. The value is lost when the workflow waits.", { exact: true });
  await outputNote.scrollIntoViewIfNeeded();
  await expect(outputNote).toBeVisible();
  await capture(page, info, "memory-only-output");

  await page.goto(editor);
  await show("Variables");
  await expect(declarationRow(page, "Scratch")).toContainText("Memory only");
  await show("Outputs");
  await expect(declarationRow(page, "Temporary")).toContainText("Memory only");

  const version = await api<{ id: string }>(`/design/workflows/drafts/${draft.id}/promote`, "POST", { operationKey: crypto.randomUUID() });
  const published = await api<{ artifactId: string; sourceReferenceId: string }>(`/publishing/workflows/${version.id}/publish`, "POST", {});
  const { workflowExecutionId: id } = await executeWorkflow<{ workflowExecutionId: string }>((path, data) => page.request.fetch(base + path, { method: "POST", data, timeout: 15_000 }),
    `/runtime/workflows/executables/${published.artifactId}/execute`, { inputs: {}, sourceReferenceId: published.sourceReferenceId });
  await expect.poll(() => runStatus(route => page.request.fetch(base + route), id), { timeout: 60_000 }).toBe("Completed");
  const run = await api<{ outputs: Record<string, { value: unknown }> }>(`/runtime/workflows/instances/${id}`);
  // The stored output got the value, so the run could read the memory-only variable.
  expect(run.outputs.Receipt.value).toBe("calculated");
  expect(run.outputs.Temporary.value).toBeNull();
  await attachActivityDataJson(info, "memory-only-storage.json", { sourceSha: process.env.UX_SOURCE_SHA, project: info.project.name, workflowExecutionId: id, run });

  await page.goto(studioBackendLink(page, `/workflows/instances/${encodeURIComponent(id)}`));
  if (page.viewportSize()!.width < 600) {
    // A phone shows the run's details under the diagram, once a step is selected there.
    await page.getByRole("tablist", { name: "Run workspace views", exact: true }).getByRole("tab", { name: "Diagram", exact: true }).click();
    await page.getByRole("region", { name: "Workflow run canvas", exact: true }).locator('.wf-sequence-step[data-id="set-receipt"]').first().press("Enter");
  }
  await page.getByRole("tab", { name: "Details", exact: true }).click();
  const maximize = page.getByRole("button", { name: "Maximize run details panel", exact: true });
  if (await maximize.isVisible()) await maximize.click();
  const temporary = page.getByRole("region", { name: "Workflow outputs", exact: true }).getByRole("listitem").filter({ has: page.getByText("Temporary", { exact: true }) });
  await expect(temporary).toContainText("Memory-only values are not saved.");
  await temporary.scrollIntoViewIfNeeded();
  await capture(page, info, "memory-only-run-output");
  await page.getByRole("tab", { name: "Variables", exact: true }).click();
  await expect(page.getByRole("region", { name: "Current variable values", exact: true })).toContainText("Memory-only values are not saved.");
  await capture(page, info, "memory-only-run-variable");
}
