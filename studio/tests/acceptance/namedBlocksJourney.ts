import { expect, type Page, type TestInfo } from "@playwright/test";
import { studioBackendLink } from "./studioBackendLink";
import { runStatus } from "./runStatus";
import { blocksMenu, chooseBlockCommand, expectBlockCommandsDisabled } from "./blockCommands";
import { executeWorkflow } from "./executeWorkflow.mjs";

type Capture = (page: Page, info: TestInfo, name: string) => Promise<void>;
type Node = { nodeId: string; activityVersionId: string; inputs: unknown[]; outputs: unknown[]; structure?: { kind: string; schemaVersion: string; payload: Record<string, unknown> } };
type Content = { state: { rootActivity: Node; variables: unknown[]; inputs: unknown[]; outputs: unknown[] }; layout: unknown[]; activityPresentation: { nodeId: string; displayName: string; description?: string }[] };
type WorkflowDraft = Content & { id: string; authoringRevision: string };
type GraphDraft = { draftId: string; definitionId: string; revision: number; layout: unknown[]; provider: { payload: { rootActivity: Node } }; activityPresentation: Content["activityPresentation"] };

/** Normal API setup and publication, real composed editors and runtime; no simulated browser responses. */
export async function namedBlocksJourney(page: Page, info: TestInfo, capture: Capture, profile: "commands" | "expression-results" = "commands") {
  const backend = process.env.ELSA_WORKBENCH_URL!;
  const multipleKey: "Meta" | "Control" = await page.evaluate(() => /Mac/.test(navigator.platform) ? "Meta" : "Control");
  const workflowIds: string[] = [], runIds: string[] = [], activityIds: string[] = [], testRunIds: string[] = [];
  const creationProof: unknown[] = [];
  const proof: { host: string; kind: string; before: unknown; after?: unknown; blockId?: string; saved?: unknown; baselineVersion?: string; changedVersion?: string }[] = [];
  async function api<T>(route: string, method = "GET", data?: unknown): Promise<T> {
    const response = await page.request.fetch(`${backend}${route}`, { method, data });
    const text = await response.text();
    expect(response.ok(), `${method} ${route}: ${response.status()} ${text}`).toBe(true);
    return text ? JSON.parse(text) as T : undefined as T;
  }
  await api("/_elsa/identity/login", "POST", { username: "admin", password: "Password123!" });
  async function version(key: string) {
    const catalog = await api<{ items: { definition: { activityTypeKey: string; headVersionId: string } }[] }>(`/design/activities/definitions?search=${encodeURIComponent(key)}`);
    const entry = catalog.items.filter(item => item.definition.activityTypeKey === key);
    expect(entry).toHaveLength(1);
    return entry[0].definition.headVersionId;
  }
  const versions = {
    sequence: await version("Elsa.Sequence"),
    flowchart: await version("Elsa.Flowchart"),
    line: await version("Elsa.WriteLine"),
    complete: await version("Elsa.Complete"),
    inline: await version("Elsa.Inline")
  };
  const line = (nodeId: string): Node => ({ nodeId, activityVersionId: versions.line, inputs: [{ referenceKey: "text", value: { expressionType: "Literal", value: nodeId } }], outputs: [] });
  const complete: Node = { nodeId: "complete", activityVersionId: versions.complete, inputs: [{ referenceKey: "outcome", value: { expressionType: "Literal", value: "done" } }], outputs: [] };
  const body = (kind: "sequence" | "flowchart", terminal: boolean, inspectTerminal = false): Content => {
    const activities = [line("one"), terminal ? complete : line("two"), line("after"), ...(inspectTerminal ? [{ ...complete, nodeId: "terminal-inspection" }] : [])];
    return { state: { rootActivity: { nodeId: "root", activityVersionId: versions[kind], inputs: [], outputs: [], structure: {
      kind: `elsa.${kind}.structure`, schemaVersion: "1.0.0", payload: kind === "sequence" ? { activities, variables: [] } : {
        activities, variables: [], startNodeId: "one", nodeMetadata: {}, connectionMetadata: {}, connections: [
          { id: "one-two", source: { nodeId: "one", port: "Done" }, target: { nodeId: "two" } },
          { id: "two-after", source: { nodeId: "two", port: "Done" }, target: { nodeId: "after" } }
        ]
      }
    } }, variables: [], inputs: [], outputs: [] }, layout: [
      { nodeId: "one", x: 80, y: 100 }, { nodeId: terminal ? "complete" : "two", x: 380, y: 100 }, { nodeId: "after", x: 680, y: 100 }, ...(inspectTerminal ? [{ nodeId: "terminal-inspection", x: 380, y: 340 }] : [])
    ], activityPresentation: [] };
  };
  async function createWorkflow(name: string, content: Content) {
    const value = await api<{ definition: { id: string }; draft: { id: string } }>("/design/workflows/definitions", "POST", { name, initialState: content.state, layout: content.layout, activityPresentation: content.activityPresentation });
    workflowIds.push(value.definition.id);
    return { definitionId: value.definition.id, draftId: value.draft.id };
  }
  async function runWorkflow(draftId: string) {
    const version = await api<{ id: string }>(`/design/workflows/drafts/${draftId}/promote`, "POST", { operationKey: crypto.randomUUID() });
    const publication = await api<{ artifactId: string; sourceReferenceId: string }>(`/publishing/workflows/${version.id}/publish`, "POST", {});
    const started = await executeWorkflow<{ workflowExecutionId: string }>((p, d) => page.request.fetch(`${backend}${p}`, { method: "POST", data: d }), `/runtime/workflows/executables/${publication.artifactId}/execute`, { sourceReferenceId: publication.sourceReferenceId });
    runIds.push(started.workflowExecutionId);
    await expect.poll(() => runStatus(path => page.request.fetch(`${backend}${path}`), started.workflowExecutionId)).toBe("Completed");
    const result = await api<{ instance: { status: string }; activities: Record<string, unknown>[]; outputs: Record<string, { value: unknown; isRedacted: boolean }> }>(`/runtime/workflows/instances/${started.workflowExecutionId}`);
    const executions = await api<{ items: { execution: { activityExecutionId: string; executableNodeId: string; authoredActivityId: string; activityType: string; status: string; startedAt?: string | null } }[] }>(`/runtime/workflows/instances/${started.workflowExecutionId}/activity-executions`);
    expect(result.instance.status).toBe("Completed");
    // A step inside a reusable activity call reports the call's template root as its authored id, and the kernel host
    // serves no layout to name the exact step (#6704). Those steps are marked as inside the call and checked by type.
    const activities = executions.items.map(({ execution }) => ({ ...execution, fixtureNodeId: execution.authoredActivityId,
      insideCall: execution.authoredActivityId === "root" && execution.executableNodeId !== "root" }));
    // The kernel host keeps no activity input values (#5647). The fixture steps read literals, so their completed
    // executions in each placement are the evidence. The declared expression result is computed, so a Set Output
    // hands it to the workflow output Observed and the run reads it there.
    let observed: { value: unknown; isRedacted: boolean } | undefined;
    if (profile === "expression-results") {
      observed = result.outputs.Observed; expect(observed, "The finished run's Observed output").toBeTruthy();
      expect(observed.isRedacted).toBe(false); expect(observed.value).toBe(43);
    }
    return { runId: started.workflowExecutionId, versionId: version.id, publication, activities, observed };
  }
  async function publishActivity(draft: GraphDraft, expectedHead: string | null) {
    const preflight = await api<{ isPublishable: boolean; minimumVersion: string; reviewToken: string; definitionHeadVersionId: string | null; diagnostics: unknown[] }>(`/design/activities/drafts/${draft.draftId}/publication-preflight`, "POST", { expectedDraftRevision: draft.revision, expectedDefinitionHeadVersionId: expectedHead });
    expect(preflight.isPublishable, JSON.stringify(preflight.diagnostics)).toBe(true);
    const receipt = await api<{ outcome: { definitionVersionId: string } }>(`/design/activities/drafts/${draft.draftId}/publish`, "POST", {
      expectedDraftRevision: draft.revision, expectedDefinitionHeadVersionId: preflight.definitionHeadVersionId,
      version: preflight.minimumVersion, reviewToken: preflight.reviewToken, idempotencyKey: crypto.randomUUID()
    });
    expect(receipt.outcome?.definitionVersionId).toBeTruthy();
    return receipt.outcome.definitionVersionId;
  }
  async function runActivity(versionId: string) {
    const content = body("sequence", false);
    content.state.rootActivity.structure!.payload.activities = [{ nodeId: "call", activityVersionId: versionId, inputs: [], outputs: [] }, line("caller-after")];
    const caller = await createWorkflow(`Named blocks caller ${info.project.name} ${Date.now()}`, content);
    return runWorkflow(caller.draftId);
  }
  async function canvas() {
    if ((page.viewportSize()?.width ?? 1000) <= 600) for (const name of ["Collapse inspector panel", "Collapse activities panel"]) {
      const button = page.getByRole("button", { name, exact: true });
      if (await button.isVisible()) await button.click();
    }
  }
  const row = (id: string) => page.locator(`.wf-sequence-step[data-id="${id}"], .react-flow__node[data-id="${id}"]`).first();
  async function collapseInspector() {
    const button = page.getByRole("button", { name: "Collapse inspector panel", exact: true });
    if (await button.isVisible()) await button.click();
  }
  async function showInspector() {
    const button = page.getByRole("button", { name: "Expand inspector panel", exact: true });
    if (await button.isVisible()) await button.click();
    const tab = page.getByRole("tab", { name: "Inspector", exact: true });
    if (await tab.isVisible()) await tab.click();
    const configuration = page.getByRole("tab", { name: "Configuration", exact: true });
    if (await configuration.isVisible()) await configuration.click();
    await page.getByRole("tab", { name: "Details", exact: true }).click();
  }
  async function terminalAffordance() {
    const terminal = row("terminal-inspection");
    await expect(terminal).toContainText("Ends reusable activity");
    await expect(terminal.locator(".react-flow__handle.source")).toHaveCount(0);
  }
  const failures: unknown[] = [];
  let terminalRefusalProof: unknown;
  try {
    for (const host of (profile === "expression-results" ? ["workflow"] as const : ["workflow", "activity"] as const)) for (const kind of (profile === "expression-results" ? ["sequence"] as const : ["sequence", "flowchart"] as const)) {
      const terminal = host === "activity" && kind === "sequence";
      const content = body(kind, terminal, host === "activity" && kind === "flowchart");
      let name = `Pack order ${host} ${kind}`;
      if (profile === "expression-results") {
        const children = content.state.rootActivity.structure!.payload.activities as Node[];
        children[0] = { nodeId: "one", activityVersionId: versions.inline, inputs: [{ referenceKey: "Expression", value: { expressionType: "Object", value: 42 } }], outputs: [] };
        children[2] = { nodeId: "after", activityVersionId: versions.inline, outputs: [], inputs: [{ referenceKey: "Expression", value: { expressionType: "JavaScript", value: {
          language: "JavaScript", source: "args.prior + 1", resultType: { alias: "Object", collectionKind: "single" }, options: {}, capabilityProfile: "binding-readonly-v1",
          parameters: { prior: { kind: "ActivityResult", producerNodeId: "one", projectionKey: "$result", producerScopeId: "scope:root" } }
        } } }] };
        // The run reads the computed result from the workflow output Observed (#5647).
        children.push({ nodeId: "observed", activityVersionId: "elsa.intrinsic.set-output@1", outputs: [],
          intrinsic: { kind: "SetOutput", valueType: { alias: "Object", collectionKind: "Single" } },
          inputs: [{ referenceKey: "name", value: { expressionType: "Literal", value: "Observed" } },
            { referenceKey: "value", value: { expressionType: "ActivityResult", value: { producerNodeId: "after", projectionKey: "$result", isOptional: false } } }] } as Node);
        content.state.outputs = [{ referenceKey: "observed", name: "Observed", type: { alias: "Object", collectionKind: "Single" }, isNullable: true }];
        content.layout.push({ nodeId: "observed", x: 980, y: 100 });
      }
      let definitionId: string, draftId: string, baselineVersion: string | undefined;
      let before: unknown;
      let baselinePayload: unknown;
      if (host === "workflow") {
        const created = await createWorkflow(`Named blocks ${kind} ${info.project.name} ${Date.now()}`, content);
        ({ definitionId, draftId } = created);
        before = await runWorkflow(draftId);
      } else {
        const rootContract = await api<{ contract: { outcomes: { referenceKey: string; name: string; isEmitted: boolean }[] } }>(`/design/activities/versions/${versions[kind]}`);
        const done = rootContract.contract.outcomes.find(item => item.isEmitted && (item.name || item.referenceKey).toLowerCase() === "done");
        expect(done).toBeTruthy();
        const created = await api<{ definition: { definitionId: string }; draft: { draftId: string } }>("/design/activities/definitions", "POST", {
          category: "Qualification", displayName: `Named blocks ${kind} ${info.project.name} ${Date.now()}`, description: null,
          contract: { contractSchemaVersion: "1", inputs: [], outputs: [], outcomes: [{ referenceKey: "done", name: "Done", isEmitted: true }] },
          provider: { providerKey: "elsa.activity-graph", schemaVersion: "2", payload: { rootActivity: content.state.rootActivity, variables: [], outputMappings: [], outcomeMappings: terminal ? [] : [{ sourceOutcomeReferenceKey: done!.referenceKey, boundaryOutcomeReferenceKey: "done" }] } },
          layout: content.layout.map(record => { const { nodeId, ...data } = record as { nodeId: string }; return { nodeId, data }; }), activityPresentation: []
        });
        definitionId = created.definition.definitionId; activityIds.push(definitionId);
        const initial = await api<GraphDraft>(`/design/activities/drafts/${created.draft.draftId}`);
        baselineVersion = await publishActivity(initial, null);
        baselinePayload = (await api<{ provider: { payload: unknown } }>(`/design/activities/versions/${baselineVersion}`)).provider.payload;
        before = await runActivity(baselineVersion);
        const fresh = await api<GraphDraft>(`/design/activities/definitions/${definitionId}/drafts`, "POST", { sourceVersionId: baselineVersion });
        draftId = fresh.draftId;
      }
      const item = { host, kind, before, baselineVersion } as typeof proof[number]; proof.push(item);
      const route = host === "workflow"
        ? `/workflows/definitions?definition=${definitionId}`
        : `/workflows/activity-definitions?definition=${definitionId}&section=editor&draft=${draftId}`;
      await page.goto(studioBackendLink(page, route));
      await canvas();
      if (host === "workflow") {
        // Loading expands wire inputs. A normal save acknowledges their canonical form before the
        // preview freezes the source, including Object literals imported as raw JSON numbers.
        await page.getByRole("button", { name: "Save", exact: true }).click();
        await expect(page.locator(".wf-editor-save-status")).toHaveText("Saved");
      }
      await expect(row("one")).toBeVisible();
      if (host === "activity" && kind === "flowchart") await terminalAffordance();
      await row("one").click();
      if (kind === "sequence") await row("one").press("Shift+ArrowDown");
      else await row("two").click({ modifiers: [multipleKey] });
      await expect(page.locator('.wf-sequence-step[aria-pressed="true"], .react-flow__node[aria-pressed="true"]')).toHaveCount(2);
      await capture(page, info, `${host}-${kind}-selection`);
      // The command dialog is modal, so the editor's Undo is read before it opens.
      const undoButton = page.getByRole("button", { name: host === "workflow" ? "Undo" : "Undo Activity Graph edit", exact: true });
      const couldUndo = await undoButton.isEnabled();
      await chooseBlockCommand(page, "Extract block…");
      const dialog = page.getByRole("dialog", { name: "Extract named block", exact: true });
      await dialog.getByRole("textbox", { name: "Name", exact: true }).fill(name);
      await dialog.getByRole("textbox", { name: "Summary", exact: true }).fill("Grouped order steps");
      await dialog.getByRole("button", { name: "Preview change", exact: true }).click();
      await expect(dialog.getByRole("button", { name: "Apply change", exact: true })).toBeEnabled();
      await expect(dialog).toContainText(name);
      await capture(page, info, `${host}-${kind}-preview`);
      const beforeCancel = host === "workflow" ? await api(`/design/workflows/drafts/${draftId}`) : await api(`/design/activities/drafts/${draftId}`);
      await dialog.getByRole("button", { name: "Cancel", exact: true }).click();
      await expect(dialog).toBeHidden();
      await expect(blocksMenu(page)).toBeFocused();
      expect(host === "workflow" ? await api(`/design/workflows/drafts/${draftId}`) : await api(`/design/activities/drafts/${draftId}`)).toEqual(beforeCancel);
      expect(await undoButton.isEnabled()).toBe(couldUndo);
      await chooseBlockCommand(page, "Extract block…");
      await dialog.getByRole("textbox", { name: "Name", exact: true }).fill(name);
      await dialog.getByRole("textbox", { name: "Summary", exact: true }).fill("Grouped order steps");
      await dialog.getByRole("button", { name: "Preview change", exact: true }).click();
      await expect(dialog.getByRole("button", { name: "Apply change", exact: true })).toBeEnabled();
      await dialog.getByRole("button", { name: "Apply change", exact: true }).click(); await expect(dialog).toBeHidden();
      const workflowDraftPath = `/design/workflows/drafts/${draftId}`;
      const saved = () => host === "workflow" ? api<WorkflowDraft>(workflowDraftPath) : api<GraphDraft>(`/design/activities/drafts/${draftId}`);
      let persisted: Content | GraphDraft | undefined;
      await expect.poll(async () => { persisted = await saved(); return persisted.activityPresentation.some(value => value.displayName === name); }).toBe(true);
      const blockId = persisted!.activityPresentation.find(value => value.displayName === name)!.nodeId;
      item.blockId = blockId; item.saved = persisted;
      if (profile === "expression-results") {
        const draft = persisted as Content;
        // The kernel maps workflow variables only, so a root block's result is declared on the workflow (#6707).
        expect(draft.state.variables).toHaveLength(1);
        expect(draft.state.rootActivity.structure!.payload.variables ?? []).toHaveLength(0);
        const consumer = (draft.state.rootActivity.structure!.payload.activities as Node[]).find(node => node.nodeId === "after")!;
        const expression = (consumer.inputs[0] as { value: { value: { source: string; parameters: { prior: { kind: string } } } } }).value.value;
        expect(expression.source).toBe("args.prior + 1"); expect(expression.parameters.prior.kind).toBe("Variable");
      }
      await expect(row(blockId)).toBeVisible();
      await chooseBlockCommand(page, `Open ${name} (${profile === "expression-results" ? 3 : 2} steps)`);
      await expect(row("one")).toBeVisible(); await expect(page.locator(".wf-breadcrumb")).toContainText(name);
      if (terminal) await expect(row("complete")).toContainText("Ends reusable activity");
      await capture(page, info, `${host}-${kind}-nested`);
      await page.getByRole("button", { name: host === "workflow" ? "Undo" : "Undo Activity Graph edit", exact: true }).click();
      await expect(row(blockId)).toHaveCount(0);
      await expect.poll(async () => (await saved()).activityPresentation.some(value => value.nodeId === blockId)).toBe(false);
      // Undo takes the workflow-level result variable back with the block, and Redo restores it.
      if (profile === "expression-results") expect(((await saved()) as Content).state.variables ?? []).toHaveLength(0);
      await expect(page.locator('.wf-sequence-step[aria-pressed="true"], .react-flow__node[aria-pressed="true"]')).toHaveCount(2);
      await page.getByRole("button", { name: host === "workflow" ? "Redo" : "Redo Activity Graph edit", exact: true }).click();
      await expect(page.locator(".wf-breadcrumb")).toContainText(name);
      await expect.poll(async () => (await saved()).activityPresentation.some(value => value.nodeId === blockId)).toBe(true);
      if (profile === "expression-results") expect(((await saved()) as Content).state.variables).toHaveLength(1);
      await page.reload(); await canvas();
      await expect(row(blockId)).toBeVisible();
      await capture(page, info, `${host}-${kind}-reopened`);
      await expect.poll(async () => (await saved()).activityPresentation.some(value => value.nodeId === blockId && value.displayName === name)).toBe(true);
      if (kind === "sequence") {
        await row(blockId).click();
        await chooseBlockCommand(page, `Open ${name} (${profile === "expression-results" ? 3 : 2} steps)`);
        await showInspector();
        const displayName = page.getByRole("textbox", { name: "Display name", exact: true });
        name = `Renamed ${name}`;
        await displayName.fill(name); await displayName.press("Tab");
        await expect.poll(async () => (await saved()).activityPresentation.find(value => value.nodeId === blockId)?.displayName).toBe(name);
        await expect(page.locator(".wf-breadcrumb")).toContainText(name);
        await collapseInspector(); await row("one").click(); await showInspector();
        await displayName.fill("First packed step"); await displayName.press("Tab");
        await expect.poll(async () => (await saved()).activityPresentation.find(value => value.nodeId === "one")?.displayName).toBe("First packed step");
        await collapseInspector();
        await page.getByRole("button", { name: host === "workflow" ? "Undo" : "Undo Activity Graph edit", exact: true }).click();
        await expect.poll(async () => (await saved()).activityPresentation.find(value => value.nodeId === "one")?.displayName ?? null).toBe(null);
        await expect(page.locator(".wf-breadcrumb")).toContainText(name);
        await page.getByRole("button", { name: host === "workflow" ? "Redo" : "Redo Activity Graph edit", exact: true }).click();
        await expect.poll(async () => (await saved()).activityPresentation.find(value => value.nodeId === "one")?.displayName).toBe("First packed step");
        await page.locator(".wf-breadcrumb").getByRole("button", { name: "Root", exact: true }).click();
        await canvas(); await expect(row(blockId)).toBeVisible();
      }
      // Exercise blank creation repeatedly without concealing or moving existing Flowchart steps.
      const retainedLayout = structuredClone((await saved()).layout);
      const retainedIds = new Set(retainedLayout.map(value => (value as { nodeId: string }).nodeId));
      async function createEmptyNativeBlock(displayName: string) {
        await chooseBlockCommand(page, `Create ${kind === "sequence" ? "Sequence" : "Flowchart"} block`);
        const createDialog = page.getByRole("dialog", { name: `Create ${kind === "sequence" ? "Sequence" : "Flowchart"} block`, exact: true });
        await createDialog.getByRole("textbox", { name: "Name", exact: true }).fill(displayName);
        const chooseVersion = createDialog.getByRole("combobox");
        if (await chooseVersion.count()) await chooseVersion.selectOption(versions[kind]);
        await createDialog.getByRole("button", { name: "Preview change", exact: true }).click();
        await expect(createDialog.getByRole("button", { name: "Apply change", exact: true })).toBeEnabled();
        await createDialog.getByRole("button", { name: "Apply change", exact: true }).click();
        await expect(createDialog).toBeHidden();
        let blankId: string | undefined;
        await expect.poll(async () => { blankId = (await saved()).activityPresentation.find(value => value.displayName === displayName)?.nodeId; return !!blankId; }).toBe(true);
        await expect(row(blankId!)).toBeVisible();
        await expect(row(blankId!)).toHaveAttribute("aria-pressed", "true");
        expect((await saved()).layout.filter(value => retainedIds.has((value as { nodeId: string }).nodeId))).toEqual(retainedLayout);
        if (kind === "flowchart") {
          await page.getByRole("button", { name: "Fit View", exact: true }).click();
          const bounds = () => page.locator(".react-flow__node").evaluateAll(elements => elements.map(element => {
            const box = element.getBoundingClientRect();
            return { nodeId: element.getAttribute("data-id"), left: box.left, right: box.right, top: box.top, bottom: box.bottom, width: box.width, height: box.height };
          }).filter(box => box.width > 0 && box.height > 0));
          await expect.poll(async () => {
            const boxes = await bounds(), created = boxes.find(box => box.nodeId === blankId);
            return !!created && boxes.every(box => box.nodeId === blankId || created.right <= box.left || box.right <= created.left || created.bottom <= box.top || box.bottom <= created.top);
          }).toBe(true);
          creationProof.push({ host, kind, nodeId: blankId, bounds: await bounds(), existingLayoutPreserved: true });
        }
        return blankId!;
      }
      await row(blockId).click();
      const blankIds = [await createEmptyNativeBlock(`Empty ${host} ${kind}`)];
      await capture(page, info, `${host}-${kind}-created-empty`);
      if (kind === "flowchart") {
        blankIds.push(await createEmptyNativeBlock(`Second empty ${host} ${kind}`));
        await capture(page, info, `${host}-${kind}-created-repeat`);
      }
      const ungroup = page.getByRole("dialog", { name: "Ungroup block", exact: true });
      for (const blankId of [...blankIds].reverse()) {
        // Create already selects its result. For a remaining block, use the ordinary keyboard
        // selection path so a fitted diagram's corner controls do not become a forced click.
        if (await row(blankId).getAttribute("aria-pressed") !== "true") {
          await row(blankId).focus(); await row(blankId).press("Enter");
        }
        await expect(row(blankId)).toHaveAttribute("aria-pressed", "true");
        await chooseBlockCommand(page, "Ungroup…");
        await ungroup.getByRole("button", { name: "Preview change", exact: true }).click();
        await expect(ungroup.getByRole("button", { name: "Apply change", exact: true })).toBeEnabled();
        await ungroup.getByRole("button", { name: "Apply change", exact: true }).click();
        await expect(ungroup).toBeHidden(); await expect(row(blankId)).toHaveCount(0);
        await expect.poll(async () => (await saved()).activityPresentation.some(value => value.nodeId === blankId)).toBe(false);
      }
      await expect(row(blockId)).toBeVisible();
      await capture(page, info, `${host}-${kind}-empty-ungrouped`);
      await row(blockId).click();
      await chooseBlockCommand(page, "Ungroup…");
      const inverse = page.getByRole("dialog", { name: "Ungroup block", exact: true });
      await inverse.getByRole("button", { name: "Preview change", exact: true }).click();
      await expect(inverse.getByRole("button", { name: "Apply change", exact: true })).toBeEnabled();
      const applyUngroup = inverse.getByRole("button", { name: "Apply change", exact: true });
      let ungroupRevision: string | undefined;
      if (host === "workflow") {
        // The dialog closes on the local edit. Start the persisted readback after this edit's own autosave.
        const beforeUngroup = await api<WorkflowDraft>(workflowDraftPath);
        expect(beforeUngroup.authoringRevision).toBeTruthy();
        expect(beforeUngroup.activityPresentation.some(value => value.nodeId === blockId)).toBe(true);
        const [save] = await Promise.all([
          page.waitForResponse(response => {
            const request = response.request();
            if (request.method() !== "PUT" || response.url() !== `${backend}${workflowDraftPath}`) return false;
            const draft = request.postDataJSON() as Partial<Content> | null;
            return draft?.activityPresentation?.every(value => value.nodeId !== blockId) === true;
          }, { timeout: 30_000 }),
          applyUngroup.click()
        ]);
        expect(save.ok(), `Ungroup draft save returned ${save.status()}`).toBe(true);
        const acknowledged = await save.json() as WorkflowDraft;
        expect(acknowledged.id).toBe(draftId);
        expect(acknowledged.activityPresentation.some(value => value.nodeId === blockId)).toBe(false);
        expect(acknowledged.authoringRevision).toBeTruthy();
        expect(acknowledged.authoringRevision).not.toBe(beforeUngroup.authoringRevision);
        ungroupRevision = acknowledged.authoringRevision;
      } else {
        await applyUngroup.click();
      }
      await expect(inverse).toBeHidden(); await expect(row(blockId)).toHaveCount(0);
      await expect(row("one")).toBeVisible(); await expect(row(terminal ? "complete" : "two")).toBeVisible();
      await expect.poll(async () => {
        const draft = await saved();
        return {
          hasBlock: draft.activityPresentation.some(value => value.nodeId === blockId),
          revision: "authoringRevision" in draft ? draft.authoringRevision : undefined
        };
      }).toEqual({ hasBlock: false, revision: ungroupRevision });
      await capture(page, info, `${host}-${kind}-ungrouped`);
      await page.getByRole("button", { name: host === "workflow" ? "Undo" : "Undo Activity Graph edit", exact: true }).click();
      await expect(row(blockId)).toBeVisible();
      await expect.poll(async () => (await saved()).activityPresentation.some(value => value.nodeId === blockId)).toBe(true);
      if (host === "workflow") item.after = await runWorkflow(draftId);
      else {
        const current = await api<GraphDraft>(`/design/activities/drafts/${draftId}`);
        item.changedVersion = await publishActivity(current, baselineVersion!);
        item.after = await runActivity(item.changedVersion);
        const original = await api<{ provider: { payload: { rootActivity: Node } } }>(`/design/activities/versions/${baselineVersion}`);
        expect(original.provider.payload).toEqual(baselinePayload);
      }
      type Run = { activities: { fixtureNodeId: string; insideCall: boolean; activityType: string; status: string; startedAt?: string | null }[] };
      const writeLine = "Elsa.WriteLine", completeType = "Elsa.Complete";
      // Inside a reusable activity call the steps are known by type only (#6704): its Write Lines that started, and its Complete.
      const startedLines = (run: Run) => run.activities.filter(value => value.insideCall && value.activityType === writeLine && value.startedAt != null);
      const completes = (run: Run) => run.activities.filter(value => value.insideCall && value.activityType === completeType);
      if (!terminal) for (const run of [item.before, item.after] as Run[]) {
        if (host === "workflow") for (const id of ["one", "two", "after"]) {
          const matched = run.activities.filter(value => value.fixtureNodeId === id);
          expect(matched).toHaveLength(1); expect(matched[0].status).toBe("Completed");
        } else expect(startedLines(run).map(value => value.status)).toEqual(["Completed", "Completed", "Completed"]);
        if (host === "activity") expect(run.activities.filter(value => value.fixtureNodeId === "caller-after").map(value => value.status)).toEqual(["Completed"]);
      }
      // The terminal inspection node is never reached.
      if (host === "activity" && kind === "flowchart") for (const run of [item.before, item.after] as Run[]) expect(completes(run)).toHaveLength(0);
      // The two terminal runs must prove an actual nearest graph exit and absence of the otherwise ordered trailing step:
      // the first Write Line ran, the Complete ended the reusable graph, and the trailing Write Line never started. Their
      // full execution records are retained for independent inspection.
      if (terminal) for (const run of [item.before, item.after] as Run[]) {
        // The graph has two Write Lines. A step that never started has no execution record, so exactly one Write Line
        // execution inside the call, started and completed, shows the trailing one never ran.
        expect(run.activities.filter(value => value.insideCall && value.activityType === writeLine).map(value => value.status)).toEqual(["Completed"]);
        expect(startedLines(run)).toHaveLength(1);
        expect(completes(run).map(value => value.status)).toEqual(["Completed"]);
        expect(run.activities.filter(value => value.fixtureNodeId === "caller-after").map(value => value.status)).toEqual(["Completed"]);
      }
      let currentDraftName: string | undefined;
      if (host === "workflow") {
        // The supported read-only editor is a captured Test Run snapshot, not a version URL.
        await page.getByRole("button", { name: "Save", exact: true }).click();
        await expect(page.locator(".wf-editor-save-status")).toHaveText("Saved");
        await page.getByRole("button", { name: "Test Run", exact: true }).click();
        const update = page.getByRole("button", { name: "Update test", exact: true });
        if (await update.isVisible()) await update.click();
        await page.getByRole("button", { name: "Start Test Run", exact: true }).click();
        const runtime = page.getByRole("region", { name: "Test run summary", exact: true });
        // The runtime card leads with the run's status and its outcome sentence.
        await expect(runtime.getByText("Workflow execution completed.", { exact: true })).toBeVisible({ timeout: 25_000 });
        await runtime.getByRole("button", { name: "Technical details", exact: true }).click();
        const snapshotRunId = await runtime.locator('[aria-label^="Run ID: "]').getAttribute("title");
        // A Test Run is isolated from production runs: it lives in its TestRun scope until the scope's ExpiresAt
        // (WorkflowTestStart), and the instances API does not delete it.
        expect(snapshotRunId).toBeTruthy(); testRunIds.push(snapshotRunId!);
        await page.getByRole("group", { name: "Execution controls", exact: true }).getByRole("button", { name: "Return to editing", exact: true }).click();
        await collapseInspector(); await row(blockId).click(); await showInspector();
        currentDraftName = `Current draft ${name}`;
        const input = page.getByRole("textbox", { name: "Display name", exact: true });
        await input.fill(currentDraftName); await input.press("Tab");
        await expect.poll(async () => (await saved()).activityPresentation.find(value => value.nodeId === blockId)?.displayName).toBe(currentDraftName);
        await page.getByRole("tab", { name: "Runtime", exact: true }).click();
        await page.getByRole("button", { name: "Inspect captured snapshot", exact: true }).click();
        await expect(page.getByRole("group", { name: "Execution controls", exact: true })).toContainText("Captured snapshot · read only");
      } else await page.goto(studioBackendLink(page, `/workflows/activity-definitions?definition=${definitionId}&section=editor&draft=${draftId}`));
      await canvas(); await expect(row(blockId)).toBeVisible();
      await expectBlockCommandsDisabled(page, ["Create Sequence block", "Create Flowchart block", "Extract block…", "Ungroup…"]);
      if (host === "activity" && kind === "flowchart") {
        await terminalAffordance();
        await capture(page, info, `${host}-${kind}-terminal-readonly`);
      }
      await collapseInspector(); await row(blockId).click(); await collapseInspector();
      await chooseBlockCommand(page, `Open ${name} (${profile === "expression-results" ? 3 : 2} steps)`);
      await expect(row("one")).toBeVisible(); await expect(page.locator(".wf-breadcrumb")).toContainText(name);
      if (terminal) await expect(row("complete")).toContainText("Ends reusable activity");
      await capture(page, info, `${host}-${kind}-readonly`);
      if (currentDraftName) expect((await saved()).activityPresentation.find(value => value.nodeId === blockId)?.displayName).toBe(currentDraftName);
    }
    if (profile === "commands") {
      // Complete is legal only in reusable bodies. The Workflow editor still renders an invalid
      // authored placement unambiguously, and its normal promotion gate must retain that refusal.
      const invalid = await createWorkflow(`Owned Workflow Complete refusal ${info.project.name}`, body("flowchart", false, true));
      await page.goto(studioBackendLink(page, `/workflows/definitions?definition=${invalid.definitionId}`)); await canvas();
      await terminalAffordance();
      const refused = await page.request.post(`${backend}/design/workflows/drafts/${invalid.draftId}/promote`, { data: { operationKey: crypto.randomUUID() } });
      expect(refused.status()).toBe(409);
      const problem = await refused.json() as { errors: Record<string, string[]> };
      expect(problem.errors["terminal-inspection"]).toHaveLength(1);
      expect(problem.errors["terminal-inspection"][0]).toContain("only be placed inside a reusable activity");
      terminalRefusalProof = { definitionId: invalid.definitionId, draftId: invalid.draftId, status: refused.status(), problem };
      await capture(page, info, "workflow-terminal-refusal");
    }
  } catch (error) { failures.push(error); } finally {
    const cleanup: { kind: string; id: string; status: string }[] = [];
    for (const [kind, ids, prefix] of [["run", runIds, "/runtime/workflows/instances"], ["workflow", workflowIds, "/design/workflows/definitions"]] as const) for (const id of ids) {
      try { await api(`${prefix}/${id}`, "DELETE"); cleanup.push({ kind, id, status: "deleted" }); }
      catch (error) { failures.push(error); cleanup.push({ kind, id, status: "failed" }); }
    }
    await info.attach("named-blocks-proof.json", { body: JSON.stringify({ sourceSha: process.env.UX_SOURCE_SHA, proof, creationProof, terminalRefusalProof, cleanup, disposableActivityDefinitionIds: activityIds, expiringTestRunIds: testRunIds }, null, 2), contentType: "application/json" });
  }
  if (failures.length === 1) throw failures[0];
  if (failures.length) throw new AggregateError(failures, "Named-block journey or owned fixture cleanup failed");
}
