import { expect, type Page, type TestInfo } from "@playwright/test";
import { studioBackendLink } from "./studioBackendLink";

type Node = { nodeId: string; activityVersionId: string; inputs: unknown[]; outputs: unknown[]; structure?: { kind: string; schemaVersion: string; payload: Record<string, unknown> } };
type Submitted = { definition: { id: string }; draftId: string; version: { id: string } };
type Published = { artifactId: string; sourceReferenceId: string };
type Capture = (page: Page, info: TestInfo, name: string) => Promise<void>;

export async function executableActivityBindingsJourney(page: Page, info: TestInfo, capture: Capture, ownDefinition: (id: string) => void) {
  const base = process.env.ELSA_WORKBENCH_URL!;
  async function api<T>(path: string, method = "GET", data?: unknown): Promise<T> {
    const response = await page.request.fetch(base + path, { method, data });
    expect(response.ok(), `${method} ${path}: ${response.status()} ${await response.text()}`).toBe(true);
    return response.status() === 204 ? undefined as T : await response.json() as T;
  }
  await api("/_elsa/identity/login", "POST", { username: "admin", password: "Password123!" });
  const version = async (type: string) => {
    const catalog = await api<{ items: { definition: { activityTypeKey: string; headVersionId: string } }[] }>(
      "/design/activities/definitions?search=" + encodeURIComponent(type));
    const match = catalog.items.find(item => item.definition.activityTypeKey === type);
    expect(match).toBeDefined();
    return match!.definition.headVersionId;
  };
  const [sequenceVersion, requestVersion] = await Promise.all([
    version("Elsa.Sequence"),
    version("Elsa.SendHttpRequest")
  ]);
  const expression = JSON.stringify("https://example.test/products/" + "longsegment".repeat(24) + "?id=1&preview=true");
  const textLiteral = "Example request content. ".repeat(7).trim();
  const request: Node = {
    nodeId: "request-" + "long-node-id".repeat(10),
    activityVersionId: requestVersion,
    inputs: [
      { referenceKey: "Url", value: { expressionType: "JavaScript", value: expression } },
      { referenceKey: "Method", value: { expressionType: "Literal", value: "GET" } },
      { referenceKey: "Content", value: { expressionType: "Literal", value: textLiteral } }
    ],
    outputs: []
  };
  const rootActivity: Node = {
    nodeId: "root",
    activityVersionId: sequenceVersion,
    inputs: [],
    outputs: [],
    structure: { kind: "elsa.sequence.structure", schemaVersion: "1.0.0", payload: { activities: [request] } }
  };
  const submitted = await api<Submitted>("/design/workflows/definitions/submit", "POST", {
    name: "Long executable inputs " + info.project.name, state: { rootActivity, variables: [], inputs: [], outputs: [] }
  });
  ownDefinition(submitted.definition.id);
  const published = await api<Published>("/publishing/workflows/" + submitted.version.id + "/publish", "POST", {});
  await page.goto(studioBackendLink(page, `/workflows/executables/${published.artifactId}?ref=${encodeURIComponent(published.sourceReferenceId)}`));
  const canvas = page.getByRole("region", { name: "Executable canvas", exact: true });
  await expect(canvas).toBeVisible();
  const expandInspector = page.getByRole("button", { name: "Expand inspector panel", exact: true });
  if (await expandInspector.isVisible()) await expandInspector.click();
  await page.getByRole("tab", { name: "Activity", exact: true }).click();
  await expect(page.getByText("Select an activity in the graph to inspect its details.", { exact: true })).toBeVisible();
  await capture(page, info, "executable-activity-empty");
  if ((info.project.use.viewport?.width ?? 1440) <= 768) {
    // At phone width (studioPhoneWorkbenchMaximumWidth) the open inspector is a sheet over the canvas (#4779). Return to the canvas to choose the
    // activity; choosing it opens the sheet again on its Activity tab.
    await page.getByRole("button", { name: "Back to canvas", exact: true }).click();
    await expect(canvas).toBeVisible();
  }
  await canvas.getByRole("button", { name: "1. Send Http Request", exact: true }).press("Enter");
  const panel = page.locator(".wf-executable-activity");
  await expect(panel.getByRole("heading", { name: "Inputs", exact: true })).toBeVisible();
  if ((info.project.use.viewport?.width ?? 1440) < 800) {
    await page.getByRole("button", { name: "Maximize inspector panel", exact: true }).click();
  }
  const url = panel.locator(".wf-executable-bindings > div").filter({ has: page.getByText("URL", { exact: true }) });
  const method = panel.locator(".wf-executable-bindings > div").filter({ has: page.getByText("Method", { exact: true }) });
  await expect(url.locator("code").first()).toContainText("https://example.test/products/");
  await expect(method.locator("code").first()).toContainText("GET");
  const assertNoOverflow = () => expect.poll(() => panel.evaluate(element => {
    const container = element.closest(".wf-instance-tab-content")!;
    return container.scrollWidth - container.clientWidth;
  })).toBeLessThanOrEqual(1);
  await assertNoOverflow();
  const fullValue = url.getByRole("button", { name: "Full value for URL", exact: true });
  await fullValue.scrollIntoViewIfNeeded();
  await capture(page, info, "executable-activity-inputs");
  await fullValue.press("Enter");
  await expect(url.getByText(expression, { exact: true })).toBeVisible();
  await expect(fullValue).toHaveAttribute("aria-expanded", "true");
  await assertNoOverflow();
  await capture(page, info, "executable-activity-expanded");
  await fullValue.press("Space");
  await expect(fullValue).toHaveAttribute("aria-expanded", "false");
  const conversion = method.getByRole("button", { name: "Conversion plan", exact: true });
  await conversion.press("Enter");
  await expect(method.locator(".wf-conversion-plan")).toBeVisible();
  await assertNoOverflow();
  await conversion.press("Space");
  const fullContent = panel.getByRole("button", { name: "Full value for Content", exact: true });
  await fullContent.press("Enter");
  await expect(panel.getByText(textLiteral, { exact: true })).toBeVisible();
  await assertNoOverflow();
  await fullContent.press("Space");
  const identity = panel.getByRole("button", { name: "Activity identity", exact: true });
  await identity.click();
  await expect(panel.getByText(request.nodeId, { exact: true }).first()).toBeVisible();
  await assertNoOverflow();
  await capture(page, info, "executable-activity-identity");
}

