import { expect, type Page, type TestInfo } from "@playwright/test";
import { readFileSync } from "node:fs";
import { studioBackendLink } from "./studioBackendLink";
import { runStatus } from "./runStatus";
import { blocksMenu, chooseBlockCommand, expectBlockCommandsDisabled } from "./blockCommands";
import { executeWorkflow as startRun } from "./executeWorkflow.mjs";

type Capture = (page: Page, info: TestInfo, name: string) => Promise<void>;
type Node = { nodeId: string; activityVersionId: string; inputs: unknown[]; outputs: unknown[]; structure?: { kind: string; schemaVersion: string; payload: Record<string, unknown> } };
type Presentation = { nodeId: string; displayName?: string }[];
type WorkflowDraft = { id: string; state: { rootActivity: Node }; layout: unknown[]; activityPresentation: Presentation };
type GraphDraft = { draftId: string; revision: number; status: string; provider: { payload: { rootActivity: Node } }; layout: unknown[]; activityPresentation: Presentation };

/** Normal authoring/interchange/publication APIs and composed editors; no intercepted responses or direct model execution. */
export async function bpmnNamedBlocksJourney(page: Page, info: TestInfo, capture: Capture, profile: "interchange" | "authoring" | "unavailable" = "interchange", resources: readonly ("workflow" | "activity")[] = ["workflow", "activity"]) {
  const backend = process.env.ELSA_WORKBENCH_URL!;
  const workflows: string[] = [], activities: string[] = [], runs: string[] = [], proof: unknown[] = [], failures: unknown[] = [];
  const multipleKey: "Meta" | "Control" = await page.evaluate(() => /Mac/.test(navigator.platform) ? "Meta" : "Control");
  async function api<T>(path: string, method = "GET", data?: unknown): Promise<T> {
    const response = await page.request.fetch(`${backend}${path}`, { method, data });
    const text = await response.text(); expect(response.ok(), `${method} ${path}: ${response.status()} ${text}`).toBe(true);
    return text ? JSON.parse(text) as T : undefined as T;
  }
  await api("/_elsa/identity/login", "POST", { username: "admin", password: "Password123!" });
  async function version(key: string) {
    const result = await api<{ items: { definition: { activityTypeKey: string; headVersionId: string } }[] }>(`/design/activities/definitions?search=${encodeURIComponent(key)}`);
    const matches = result.items.filter(item => item.definition.activityTypeKey === key); expect(matches).toHaveLength(1); return matches[0].definition.headVersionId;
  }
  const processVersion = await version("Elsa.BpmnProcess");
  const lineVersion = await version("Elsa.WriteLine");
  const sequenceVersion = await version("Elsa.Sequence");
  const line = (id: string): Node => ({ nodeId: id, activityVersionId: lineVersion, inputs: [{ referenceKey: "text", value: { expressionType: "Literal", value: id } }], outputs: [] });
  const root = (): Node => ({ nodeId: "root", activityVersionId: processVersion, inputs: [], outputs: [], structure: { kind: "elsa.bpmn.structure", schemaVersion: "1.0.0", payload: {
    activities: [line("one"), line("two"), line("after")], variables: [], pools: [], lanes: [{ laneId: "shipping-lane", poolId: null, name: "Fulfilment" }],
    elements: [{ elementId: "start", elementType: "startEvent" }, ...["one", "two", "after"].map(id => ({ elementId: `element-${id}`, elementType: "task", childNodeId: id, laneId: "shipping-lane" })), { elementId: "end", elementType: "endEvent" }],
    sequenceFlows: ["start", "element-one", "element-two", "element-after"].map((sourceRef, index) => ({ flowId: `flow-${index}`, sourceRef, targetRef: ["element-one", "element-two", "element-after", "end"][index] })),
    diagram: { shapes: Object.fromEntries(["start", "element-one", "element-two", "element-after", "end"].map((id, index) => [id, { x: 80.25 + index * 180, y: 100.5, width: id === "start" || id === "end" ? 36 : 100, height: id === "start" || id === "end" ? 36 : 80 }])), edges: {} }
  } } });
  async function createWorkflow(name: string, node: Node) {
    const created = await api<{ definition: { id: string }; draft: { id: string } }>("/design/workflows/definitions", "POST", { name, initialState: { rootActivity: node, variables: [], inputs: [], outputs: [] }, layout: [], activityPresentation: [] });
    workflows.push(created.definition.id); return { definitionId: created.definition.id, draftId: created.draft.id };
  }
  async function executeWorkflow(draftId: string) {
    const version = await api<{ id: string }>(`/design/workflows/drafts/${draftId}/promote`, "POST", { operationKey: crypto.randomUUID() });
    const publication = await api<{ artifactId: string; sourceReferenceId: string }>(`/publishing/workflows/${version.id}/publish`, "POST", {});
    const started = await startRun<{ workflowExecutionId: string }>((p, d) => page.request.fetch(`${backend}${p}`, { method: "POST", data: d }), `/runtime/workflows/executables/${publication.artifactId}/execute`, { sourceReferenceId: publication.sourceReferenceId }); runs.push(started.workflowExecutionId);
    await expect.poll(() => runStatus(path => page.request.fetch(`${backend}${path}`), started.workflowExecutionId)).toBe("Completed");
    const view = await api<{ instance: { status: string }; incidents: unknown[]; activities: { authoredActivityId: string; status: string }[] }>(`/runtime/workflows/instances/${started.workflowExecutionId}`);
    expect(view.incidents).toEqual([]);
    const executions = await api<{ items: { execution: { activityExecutionId: string; executableNodeId: string; authoredActivityId: string; status: string } }[] }>(`/runtime/workflows/instances/${started.workflowExecutionId}/activity-executions`);
    const observed = [];
    for (const { execution } of executions.items) {
      let fixtureId = execution.authoredActivityId;
      if (fixtureId === "root" && execution.executableNodeId !== "root") {
        const layout = await api<{ nodes: { executableNodeId: string }[]; boundaryOrigin: { kind: string; id: string }[] }>(`/runtime/workflows/instances/${started.workflowExecutionId}/activity-executions/${execution.activityExecutionId}/layout`);
        expect(layout.nodes.some(item => item.executableNodeId === execution.executableNodeId)).toBe(true);
        const placement = [...layout.boundaryOrigin].reverse().find(item => item.kind === "NestedPlacement"); expect(placement).toBeTruthy(); fixtureId = placement!.id;
      }
      observed.push({ ...execution, fixtureId });
    }
    // The kernel host keeps no activity input values (#5647). Each step reads a literal that the saved drafts compare, so
    // its single completed execution in the exact placement is the run's evidence.
    for (const id of ["one", "two", "after"]) {
      const matches = observed.filter(item => item.fixtureId === id); expect(matches).toHaveLength(1); expect(matches[0].status).toBe("Completed");
    }
    return { version: version.id, run: started.workflowExecutionId, view, observed };
  }
  async function publishActivity(draft: GraphDraft, head: string | null) {
    const preflight = await api<{ isPublishable: boolean; minimumVersion: string; reviewToken: string; definitionHeadVersionId: string | null; diagnostics: unknown[] }>(`/design/activities/drafts/${draft.draftId}/publication-preflight`, "POST", { expectedDraftRevision: draft.revision, expectedDefinitionHeadVersionId: head });
    expect(preflight.isPublishable, JSON.stringify(preflight.diagnostics)).toBe(true);
    const published = await api<{ outcome: { definitionVersionId: string } }>(`/design/activities/drafts/${draft.draftId}/publish`, "POST", { expectedDraftRevision: draft.revision, expectedDefinitionHeadVersionId: preflight.definitionHeadVersionId, version: preflight.minimumVersion, reviewToken: preflight.reviewToken, idempotencyKey: crypto.randomUUID() });
    return published.outcome.definitionVersionId;
  }
  async function executeActivity(versionId: string) {
    const caller = await createWorkflow(`BPMN block caller ${info.project.name}`, { nodeId: "caller", activityVersionId: sequenceVersion, inputs: [], outputs: [], structure: { kind: "elsa.sequence.structure", schemaVersion: "1.0.0", payload: { activities: [{ nodeId: "call", activityVersionId: versionId, inputs: [], outputs: [] }] } } });
    return executeWorkflow(caller.draftId);
  }
  async function canvas() {
    if ((page.viewportSize()?.width ?? 1000) <= 600) for (const label of ["Collapse inspector panel", "Collapse activities panel"]) {
      const control = page.getByRole("button", { name: label, exact: true }); if (await control.isVisible()) await control.click();
    }
  }
  function findNode(node: Node, id: string): Node | undefined {
    if (node.nodeId === id) return node;
    const children = node.structure?.payload.activities;
    if (Array.isArray(children)) for (const child of children) { const found = findNode(child as Node, id); if (found) return found; }
    return undefined;
  }
  async function details() {
    const expand = page.getByRole("button", { name: "Expand inspector panel", exact: true }); if (await expand.isVisible()) await expand.click();
    for (const name of ["Inspector", "Configuration", "Details"]) {
      const tab = page.getByRole("tab", { name, exact: true }); if (await tab.isVisible()) await tab.click();
    }
  }
  const element = (id: string) => page.locator(`.react-flow__node[data-id="${id}"]`);
  try {
    for (const host of resources) {
      let definitionId: string, draftId: string, baselineVersion: string | null = null;
      const node = root();
      let baseline: unknown;
      if (host === "workflow") {
        ({ definitionId, draftId } = await createWorkflow(`BPMN named blocks ${info.project.name}`, node)); baseline = profile === "interchange" ? await executeWorkflow(draftId) : undefined;
      } else {
        const contract = await api<{ contract: { outcomes: { referenceKey: string; name: string; isEmitted: boolean }[] } }>(`/design/activities/versions/${processVersion}`);
        const done = contract.contract.outcomes.find(item => item.isEmitted && (item.name || item.referenceKey).toLowerCase() === "done"); expect(done).toBeTruthy();
        const created = await api<{ definition: { definitionId: string }; draft: { draftId: string } }>("/design/activities/definitions", "POST", { category: "Qualification", displayName: `BPMN named blocks ${info.project.name}`, contract: { contractSchemaVersion: "1", inputs: [], outputs: [], outcomes: [{ referenceKey: "done", name: "Done", isEmitted: true }] }, provider: { providerKey: "elsa.activity-graph", schemaVersion: "2", payload: { rootActivity: node, variables: [], outputMappings: [], outcomeMappings: [{ sourceOutcomeReferenceKey: done!.referenceKey, boundaryOutcomeReferenceKey: "done" }] } }, layout: [], activityPresentation: [] });
        definitionId = created.definition.definitionId; activities.push(definitionId);
        if (profile === "interchange") {
          baselineVersion = await publishActivity(await api(`/design/activities/drafts/${created.draft.draftId}`), null); baseline = await executeActivity(baselineVersion);
          draftId = (await api<GraphDraft>(`/design/activities/definitions/${definitionId}/drafts`, "POST", { sourceVersionId: baselineVersion })).draftId;
        } else draftId = created.draft.draftId;
      }
      const saved = async () => host === "workflow" ? api<WorkflowDraft>(`/design/workflows/drafts/${draftId}`) : api<GraphDraft>(`/design/activities/drafts/${draftId}`);
      const body = (draft: WorkflowDraft | GraphDraft) => "state" in draft ? draft.state.rootActivity : draft.provider.payload.rootActivity;
      const route = host === "workflow"
        ? `/workflows/definitions?definition=${definitionId}`
        : `/workflows/activity-definitions?definition=${definitionId}&section=editor&draft=${draftId}`;
      await page.goto(studioBackendLink(page, route));
      await canvas();
      if (host === "workflow") { await page.getByRole("button", { name: "Save", exact: true }).click(); await expect(page.locator(".wf-editor-save-status")).toHaveText("Saved"); }
      else await expect(page.locator(".wf-editor-save-status")).toHaveText("Saved");
      if (profile === "unavailable") {
        const before = body(await saved());
        await element("element-one").click();
        await canvas();
        const trigger = blocksMenu(page);
        await trigger.focus();
        await trigger.press("Enter");
        const menu = page.getByRole("menu", { name: "Block commands", exact: true });
        const reason = "This host offers no available BPMN process version.";
        for (const label of ["Create BPMN subprocess", "Extract block…"]) {
          const command = menu.getByRole("menuitem", { name: label, exact: true });
          await expect(command).toBeDisabled();
          await expect(command).toHaveAccessibleDescription(reason);
        }
        await expect(page.getByText(reason, { exact: true })).toBeVisible();
        await capture(page, info, `${host}-bpmn-unavailable`);
        await page.keyboard.press("Escape");
        await expect(menu).toBeHidden();
        await expect(trigger).toBeFocused();
        expect(body(await saved())).toEqual(before);
        proof.push({ host, kind: "unavailable-process-version", reason, draftId });
        continue;
      }
      const undoAction = page.getByRole("button", { name: host === "workflow" ? "Undo" : "Undo Activity Graph edit", exact: true });
      const redoAction = page.getByRole("button", { name: host === "workflow" ? "Redo" : "Redo Activity Graph edit", exact: true });
      if (profile === "authoring") {
        const original = await saved(), undoBefore = await undoAction.isEnabled();
        await element("element-one").click(); await details();
        await page.getByRole("tablist", { name: "Activity inspector sections", exact: true }).getByRole("tab", { name: "Inputs", exact: true }).click();
        await expect(page.getByRole("button", { name: "Collapse inspector panel", exact: true })).toBeVisible();
        // The block commands sit in the Blocks menu in the editor's canvas tools (#5360), outside the canvas. With the
        // inspector open, every button in that group (the Blocks button and Import BPMN body…) stays whole within its
        // clipping containers and the viewport, and nothing covers it.
        await expect.poll(() => page.getByRole("group", { name: "Named block commands", exact: true }).evaluate(async commands => {
          const buttons = [...commands.querySelectorAll("button")];
          const entries = await new Promise<IntersectionObserverEntry[]>(resolve => {
            const observer = new IntersectionObserver(entries => { observer.disconnect(); resolve(entries); });
            buttons.forEach(button => observer.observe(button));
          });
          return entries.length === buttons.length && entries.every(entry => {
            if (!entry.isIntersecting) return false;
            const box = entry.boundingClientRect;
            const top = document.elementFromPoint(box.left + box.width / 2, box.top + box.height / 2);
            return entry.intersectionRatio > 0.99 && top !== null && entry.target.contains(top);
          });
        })).toBe(true);
        await capture(page, info, `${host}-bpmn-inspector-toolbar`); await canvas();
        const name = `Empty shipment ${host}`;
        const create = page.getByRole("dialog", { name: "Create BPMN subprocess", exact: true });
        // A host that offers more than one native BPMN process version asks for the exact one.
        const chooseSubprocessVersion = async () => {
          const choice = create.getByRole("combobox", { name: "BPMN subprocess version", exact: true });
          if (await choice.count()) await choice.selectOption(processVersion);
        };
        await chooseBlockCommand(page, "Create BPMN subprocess"); await create.getByRole("textbox", { name: "Name", exact: true }).fill(name); await chooseSubprocessVersion();
        await create.getByRole("button", { name: "Preview change", exact: true }).click(); await expect(create.getByRole("button", { name: "Apply change", exact: true })).toBeEnabled();
        await capture(page, info, `${host}-bpmn-empty-preview`); await create.press("Escape"); await expect(create).toBeHidden(); await expect(blocksMenu(page)).toBeFocused();
        expect(await saved()).toEqual(original); expect(await undoAction.isEnabled()).toBe(undoBefore);
        await chooseBlockCommand(page, "Create BPMN subprocess"); await create.getByRole("textbox", { name: "Name", exact: true }).fill(name); await chooseSubprocessVersion();
        await create.getByRole("button", { name: "Preview change", exact: true }).click(); await expect(create.getByRole("button", { name: "Apply change", exact: true })).toBeEnabled(); await create.getByRole("button", { name: "Apply change", exact: true }).click(); await expect(create).toBeHidden();
        let current: WorkflowDraft | GraphDraft;
        await expect.poll(async () => { current = await saved(); return current.activityPresentation.some(item => item.displayName === name); }).toBe(true);
        const id = current!.activityPresentation.find(item => item.displayName === name)!.nodeId;
        const selected = (body(current!).structure!.payload.elements as { elementId: string; childNodeId?: string }[]).find(item => item.childNodeId === id)!.elementId;
        await undoAction.click(); await expect(element(selected)).toHaveCount(0); await expect.poll(async () => (await saved()).activityPresentation.some(item => item.nodeId === id)).toBe(false);
        await redoAction.click(); await expect(element(selected)).toBeVisible(); await expect(element(selected)).toHaveAttribute("aria-pressed", "true");
        await chooseBlockCommand(page, `Open ${name} (0 steps)`); await expect(page.locator(".react-flow__node")).toHaveCount(2); await capture(page, info, `${host}-bpmn-empty-nested`);
        await details(); const renamed = `${name} renamed`; const label = page.getByRole("textbox", { name: "Display name", exact: true }); await label.fill(renamed); await label.press("Tab");
        await expect.poll(async () => (await saved()).activityPresentation.find(item => item.nodeId === id)?.displayName).toBe(renamed);
        await canvas(); await page.locator(".wf-breadcrumb").getByRole("button", { name: "Root", exact: true }).click(); await page.reload(); await canvas();
        await expect(element(selected)).toContainText(renamed); await capture(page, info, `${host}-bpmn-empty-reloaded`);
        await element(selected).click(); await chooseBlockCommand(page, "Ungroup…"); const inverse = page.getByRole("dialog", { name: "Ungroup block", exact: true });
        await inverse.getByRole("button", { name: "Preview change", exact: true }).click(); await expect(inverse.getByRole("button", { name: "Apply change", exact: true })).toBeEnabled(); await inverse.getByRole("button", { name: "Apply change", exact: true }).click(); await expect(inverse).toBeHidden(); await expect(element(selected)).toHaveCount(0); await capture(page, info, `${host}-bpmn-empty-ungrouped`);
        await undoAction.click(); await expect(element(selected)).toBeVisible(); await redoAction.click(); await expect(element(selected)).toHaveCount(0); await undoAction.click(); await expect(element(selected)).toBeVisible();
        const beforeRefusal = await saved(), refusalUndo = await undoAction.isEnabled();
        await canvas();
        if ((page.viewportSize()?.width ?? 1000) <= 600) await page.getByRole("button", { name: "Fit View", exact: true }).click();
        await element("start").click(); await chooseBlockCommand(page, "Extract block…"); const refuse = page.getByRole("dialog", { name: "Extract named block", exact: true });
        await refuse.getByRole("textbox", { name: "Name", exact: true }).fill("Unsupported event selection"); await refuse.getByRole("button", { name: "Preview change", exact: true }).click();
        await expect(refuse.getByRole("alert")).toContainText("without gateways or events"); await expect(refuse.getByRole("button", { name: "Apply change", exact: true })).toBeDisabled(); await capture(page, info, `${host}-bpmn-refused`); await refuse.press("Escape");
        expect(await saved()).toEqual(beforeRefusal); expect(await undoAction.isEnabled()).toBe(refusalUndo);
        if (host === "activity") {
          await element("element-one").click(); await chooseBlockCommand(page, "Extract block…");
          await refuse.getByRole("textbox", { name: "Name", exact: true }).fill("Stale resource preview"); await refuse.getByRole("button", { name: "Preview change", exact: true }).click(); await expect(refuse.getByRole("button", { name: "Apply change", exact: true })).toBeEnabled();
          const before = await api<GraphDraft>(`/design/activities/drafts/${draftId}`);
          const changed = await api<GraphDraft>(`/design/activities/drafts/${draftId}/presentation`, "PATCH", { expectedRevision: before.revision, presentationLabel: "Changed by another author" }); expect(changed.revision).toBeGreaterThan(before.revision);
          const apply = refuse.getByRole("button", { name: "Apply change", exact: true });
          if (await apply.isEnabled()) {
            const rejected = page.waitForResponse(response => response.url() === `${backend}/design/activities/drafts/${draftId}/candidate-validation` && response.request().method() === "POST"); await apply.click(); expect((await rejected).status()).toBe(409);
          }
          await expect(refuse.getByRole("alert")).toBeVisible(); expect((await api<GraphDraft>(`/design/activities/drafts/${draftId}`)).provider).toEqual(changed.provider); await capture(page, info, "activity-bpmn-stale"); await refuse.getByRole("button", { name: "Cancel", exact: true }).click(); await page.reload(); await canvas();
          await publishActivity(await api(`/design/activities/drafts/${draftId}`), null);
          expect((await api<GraphDraft>(`/design/activities/drafts/${draftId}`)).status.toLowerCase()).toBe("published");
          await page.goto(studioBackendLink(page, `/workflows/activity-definitions?definition=${definitionId}&section=editor&draft=${draftId}`));
          await expect(page.locator(".ad-save-state.is-published")).toContainText("read-only");
        } else {
          await page.getByRole("button", { name: "Save", exact: true }).click(); await expect(page.locator(".wf-editor-save-status")).toHaveText("Saved"); await page.getByRole("button", { name: "Test Run", exact: true }).click();
          const update = page.getByRole("button", { name: "Update test", exact: true }); if (await update.isVisible()) await update.click(); await page.getByRole("button", { name: "Start Test Run", exact: true }).click(); const summary = page.getByRole("region", { name: "Test run summary", exact: true }); await expect(summary.locator(".wf-runtime-heading .wf-status-badge")).toHaveText("Completed");
          await summary.getByRole("button", { name: "Technical details", exact: true }).click(); const run = await summary.locator('[aria-label^="Run ID: "]').getAttribute("title"); expect(run).toBeTruthy(); runs.push(run!);
          await page.getByRole("group", { name: "Execution controls", exact: true }).getByRole("button", { name: "Return to editing", exact: true }).click();
          await canvas(); await element("element-one").click(); await details();
          await page.getByRole("tablist", { name: "Activity inspector sections", exact: true }).getByRole("tab", { name: "Inputs", exact: true }).click();
          const changedText = page.getByRole("textbox", { name: "Text", exact: true });
          await changedText.fill("Current draft changed after the captured run"); await changedText.press("Tab");
          await expect.poll(async () => (findNode(body(await saved()), "one")!.inputs as { referenceKey: string; value: { value: unknown } }[]).find(input => input.referenceKey === "text")!.value.value).toBe("Current draft changed after the captured run");
          await page.getByRole("tab", { name: "Runtime", exact: true }).click(); await page.getByRole("button", { name: "Inspect captured snapshot", exact: true }).click();
          await expect(page.getByRole("group", { name: "Execution controls", exact: true })).toContainText("Captured snapshot · read only");
          await canvas(); await element("element-one").click(); await details();
          await page.getByRole("tablist", { name: "Activity inspector sections", exact: true }).getByRole("tab", { name: "Inputs", exact: true }).click();
          await expect(page.getByRole("textbox", { name: "Text", exact: true })).toHaveValue("one");
          await capture(page, info, "workflow-bpmn-captured-input");
        }
        await canvas(); await expect(element(selected)).toBeVisible();
        await expectBlockCommandsDisabled(page, ["Create BPMN subprocess", "Extract block…", "Ungroup…"]);
        await expect(page.getByRole("button", { name: "Import BPMN body…", exact: true })).toBeDisabled();
        await element(selected).click();
        if (host === "workflow" && (page.viewportSize()?.width ?? 1000) <= 600) await expect(page.getByRole("button", { name: "Collapse inspector panel", exact: true })).toBeVisible();
        await canvas(); await chooseBlockCommand(page, `Open ${renamed} (0 steps)`); await expect(page.locator(".wf-breadcrumb")).toContainText(renamed);
        await expect(page.getByText("Resolving execution scope…", { exact: true })).toHaveCount(0);
        await capture(page, info, `${host}-bpmn-readonly`);
        proof.push({ host, kind: "authoring-boundaries", original, saved: await saved(), blockId: id, blockElementId: selected }); continue;
      }
      await expect(element("element-one")).toBeVisible(); await element("element-one").click(); await element("element-two").click({ modifiers: [multipleKey] });
      await expect(page.locator('.react-flow__node[aria-pressed="true"]')).toHaveCount(2); await capture(page, info, `${host}-bpmn-selection`);
      // The command dialog is modal, so the draft and the editor's Undo are read before it opens.
      const beforeCancel = await saved(), undoBeforeCancel = await undoAction.isEnabled();
      await chooseBlockCommand(page, "Extract block…");
      const extract = page.getByRole("dialog", { name: "Extract named block", exact: true });
      const blockName = `Prepare shipment ${host}`;
      await extract.getByRole("textbox", { name: "Name", exact: true }).fill(blockName); await extract.getByRole("button", { name: "Preview change", exact: true }).click();
      await expect(extract.getByRole("button", { name: "Apply change", exact: true })).toBeEnabled(); await capture(page, info, `${host}-bpmn-preview`);
      await extract.getByRole("button", { name: "Cancel", exact: true }).click(); await expect(extract).toBeHidden(); expect(await saved()).toEqual(beforeCancel); expect(await undoAction.isEnabled()).toBe(undoBeforeCancel);
      await chooseBlockCommand(page, "Extract block…"); await extract.getByRole("textbox", { name: "Name", exact: true }).fill(blockName); await extract.getByRole("button", { name: "Preview change", exact: true }).click(); await expect(extract.getByRole("button", { name: "Apply change", exact: true })).toBeEnabled();
      await extract.getByRole("button", { name: "Apply change", exact: true }).click(); await expect(extract).toBeHidden();
      let persisted: WorkflowDraft | GraphDraft;
      await expect.poll(async () => { persisted = await saved(); return persisted.activityPresentation.some(item => item.displayName === blockName); }).toBe(true);
      const blockId = persisted!.activityPresentation.find(item => item.displayName === blockName)!.nodeId;
      const payload = body(persisted!).structure!.payload;
      const blockElement = (payload.elements as { elementId: string; childNodeId?: string }[]).find(item => item.childNodeId === blockId)!;
      const block = (payload.activities as Node[]).find(item => item.nodeId === blockId)!;
      expect(block.structure?.kind).toBe("elsa.bpmn.structure"); expect((block.structure!.payload.activities as Node[]).map(item => item.nodeId)).toEqual(["one", "two"]);
      await chooseBlockCommand(page, `Open ${blockName} (2 steps)`); await expect(element("element-one")).toBeVisible(); await expect(page.locator(".wf-breadcrumb")).toContainText(blockName); await capture(page, info, `${host}-bpmn-nested`);
      const undo = page.getByRole("button", { name: host === "workflow" ? "Undo" : "Undo Activity Graph edit", exact: true });
      const redo = page.getByRole("button", { name: host === "workflow" ? "Redo" : "Redo Activity Graph edit", exact: true });
      await undo.click(); await expect(element("element-one")).toBeVisible(); await expect(element(blockElement.elementId)).toHaveCount(0);
      await redo.click(); await expect(page.locator(".wf-breadcrumb")).toContainText(blockName);
      const textOf = (draft: WorkflowDraft | GraphDraft) => (findNode(body(draft), "one")!.inputs as { referenceKey: string; value: { value: unknown } }[]).find(input => input.referenceKey === "text")!.value.value;
      await element("element-one").click(); await details();
      const childName = page.getByRole("textbox", { name: "Display name", exact: true }); await childName.fill("First shipping step"); await childName.press("Tab");
      await expect.poll(async () => (await saved()).activityPresentation.find(item => item.nodeId === "one")?.displayName).toBe("First shipping step");
      const inputsTab = page.getByRole("tablist", { name: "Activity inspector sections", exact: true }).getByRole("tab", { name: "Inputs", exact: true }); await inputsTab.click();
      const text = page.getByRole("textbox", { name: "Text", exact: true }); await text.fill("Edited shipping step"); await text.press("Tab"); await expect.poll(async () => textOf(await saved())).toBe("Edited shipping step");
      await canvas(); await undoAction.click(); await expect.poll(async () => textOf(await saved())).toBe("one"); await redoAction.click(); await expect.poll(async () => textOf(await saved())).toBe("Edited shipping step"); await capture(page, info, `${host}-bpmn-nested-edit`);
      await page.locator(".wf-breadcrumb").getByRole("button", { name: "Root", exact: true }).click(); await page.reload(); await canvas(); await element(blockElement.elementId).click(); await chooseBlockCommand(page, `Open ${blockName} (2 steps)`);
      await element("element-one").click(); await details(); await inputsTab.click(); await expect(text).toHaveValue("Edited shipping step"); await capture(page, info, `${host}-bpmn-nested-reopened`);
      // Restore the deliberate content edit before comparing the grouped run with its original baseline.
      await text.fill("one"); await text.press("Tab"); await expect.poll(async () => textOf(await saved())).toBe("one"); await canvas();
      await page.locator(".wf-breadcrumb").getByRole("button", { name: "Root", exact: true }).click(); await canvas(); await page.reload(); await canvas();
      await expect(element(blockElement.elementId)).toBeVisible(); await capture(page, info, `${host}-bpmn-reopened`);
      const beforeImport = await saved();
      const downloaded = page.waitForEvent("download"); await page.getByRole("button", { name: "Export BPMN body", exact: true }).click();
      const download = await downloaded; const path = (await download.path())!; const xml = readFileSync(path, "utf8");
      expect(xml).toContain(blockName); expect(xml).toContain("taskBinding"); expect(xml).toContain(lineVersion); expect(xml).toContain("element-one");
      await page.getByLabel("Import native BPMN body file", { exact: true }).setInputFiles(path);
      const review = page.getByRole("dialog", { name: "Review BPMN body import", exact: true }); await expect(review).toContainText("Bindings retained in this file");
      const choices = review.getByRole("checkbox"); await expect(choices).toHaveCount(4);
      for (const choice of await choices.all()) { await expect(choice).not.toBeChecked(); await choice.check(); }
      await review.getByRole("button", { name: "Preview imported body", exact: true }).click(); await expect(review.getByRole("button", { name: "Apply imported body", exact: true })).toBeEnabled(); await capture(page, info, `${host}-bpmn-import-review`);
      await review.getByRole("button", { name: "Cancel", exact: true }).click(); expect(await saved()).toEqual(beforeImport);
      await page.getByLabel("Import native BPMN body file", { exact: true }).setInputFiles(path);
      await expect(review.getByRole("checkbox")).toHaveCount(4); for (const choice of await review.getByRole("checkbox").all()) await choice.check();
      await review.getByRole("button", { name: "Preview imported body", exact: true }).click(); await expect(review.getByRole("button", { name: "Apply imported body", exact: true })).toBeEnabled();
      await review.getByRole("button", { name: "Apply imported body", exact: true }).click(); await expect(review).toBeHidden();
      await expect.poll(async () => { const current = await saved(); return current.activityPresentation.some(item => item.nodeId === blockId && item.displayName === blockName); }).toBe(true);
      const imported = await saved(); expect(body(imported).nodeId).toBe("root"); expect(body(imported).activityVersionId).toBe(processVersion);
      const importedBlock = (body(imported).structure!.payload.activities as Node[]).find(item => item.nodeId === blockId)!;
      expect(importedBlock.activityVersionId).toBe(processVersion); expect((importedBlock.structure!.payload.activities as Node[]).map(item => [item.nodeId, item.activityVersionId, item.inputs])).toEqual((block.structure!.payload.activities as Node[]).map(item => [item.nodeId, item.activityVersionId, item.inputs]));
      await capture(page, info, `${host}-bpmn-imported`); await undo.click();
      await expect.poll(async () => body(await saved())).toEqual(body(beforeImport)); await redo.click();
      await element(blockElement.elementId).click(); await chooseBlockCommand(page, "Ungroup…");
      const ungroup = page.getByRole("dialog", { name: "Ungroup block", exact: true }); await ungroup.getByRole("button", { name: "Preview change", exact: true }).click();
      await expect(ungroup.getByRole("button", { name: "Apply change", exact: true })).toBeEnabled(); await ungroup.getByRole("button", { name: "Apply change", exact: true }).click(); await expect(ungroup).toBeHidden();
      await expect(element("element-one")).toBeVisible(); await expect(element(blockElement.elementId)).toHaveCount(0); await capture(page, info, `${host}-bpmn-ungrouped`); await undo.click(); await expect(element(blockElement.elementId)).toBeVisible();
      let after: unknown;
      if (host === "workflow") after = await executeWorkflow(draftId);
      else after = await executeActivity(await publishActivity(await api(`/design/activities/drafts/${draftId}`), baselineVersion));
      proof.push({ host, baseline, after, beforeImport, imported, xml, blockId, blockElementId: blockElement.elementId });
    }
  } catch (error) { failures.push(error); }
  finally {
    const cleanup: unknown[] = [];
    for (const [kind, ids, prefix] of [["run", runs, "/runtime/workflows/instances"], ["workflow", workflows, "/design/workflows/definitions"]] as const) for (const id of ids) {
      try { await api(`${prefix}/${id}`, "DELETE"); cleanup.push({ kind, id, deleted: true }); } catch (error) { failures.push(error); cleanup.push({ kind, id, deleted: false }); }
    }
    await info.attach("bpmn-named-blocks-proof.json", { body: JSON.stringify({ sourceSha: process.env.UX_SOURCE_SHA, proof, cleanup, disposableActivityDefinitionIds: activities }, null, 2), contentType: "application/json" });
  }
  if (failures.length === 1) throw failures[0];
  if (failures.length) throw new AggregateError(failures, "BPMN named-block journey or owned cleanup failed");
}