/** Real catalog versions, immutable publication and editable source draft in the disposable host. */
export async function executableDesignerJourney(page: Page, info: TestInfo, capture: Capture, ownDefinition: (id: string) => void) {
  const base = process.env.ELSA_WORKBENCH_URL!;
  expect(base, "The owned runner supplies its private Workbench URL").toBeTruthy();
  async function api<T>(path: string, method = "GET", data?: unknown): Promise<T> {
    const response = await page.request.fetch(`${base}${path}`, { method, data });
    expect(response.ok(), `${method} ${path}: ${response.status()} ${await response.text()}`).toBe(true);
    return response.status() === 204 ? undefined as T : await response.json() as T;
  }
  await api("/_elsa/identity/login", "POST", { username: "admin", password: "Password123!" });
  async function version(type: string) {
    const list = await api<{ items: { definition: { activityTypeKey: string; headVersionId: string } }[] }>(`/design/activities/definitions?search=${encodeURIComponent(type)}`);
    const item = list.items.find(item => item.definition.activityTypeKey === type);
    expect(item, `Registered ${type}`).toBeTruthy();
    return item!.definition.headVersionId;
  }
  const [sequenceVersion, lineVersion, flowVersion] = await Promise.all([
    version("Elsa.Sequence"), version("Elsa.WriteLine"), version("Elsa.Flowchart")
  ]);
  const line = (id: string, text: string): Node => ({ nodeId: id, activityVersionId: lineVersion, inputs: [{ referenceKey: "text", value: { expressionType: "Literal", value: text } }], outputs: [] });
  const structure = (id: string, activityVersionId: string, kind: string, payload: Record<string, unknown>): Node => ({ nodeId: id, activityVersionId, inputs: [], outputs: [], structure: { kind, schemaVersion: "1.0.0", payload } });
  const seq = (id: string, activities: Node[]) => structure(id, sequenceVersion, "elsa.sequence.structure", { activities });
  const stamp = `${info.project.name}-${Date.now()}`;
  const state = (rootActivity: Node) => ({ rootActivity, variables: [], inputs: [], outputs: [] });
  async function publish(root: Node, name: string) {
    const submitted = await api<Submitted>("/design/workflows/definitions/submit", "POST", { name: `${name} ${stamp}`, state: state(root) });
    ownDefinition(submitted.definition.id);
    const published = await api<Published>(`/publishing/workflows/${submitted.version.id}/publish`, "POST", {});
    return { submitted, published };
  }
  async function inspect(published: Published) {
    await page.goto(studioBackendLink(page, `/workflows/executables/${published.artifactId}?ref=${published.sourceReferenceId}`));
    await expect(page.getByRole("region", { name: "Executable canvas", exact: true })).toBeVisible();
  }
  const root = seq("root", [line("first", "Pinned hello"), seq("nested", [line("inner", "Nested hello")]), line("last", "Pinned goodbye")]);
  const { submitted, published } = await publish(root, "Sequence parity");
  // Change the current source after publication. Inspection must retain the pinned texts and topology.
  await api(`/design/workflows/drafts/${submitted.draftId}`, "PUT", { state: state(seq("root", [line("changed", "CURRENT DRAFT ONLY")])), layout: [] });
  const changed = await api<{ state: { rootActivity: Node } }>(`/design/workflows/drafts/${submitted.draftId}`);
  expect(changed.state.rootActivity.structure?.payload.activities).toEqual([expect.objectContaining({ nodeId: "changed" })]);
  expect(JSON.stringify(changed.state.rootActivity)).toContain("CURRENT DRAFT ONLY");
  await inspect(published);
  const canvas = page.getByRole("region", { name: "Executable canvas", exact: true });
  await expect(canvas.locator(".wf-sequence-step")).toHaveCount(3);
  await expect(canvas).toContainText("Pinned hello");
  await expect(canvas).not.toContainText("CURRENT DRAFT ONLY");
  const first = canvas.locator('[data-id="first"]');
  await first.press("Enter");
  // On a phone the details of the selected step replace the canvas.
  if (page.viewportSize()!.width <= 600) await page.getByRole("button", { name: "Back to canvas", exact: true }).click();
  await expect(first).toHaveAttribute("aria-pressed", "true");
  await first.press("Delete"); await expect(canvas.locator(".wf-sequence-step")).toHaveCount(3);
  await expect(canvas.locator(".wf-sequence-insert, .wf-sequence-actions")).toHaveCount(0);
  await expect(first).toHaveAttribute("draggable", "false");
  expect((await first.boundingBox())!.width).toBeGreaterThan(180);
  await capture(page, info, "executable-sequence");
  await canvas.getByRole("button", { name: /^Open Activities/ }).press("Enter");
  await expect(canvas.locator('[data-id="inner"]')).toBeVisible();
  await capture(page, info, "nested-sequence");
  await canvas.getByRole("button", { name: "Root", exact: true }).click();
  await expect(canvas.locator(".wf-sequence-step")).toHaveCount(3);
  await page.reload(); await expect(canvas).toContainText("Pinned goodbye");
  await expect(canvas.locator(".wf-sequence-step")).toHaveCount(3);

  const empty = await publish(seq("empty", []), "Empty sequence parity");
  await inspect(empty.published); await expect(canvas).toContainText("This sequence has no steps.");
  await expect(canvas.locator(".wf-sequence-insert")).toHaveCount(0);
  await capture(page, info, "empty-sequence");

  const flow = await publish(structure("flow", flowVersion, "elsa.flowchart.structure", {
    activities: [line("flow-a", "Flow one"), line("flow-b", "Flow two")], startNodeId: "flow-a",
    connections: [{ id: "edge", source: { nodeId: "flow-a", port: "Done" }, target: { nodeId: "flow-b" } }], nodeMetadata: {}, connectionMetadata: {}
  }), "Flowchart parity");
  await inspect(flow.published);
  await expect(canvas.locator(".react-flow__node")).toHaveCount(2);
  await expect(canvas.locator(".react-flow__edge")).toHaveCount(1);
  await expect(canvas.locator(".wf-sequence-designer")).toHaveCount(0);
  await capture(page, info, "flowchart");
}
