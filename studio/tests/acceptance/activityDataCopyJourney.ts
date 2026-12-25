import { execFileSync } from "node:child_process";
import { readFileSync } from "node:fs";
import { resolve } from "node:path";
import { expect, type Page, type TestInfo } from "@playwright/test";
import { activityDataSupport, attachActivityDataJson, wireIdentity, type Binding, type Capture, type Created, type Node, type State, resolvedFeatureClosure, optionalBackendFeatures, type FeatureFact } from "./activityDataJourneySupport";
import { studioBackendLink } from "./studioBackendLink";
import { executeWorkflow } from "./executeWorkflow.mjs";

type Execution = { authoredActivityId: string; activityExecutionId: string; status: string };
type CopyReceipt = { definitionId: string; operation: string; before: unknown; after: unknown; producerId?: string; consumerId: string };
type CopyNavigation = { definitionId: string; role: "whole" | "member"; stage: "copied" | "reopened";
  consumerId: string; producerId: string; selectedNodeId: string | null };

/** A run can also own a host that serves only a part of the API. That host has a store of its own. */
const mainHostData = () => resolve(process.env.UX_ACCEPTANCE_OWNED_ROOT!, "workbench");

/** Copy operations use the product's native actions. Setup is disposable; API reads are independent identity/runtime oracles. */
export async function activityDataCopyJourney(page: Page, info: TestInfo, capture: Capture,
  registerCleanup: (cleanup: () => Promise<void>) => void, mode: "pairs" | "sequence-pairs" | "scopes" | "external") {
  info.setTimeout(300_000);
  const s = await activityDataSupport(page, info, registerCleanup);
  const receipts: CopyReceipt[] = [], runtime: unknown[] = [], boundaries: unknown[] = [];
  const navigations: CopyNavigation[] = [];
  const sequencePairs = mode === "sequence-pairs";
  const servedAssets: { url: string; sha256: string }[] = [], assetReads: Promise<void>[] = [];
  const manifestPath = process.env.UX_WORKFLOW_ASSET_MANIFEST;
  if (!manifestPath) throw new Error("Run through tools/ux-acceptance/run.py to provide the workflow asset manifest.");
  const { workflowSourceAssets: builtAssets, copyImplementationAssets } = JSON.parse(readFileSync(manifestPath, "utf8")) as {
    workflowSourceAssets: Record<string, string>;
    copyImplementationAssets: Record<string, { sha256: string; sources: string[] }>;
  };
  page.on("response", response => {
    if (response.request().resourceType() === "script" && response.ok()) assetReads.push((async () => {
      const hash = await crypto.subtle.digest("SHA-256", new Uint8Array(await response.body()));
      servedAssets.push({ url: response.url(), sha256: [...new Uint8Array(hash)].map(value => value.toString(16).padStart(2, "0")).join("") });
    })());
  });
  registerCleanup(async () => {
    await Promise.all(assetReads);
    const studioOrigin = new URL(page.url()).origin;
    const matched = servedAssets.filter(asset => {
      const url = new URL(asset.url);
      return url.origin === studioOrigin && copyImplementationAssets[url.pathname]?.sha256 === asset.sha256;
    });
    await attachActivityDataJson(info, "activity-data-copy-proof.json", {
      sourceSha: process.env.UX_SOURCE_SHA, studioSha: process.env.UX_STUDIO_SOURCE_SHA,
      composition: process.env.UX_ACTIVITY_DATA_COMPOSITION ?? "normal", mode, receipts, runtime, boundaries, navigations,
      builtAssets, copyImplementationAssets, servedAssets, studioOrigin, matchingSourceAssets: matched
    });
    expect(Object.keys(copyImplementationAssets).length, "Actual normal chunks containing the reviewed copy sources").toBeGreaterThan(0);
    for (const [path, owner] of Object.entries(copyImplementationAssets))
      expect(matched.some(asset => new URL(asset.url).pathname === path && asset.sha256 === owner.sha256), `Browser fetched current copy implementation ${path}`).toBe(true);
  });
  const echoVersion = await s.version("Fixture.EchoValue");
  const customerVersion = await s.version("Fixture.GetCustomer");
  // A non-trigger String producer: a copied whole-value reference must be able to run outside a start position.
  const echo = (): Node => ({ nodeId: "producer", activityVersionId: echoVersion, inputs: [{ referenceKey: "Value", value: { expressionType: "Literal", value: "00:00:01" } }], outputs: [] });
  // Consumers are Observe Text, which returns its Text input: a run shows what a copy received through a workflow output.
  const observeVersion = (await s.observer()).activityVersionId;
  const consumerLeaf = (): Node => ({ ...s.line(), activityVersionId: observeVersion });
  const member: Binding = { expressionType: "ActivityResultMember", value: { producerNodeId: "producer", projectionKey: "Customer", isOptional: false, memberPath: ["customerId"] } };
  const whole: Binding = { expressionType: "ActivityResult", value: { producerNodeId: "producer", projectionKey: "Result", isOptional: false } };
  const nodes = (node: Node): Node[] => [node, ...(node.structure?.payload.activities ?? []).flatMap(nodes),
    ...((node.structure?.payload.cases ?? []) as { activity: Node | null }[]).flatMap(item => item.activity ? nodes(item.activity) : []),
    ...(node.structure?.kind === "elsa.if.structure" ? [node.structure.payload.then, node.structure.payload.else].flatMap(branch => branch ? nodes(branch as Node) : []) : [])];
  const canonicalLeaf = (value: Node): Node => ({ ...value, structure: null });
  const savedNodes = async (created: Created) => nodes((await s.saved(created)).state.rootActivity);
  const input = (node: Node) => node.inputs.find(item => item.referenceKey === "text")?.value;
  const node = (id: string) => page.locator(`.wf-sequence-step[data-id="${id}"],.wf-canvas .react-flow__node[data-id="${id}"]`).first();
  async function waitCount(created: Created, expected: number) {
    await expect.poll(async () => (await savedNodes(created)).length, { timeout: 30_000 }).toBe(expected);
  }
  async function codeReopen(created: Created, consumerId: string, visibleNodeId = "producer") {
    const before = (await s.saved(created)).state;
    await s.canvas(); await page.getByRole("tab", { name: "Code", exact: true }).click();
    const code = page.getByRole("textbox", { name: "Workflow JSON", exact: true });
    const apply = page.locator(".wf-code-view").getByRole("button", { name: "Apply", exact: true });
    await expect(code).toBeVisible();
    // The editor can receive its first keys before it is ready; the whitespace edit is in once Apply enables.
    await expect(async () => {
      await code.press("ControlOrMeta+End"); await code.press("Enter");
      await expect(apply).toBeEnabled({ timeout: 2_000 });
    }).toPass({ timeout: 30_000 });
    await apply.click();
    await page.getByRole("tab", { name: "Designer", exact: true }).click();
    await expect.poll(async () => wireIdentity((await s.saved(created)).state)).toBe(wireIdentity(before));
    await s.settleContext(); await page.reload(); await expect(node(visibleNodeId)).toBeAttached();
    await s.select(consumerId);
    expect((await s.saved(created)).state).toEqual(before);
  }
  // The kernel host keeps no activity input values (#5647). Before publishing, follow each consumer with a Set Output that
  // hands its result to a workflow output, as an author would, and reopen the editor on that document.
  async function observe(created: Created, consumers: Record<string, string>) {
    await s.settleContext();
    const draft = await s.saved(created);
    const state = structuredClone(draft.state);
    const declared = state.outputs as { name: string }[];
    const containing = (container: Node, id: string): Node | undefined => {
      const children = nodes(container).filter(child => child !== container);
      return container.structure?.payload.activities?.some(child => child.nodeId === id) ? container : children.map(child => containing(child, id)).find(Boolean);
    };
    for (const [consumerId, output] of Object.entries(consumers)) {
      const setOutput = { nodeId: `observe-${consumerId}`, activityVersionId: "elsa.intrinsic.set-output@1", outputs: [],
        intrinsic: { kind: "SetOutput", valueType: { alias: "String", collectionKind: "Single" } },
        inputs: [{ referenceKey: "name", value: { expressionType: "Literal", value: output } },
          { referenceKey: "value", value: { expressionType: "ActivityResult", value: { producerNodeId: consumerId, projectionKey: "Result", isOptional: false } } }] } as unknown as Node;
      const payload = containing(state.rootActivity, consumerId)!.structure!.payload as { activities: Node[]; connections?: unknown[] };
      payload.activities.splice(payload.activities.findIndex(child => child.nodeId === consumerId) + 1, 0, setOutput);
      payload.connections?.push({ id: `edge-observe-${consumerId}`, source: { nodeId: consumerId, port: "Done" }, target: { nodeId: setOutput.nodeId } });
      declared.splice(0, declared.length, ...declared.filter(item => item.name !== output),
        { referenceKey: output.toLowerCase(), name: output, type: { alias: "String", collectionKind: "Single" }, isNullable: true } as never);
    }
    await s.api(`/design/workflows/drafts/${created.draftId}`, "PUT", { ...draft, state });
    // A copy may have removed the seeded consumer, and a copied one may sit inside a collapsed container: the reopened
    // editor waits for the top-level activity that holds the first observed consumer.
    const [first] = Object.keys(consumers);
    const top = state.rootActivity.structure!.payload.activities!.find(child => nodes(child).some(item => item.nodeId === first))!;
    await s.settleContext(); await page.reload(); await expect(node(top.nodeId)).toBeAttached();
    await expect(page.getByText("Autosaving...", { exact: true })).toHaveCount(0, { timeout: 30_000 });
  }
  async function outputs(instance: string) {
    return (await s.api<{ outputs: Record<string, { value: unknown; isRedacted: boolean }> }>(instance)).outputs;
  }
  async function publishRun(created: Created, consumerId: string, producerId: string | undefined, expected: string, originalNeverRuns = false, more: Record<string, string> = {}) {
    await observe(created, { [consumerId]: "Observed", ...more });
    const before = (await s.saved(created)).state;
    await page.getByRole("button", { name: "Review & publish", exact: true }).click();
    const review = page.getByRole("dialog", { name: "Publish workflow", exact: true });
    await expect(review.getByRole("button", { name: "Publish", exact: true })).toBeEnabled({ timeout: 60_000 });
    await review.getByRole("button", { name: "Publish", exact: true }).click();
    const published = page.getByRole("dialog", { name: "Published", exact: true });
    await expect(published).toBeVisible({ timeout: 60_000 }); await published.getByRole("button", { name: "Close", exact: true }).click();
    const slots = await s.api<{ items: { slotName: string; activeActivationId: string }[] }>(`/runtime/workflows/activation-slots/${created.definition.id}`);
    const activation = slots.items.find(slot => slot.slotName === "default")!.activeActivationId;
    const publication = await s.api<{ artifactId: string; sourceReferenceId: string }>(`/publishing/publications/${activation}`);
    const run = await executeWorkflow<{ workflowExecutionId: string }>((p, d) => page.request.fetch(`${process.env.ELSA_WORKBENCH_URL}${p}`, { method: "POST", data: d }), `/runtime/workflows/executables/${publication.artifactId}/execute`, { inputs: {}, sourceReferenceId: publication.sourceReferenceId });
    const instance = `/runtime/workflows/instances/${run.workflowExecutionId}`;
    await expect.poll(() => s.runStatus(run.workflowExecutionId), { timeout: 60_000 }).toBe("Completed");
    const executions = (await s.api<{ items: { execution: Execution }[] }>(`${instance}/activity-executions`)).items.map(item => item.execution);
    const consumer = executions.find(item => item.authoredActivityId === consumerId)!;
    expect(consumer?.status).toBe("Completed");
    if (producerId) expect(executions.filter(item => item.authoredActivityId === producerId)).toEqual([expect.objectContaining({ status: "Completed" })]);
    if (originalNeverRuns) expect(executions.filter(item => item.authoredActivityId === "producer")).toEqual([]);
    const observed = (await outputs(instance)).Observed; expect(observed, "The finished run's Observed output").toBeTruthy();
    expect(observed.isRedacted).toBe(false); expect(String(observed.value)).toBe(expected);
    runtime.push({ definitionId: created.definition.id, workflowExecutionId: run.workflowExecutionId, consumerId, producerId, originalNeverRuns, expected,
      committed: String(observed.value), readFrom: "workflow output Observed", executions });
    expect((await s.saved(created)).state).toEqual(before);
  }
  // #4693: a member reference card shows its type line when its own details answer arrives. Capture each
  // copy only once that line is shown, so the copy is compared with its original on equal terms.
  const typeLine = page.locator(".wf-data-reference .wf-data-chooser-note");
  async function captureReference(role: "whole" | "member", name: string, copy = true) {
    if (role === "member") {
      // The card must be the copy's own, never a previous selection's.
      if (copy) await expect(s.reference()).toContainText("(copy", { timeout: 30_000 });
      await expect(typeLine).toHaveText(["String"], { timeout: 30_000 });
    }
    await capture(page, info, name);
  }
  async function duplicateSelected() {
    if (sequencePairs) {
      await node("consumer").press("ControlOrMeta+d");
      return;
    }
    // Right click preserves the real Flowchart multi-selection and opens the existing native action.
    await node("producer").click({ button: "right" });
    const menu = page.getByRole("menu", { name: "Activity actions", exact: true });
    await expect(menu).toBeVisible(); await menu.getByRole("menuitem", { name: /Duplicate/ }).click();
  }
  async function selectPair() {
    await s.canvas();
    const selected = page.locator(sequencePairs ? '.wf-sequence-step[aria-pressed="true"]' : ".wf-canvas .react-flow__node.selected");
    const isSelected = (nodeId: string) => sequencePairs
      ? expect(node(nodeId)).toHaveAttribute("aria-pressed", "true")
      : expect(node(nodeId)).toHaveClass(/(^|\s)selected(\s|$)/);
    // Extend the selection only once the first pick has rendered: a modifier key read against the earlier selection
    // (after Undo and Redo, the duplicated consumer) extends that one instead.
    if (sequencePairs) await node("producer").press("Enter"); else await node("producer").click();
    await isSelected("producer"); await expect(selected).toHaveCount(1);
    if (sequencePairs) await node("consumer").press("ControlOrMeta+Enter"); else await node("consumer").click({ modifiers: ["ControlOrMeta"] });
    await expect(selected).toHaveCount(2); await isSelected("producer"); await isSelected("consumer");
  }
  async function navigateSequenceSource(created: Created, role: "whole" | "member", stage: "copied" | "reopened", consumerId: string, producerId: string) {
    await s.select(consumerId);
    await page.locator(".wf-data-reference").getByRole("button", role === "whole" ? { name: /^Go to / } : { name: "Go to", exact: true }).click();
    const selected = page.locator('.wf-sequence-step[aria-pressed="true"]');
    await expect(selected).toHaveCount(1);
    await expect(selected).toHaveAttribute("data-id", producerId);
    await expect(page.locator(".wf-inspector-context")).toContainText(producerId);
    navigations.push({ definitionId: created.definition.id, role, stage, consumerId, producerId, selectedNodeId: await selected.getAttribute("data-id") });
  }

  /** Selects one Sequence step on the canvas (inspector folded away on narrow screens) and centres it in view. */
  async function showSequence(nodeId: string) {
    await s.canvas(); await node(nodeId).press("Enter");
    await expect(page.locator('.wf-sequence-step[aria-pressed="true"]')).toHaveCount(1);
    await expect(node(nodeId)).toHaveAttribute("aria-pressed", "true");
    // Centre it so paste and redo frame alike, and nothing overlaid (such as the validation footer) covers it.
    await node(nodeId).evaluate(step => step.scrollIntoView({ block: "center" }));
    await expect(node(nodeId)).toBeInViewport();
    await expect.poll(() => node(nodeId).evaluate(step => {
      const box = step.getBoundingClientRect();
      return step.contains(document.elementFromPoint(box.x + box.width / 2, box.y + box.height / 2));
    }), { message: "Selected Sequence is uncovered" }).toBe(true);
  }

  if (mode === "pairs" || sequencePairs) {
    for (const role of ["whole", "member"] as const) {
      const producer: Node = role === "whole" ? echo() : { nodeId: "producer", activityVersionId: customerVersion, inputs: [], outputs: [] };
      const created = await s.seed(`copy ${sequencePairs ? "sequence" : "flowchart"} ${role}`,
        s.root(sequencePairs ? [canonicalLeaf(producer), canonicalLeaf(consumerLeaf())] : [producer, consumerLeaf()], sequencePairs ? "sequence" : "flowchart"));
      await s.settleContext(); await s.open(created); await s.trigger().click();
      const projection = role === "whole" ? "Result" : "Customer";
      await s.chooser().getByRole("option").filter({ has: page.locator(".wf-data-chooser-option-label", { hasText: new RegExp(`› ${projection}$`) }) }).click();
      if (role === "member") await s.commit(created, member, () => s.chooser().getByRole("option", { name: /^customerId/ }).click());
      else {
        await expect(s.chooser()).toHaveCount(0);
        await expect.poll(() => s.stored(created)).toEqual(whole);
      }
      await captureReference(role, `${role}-original`, false);
      const before = await s.saved(created);
      await selectPair(); await duplicateSelected(); await waitCount(created, 5);
      const duplicated = await savedNodes(created);
      const duplicatedConsumer = duplicated.slice(3).find(item => item.activityVersionId === observeVersion)!;
      const duplicatedProducer = duplicated.slice(3).find(item => item.activityVersionId === producer.activityVersionId)!;
      const expected = { ...(role === "whole" ? whole : member), value: { ...((role === "whole" ? whole : member).value as object), producerNodeId: duplicatedProducer.nodeId } };
      expect(input(duplicatedConsumer)).toEqual(expected);
      receipts.push({ definitionId: created.definition.id, operation: `duplicate-${role}`, before: before.state, after: (await s.saved(created)).state,
        producerId: duplicatedProducer.nodeId, consumerId: duplicatedConsumer.nodeId });
      await s.select(duplicatedConsumer.nodeId); await expect(s.reference()).toContainText("(copy)");
      await captureReference(role, `${role}-duplicated`);
      await page.getByRole("button", { name: "Undo", exact: true }).click(); await waitCount(created, 3);
      expect((await s.saved(created)).state).toEqual(before.state);
      await page.getByRole("button", { name: "Redo", exact: true }).click(); await waitCount(created, 5);
      expect((await savedNodes(created)).find(item => item.nodeId === duplicatedConsumer.nodeId)).toEqual(duplicatedConsumer);
      const beforePaste = (await s.saved(created)).state;
      await selectPair(); await node("consumer").press("ControlOrMeta+c");
      if (sequencePairs) await expect(page.locator(".wf-editor-save-status")).toContainText("Copied 2 activities.");
      await node("consumer").press("ControlOrMeta+v");
      await waitCount(created, 7);
      const pasted = (await savedNodes(created)).slice(5);
      const pastedProducer = pasted.find(item => item.activityVersionId === producer.activityVersionId)!;
      const pastedConsumer = pasted.find(item => item.activityVersionId === observeVersion)!;
      expect(input(pastedConsumer)).toEqual({ ...expected, value: { ...(expected.value as object), producerNodeId: pastedProducer.nodeId } });
      receipts.push({ definitionId: created.definition.id, operation: `paste-${role}`, before: sequencePairs ? beforePaste : duplicated, after: (await s.saved(created)).state,
        producerId: pastedProducer.nodeId, consumerId: pastedConsumer.nodeId });
      const afterPaste = (await s.saved(created)).state;
      await s.select(pastedConsumer.nodeId); await captureReference(role, `${role}-pasted`);
      await page.getByRole("button", { name: "Undo", exact: true }).click(); await waitCount(created, 5);
      expect((await s.saved(created)).state).toEqual(beforePaste); await capture(page, info, `${role}-paste-undo`);
      await page.getByRole("button", { name: "Redo", exact: true }).click(); await waitCount(created, 7);
      expect((await s.saved(created)).state).toEqual(afterPaste);
      // Two pastes in quick succession are two Undo steps.
      await node("consumer").focus(); await page.keyboard.down("ControlOrMeta");
      await page.keyboard.press("v"); await page.keyboard.press("v"); await page.keyboard.up("ControlOrMeta"); await waitCount(created, 11);
      await capture(page, info, `${role}-two-pastes`);
      await page.getByRole("button", { name: "Undo", exact: true }).click(); await waitCount(created, 9);
      await capture(page, info, `${role}-two-pastes-undo-one`);
      await page.getByRole("button", { name: "Undo", exact: true }).click(); await waitCount(created, 7);
      expect((await s.saved(created)).state).toEqual(afterPaste); await s.select(pastedConsumer.nodeId);
      if (!sequencePairs) {
        // So are two deletions. The canvas selects the next activity after the first one.
        await node(pastedConsumer.nodeId).focus();
        await page.keyboard.press("Backspace"); await page.keyboard.press("Backspace"); await waitCount(created, 5);
        await capture(page, info, `${role}-two-deletes`);
        await page.getByRole("button", { name: "Undo", exact: true }).click(); await waitCount(created, 6);
        await capture(page, info, `${role}-two-deletes-undo-one`);
        await page.getByRole("button", { name: "Undo", exact: true }).click(); await waitCount(created, 7);
        expect((await s.saved(created)).state).toEqual(afterPaste); await s.select(pastedConsumer.nodeId);
      }
      await captureReference(role, `${role}-paste-redo`);
      if (sequencePairs) {
        await navigateSequenceSource(created, role, "copied", pastedConsumer.nodeId, pastedProducer.nodeId);
        await capture(page, info, `${role}-copied-source`);
        await codeReopen(created, pastedConsumer.nodeId, pastedProducer.nodeId);
        await captureReference(role, `${role}-reopened`);
        await navigateSequenceSource(created, role, "reopened", pastedConsumer.nodeId, pastedProducer.nodeId);
        await capture(page, info, `${role}-reopened-source`);
        if (role === "member") {
          const viewport = page.viewportSize()!; await page.setViewportSize({ width: 320, height: 900 }); await s.select(pastedConsumer.nodeId);
          await captureReference("member", "copy-reference-320"); await page.setViewportSize(viewport);
        }
        await publishRun(created, pastedConsumer.nodeId, pastedProducer.nodeId, role === "whole" ? "00:00:01" : "cust-1042");
        await s.select(pastedConsumer.nodeId); await captureReference(role, `${role}-runtime`);
        continue;
      }
      await page.locator(".wf-data-reference").getByRole("button", role === "whole" ? { name: /^Go to / } : { name: "Go to", exact: true }).click();
      await expect(page.locator(".wf-inspector-context")).toContainText(pastedProducer.nodeId);
      // Keep the original and duplicate pairs structurally reachable inside an untaken branch.
      // Only control-flow containment/connections change; the six saved leaf objects stay identical.
      const ifVersion = await s.version("Elsa.If");
      const controlDraft = await s.saved(created);
      const leafIds = new Set(nodes(controlDraft.state.rootActivity).filter(item => item.nodeId !== "root").map(item => item.nodeId));
      const leafDigest = (state: State) => wireIdentity(nodes(state.rootActivity).filter(item => leafIds.has(item.nodeId)).sort((a, b) => a.nodeId.localeCompare(b.nodeId)));
      const beforeRouting = leafDigest(controlDraft.state);
      const inactive = s.root(controlDraft.state.rootActivity.structure!.payload.activities.filter(item =>
        item.nodeId !== pastedProducer.nodeId && item.nodeId !== pastedConsumer.nodeId));
      inactive.nodeId = "inactive-copy-branch";
      const guard = { nodeId: "inactive-copy-guard", activityVersionId: ifVersion,
        inputs: [{ referenceKey: "Condition", value: { expressionType: "Literal", value: false } }], outputs: [],
        structure: { kind: "elsa.if.structure", schemaVersion: "1.0.0", payload: { then: inactive, else: null } } } as unknown as Node;
      controlDraft.state.rootActivity.structure!.payload.activities = [pastedProducer, pastedConsumer, guard];
      controlDraft.state.rootActivity.structure!.payload.connections = [
        { id: "copied-producer-consumer", source: { nodeId: pastedProducer.nodeId, port: "Done" }, target: { nodeId: pastedConsumer.nodeId } },
        { id: "copied-consumer-guard", source: { nodeId: pastedConsumer.nodeId, port: "Done" }, target: { nodeId: guard.nodeId } }
      ];
      // Keep a valid different start so Code Apply cannot perform the UI transition for us.
      controlDraft.state.rootActivity.structure!.payload.startNodeId = guard.nodeId;
      expect(leafDigest(controlDraft.state)).toBe(beforeRouting);
      await s.canvas(); await page.getByRole("tab", { name: "Code", exact: true }).click();
      const controlCode = page.getByRole("textbox", { name: "Workflow JSON", exact: true });
      await controlCode.fill(JSON.stringify({ state: controlDraft.state, layout: controlDraft.layout, activityPresentation: controlDraft.activityPresentation }, null, 2));
      await page.locator(".wf-code-view").getByRole("button", { name: "Apply", exact: true }).click();
      await page.getByRole("tab", { name: "Designer", exact: true }).click();
      await expect.poll(async () => leafDigest((await s.saved(created)).state)).toBe(beforeRouting);
      await expect.poll(async () => (await s.saved(created)).state.rootActivity.structure!.payload.startNodeId).toBe(guard.nodeId);
      await s.select(pastedProducer.nodeId);
      await page.getByRole("button", { name: "Set as start node", exact: true }).click();
      await expect.poll(async () => (await s.saved(created)).state.rootActivity.structure!.payload.startNodeId).toBe(pastedProducer.nodeId);
      await capture(page, info, `${role}-copied-start`);
      await codeReopen(created, pastedConsumer.nodeId, pastedProducer.nodeId); await captureReference(role, `${role}-reopened`);
      if (role === "member") {
        const viewport = page.viewportSize()!; await page.setViewportSize({ width: 320, height: 900 }); await s.select(pastedConsumer.nodeId);
        await captureReference("member", "copy-reference-320"); await page.setViewportSize(viewport);
      }
      await publishRun(created, pastedConsumer.nodeId, pastedProducer.nodeId, role === "whole" ? "00:00:01" : "cust-1042", true);
      await s.select(pastedConsumer.nodeId); await captureReference(role, `${role}-runtime`);
    }
    return;
  }

  if (mode === "scopes") {
    // Payload is a workflow variable. Copying the Sequence keeps references to it pointing at the workflow, not at the copy. Its
    // member names hold no dot and none is empty: the kernel's Native paths split on '.' and refuse such a member. Owner
    // decision: https://github.com/elsa-workflows/elsa-foundation/issues/6692#issuecomment-7528305004
    const variable = { referenceKey: "payload", name: "Payload", type: { alias: "Object", collectionKind: "Single" }, storageDriverType: "elsa.json",
      default: { expressionType: "Object", value: JSON.stringify({ customer: { id: "scope-copy-id" }, enabled: true }) } };
    const consumer = canonicalLeaf(consumerLeaf()); consumer.inputs = [{ referenceKey: "text", value: { expressionType: "VariableMember", value: { referenceKey: "payload", declaringScopeId: "workflow", memberPath: ["customer", "id"] } } }];
    const portable = canonicalLeaf(consumerLeaf()); portable.nodeId = "portable";
    const portableValue = { language: "JavaScript", source: 'args.customer.customerId', resultType: { alias: "String", collectionKind: "Single" },
      parameters: { customer: { kind: "ActivityResult", producerNodeId: "producer", projectionKey: "Customer", isOptional: false } }, options: {}, capabilityProfile: "binding-readonly-v1" };
    portable.inputs = [{ referenceKey: "text", value: { expressionType: "JavaScript", value: portableValue } }];
    const switchVersion = await s.version("Elsa.Switch");
    const caseActivity = canonicalLeaf(s.line()); caseActivity.nodeId = "case-consumer";
    caseActivity.inputs = [{ referenceKey: "text", value: { expressionType: "Literal", value: "switch-copy-value" } }];
    const switchNode = { nodeId: "switch", activityVersionId: switchVersion, inputs: [], outputs: [], structure: {
      kind: "elsa.switch.structure", schemaVersion: "2.0.0", payload: { cases: [{ caseId: "copy-case", match: "Approved", activity: caseActivity,
        condition: { referenceKey: "Case:copy-case:Condition", value: { expressionType: "VariableMember", value: {
          referenceKey: "payload", declaringScopeId: "workflow", memberPath: ["enabled"] } } } }], default: null } } } as unknown as Node;
    const group = s.root([canonicalLeaf({ nodeId: "producer", activityVersionId: customerVersion, inputs: [], outputs: [] }), consumer, portable, switchNode], "sequence"); group.nodeId = "group";
    const outer = s.root([group], "sequence");
    const created = await s.seed("copy nested scope and portable", outer, [], [variable]);
    await s.settleContext(); await page.goto(studioBackendLink(page, `/workflows/definitions?definition=${created.definition.id}`)); await expect(node("group")).toBeAttached();
    const beforeDuplicate = (await s.saved(created)).state;
    await s.select("group"); await s.canvas(); await node("group").press("ControlOrMeta+d");
    await waitCount(created, 13);
    const duplicatedState = (await s.saved(created)).state;
    const duplicatedGroup = duplicatedState.rootActivity.structure!.payload.activities[1];
    receipts.push({ definitionId: created.definition.id, operation: "duplicate-sequence-scope-portable", before: beforeDuplicate,
      after: duplicatedState, producerId: duplicatedGroup.structure!.payload.activities[0].nodeId, consumerId: duplicatedGroup.structure!.payload.activities[1].nodeId });
    await page.getByRole("button", { name: "Undo", exact: true }).click(); await waitCount(created, 7);
    expect((await s.saved(created)).state).toEqual(beforeDuplicate);
    await page.getByRole("button", { name: "Redo", exact: true }).click(); await waitCount(created, 13);
    expect((await s.saved(created)).state).toEqual(duplicatedState);
    await s.select("group"); await s.canvas(); await node("group").press("ControlOrMeta+c"); await node("group").press("ControlOrMeta+v");
    await waitCount(created, 19);
    const pastedState = (await s.saved(created)).state;
    const copiedGroup = pastedState.rootActivity.structure!.payload.activities[2];
    await showSequence(copiedGroup.nodeId); await capture(page, info, "scope-pasted");
    await page.getByRole("button", { name: "Undo", exact: true }).click(); await waitCount(created, 13);
    expect((await s.saved(created)).state).toEqual(duplicatedState);
    // The paste is gone: the last remaining Sequence is the duplicate, with nothing after it.
    await expect(node(copiedGroup.nodeId)).toHaveCount(0); await showSequence(duplicatedGroup.nodeId);
    await capture(page, info, "scope-paste-undo");
    await page.getByRole("button", { name: "Redo", exact: true }).click(); await waitCount(created, 19);
    expect((await s.saved(created)).state).toEqual(pastedState); await showSequence(copiedGroup.nodeId);
    await capture(page, info, "scope-paste-redo");
    const [copiedProducer, copiedConsumer, copiedPortable, copiedSwitch] = copiedGroup.structure!.payload.activities;
    const copiedCase = (copiedSwitch.structure!.payload.cases as { activity: Node; condition: { value: Binding } }[])[0];
    expect(copiedCase.activity.nodeId).not.toBe("case-consumer");
    expect(copiedCase.condition.value).toEqual({ expressionType: "VariableMember", value: { referenceKey: "payload", declaringScopeId: "workflow", memberPath: ["enabled"] } });
    expect(input(copiedConsumer)).toEqual({ expressionType: "VariableMember", value: { referenceKey: "payload", declaringScopeId: "workflow", memberPath: ["customer", "id"] } });
    expect(input(copiedPortable)).toEqual({ expressionType: "JavaScript", value: { ...portableValue, parameters: { customer: { ...portableValue.parameters.customer, producerNodeId: copiedProducer.nodeId } } } });
    receipts.push({ definitionId: created.definition.id, operation: "paste-sequence-scope-portable", before: duplicatedState, after: (await s.saved(created)).state,
      producerId: copiedProducer.nodeId, consumerId: copiedConsumer.nodeId });
    await codeReopen(created, copiedGroup.nodeId, "group");
    await s.canvas(); await node(copiedGroup.nodeId).locator("..").getByRole("button", { name: /^Open Activities/ }).click();
    await s.select(copiedConsumer.nodeId); await expect(s.reference()).toContainText("Payload (Workflow) › customer › id");
    await capture(page, info, "scope-copied-reference");
    // The case condition lives in the Slots tab; the Inputs tab only points there.
    const sections = page.getByLabel("Activity inspector sections", { exact: true });
    await s.select(copiedSwitch.nodeId); await sections.getByRole("tab", { name: "Slots", exact: true }).click();
    const condition = page.locator(".wf-slot-list .wf-data-reference-source");
    await expect(condition).toContainText("Payload"); await expect(condition).toContainText("enabled");
    // The copied condition still reads the workflow's Payload, named with its scope.
    await expect(condition).toContainText("Payload (Workflow)");
    await condition.scrollIntoViewIfNeeded(); await capture(page, info, "switch-copied-condition");
    await sections.getByRole("tab", { name: "Inputs", exact: true }).click();
    // The preserved body reads args.customer. Beside a canvas, keep its remapped producer, the copied Get Customer,
    // in view; narrow layouts cannot show the canvas beside the inspector, so give the inspector the full width.
    await s.select(copiedPortable.nodeId);
    const source = page.locator(".wf-inspector-content .studio-code-editor-preview code");
    await expect(source).toHaveText("args.customer.customerId");
    const narrow = page.viewportSize()!.width <= 600;
    if (narrow) await page.getByRole("button", { name: "Maximize inspector panel", exact: true }).click();
    else { await node(copiedProducer.nodeId).scrollIntoViewIfNeeded(); await expect(node(copiedProducer.nodeId)).toBeInViewport(); }
    await expect.poll(() => source.evaluate(code => code.scrollWidth <= code.clientWidth), { message: "Portable source is not truncated" }).toBe(true);
    await capture(page, info, "portable-copied-preserved");
    if (narrow) await page.getByRole("button", { name: "Restore inspector panel", exact: true }).click();
    const minimal = process.env.UX_ACTIVITY_DATA_COMPOSITION === "minimal";
    if (minimal) {
      const descriptors = await s.api<{ items: { type: string }[] }>("/expressions/descriptors");
      const features = (await s.api<{ features: FeatureFact[] }>("/modularity/features")).features;
      const mandatoryClosure = resolvedFeatureClosure(features);
      expect(mandatoryClosure.filter(id => optionalBackendFeatures.includes(id))).toEqual([]);
      expect(descriptors.items.some(item => /JavaScript|Liquid/i.test(item.type))).toBe(false);
      boundaries.push({ kind: "missing-language", bodyPreservedWithRemappedIdentity: true, descriptors, features, mandatoryClosure,
        execution: "unverified: JavaScript runtime is deliberately absent; imported body remains canonical" });
    } else {
      await publishRun(created, copiedConsumer.nodeId, copiedProducer.nodeId, "scope-copy-id", false, { [copiedPortable.nodeId]: "Portable" });
      // The same real run must also execute the copied portable consumer with its remapped producer.
      const run = runtime.at(-1) as { workflowExecutionId: string; executions: Execution[]; portable?: unknown };
      const portableExecution = run.executions.find(item => item.authoredActivityId === copiedPortable.nodeId)!;
      expect(portableExecution.status).toBe("Completed");
      const portableOutput = (await outputs(`/runtime/workflows/instances/${run.workflowExecutionId}`)).Portable;
      expect(portableOutput, "The finished run's Portable output").toBeTruthy(); expect(String(portableOutput.value)).toBe("cust-1042");
      run.portable = { consumerId: copiedPortable.nodeId, expected: "cust-1042", committed: String(portableOutput.value), readFrom: "workflow output Portable" };
      expect(run.executions.find(item => item.authoredActivityId === copiedCase.activity.nodeId)?.status).toBe("Completed");
    }
    return;
  }

  // Consumer-only references retain valid or invalid external identity. This does not enable cross-resource transfer.
  for (const valid of [true, false]) {
    const consumer = consumerLeaf(); const selected = valid ? whole : { ...whole, value: { ...(whole.value as object), producerNodeId: "missing-producer" } };
    consumer.inputs = [{ referenceKey: "text", value: selected }];
    const root = s.root(valid ? [echo(), consumer] : [consumer]); root.nodeId = `external-${info.project.name}-${Date.now()}`;
    const created = await s.seed(`consumer-only ${valid}`, root);
    await s.settleContext(); await s.open(created); await capture(page, info, valid ? "external-valid-original" : "external-invalid-original");
    await s.canvas(); await node("consumer").press("ControlOrMeta+d");
    await waitCount(created, valid ? 4 : 3);
    const copiedConsumer = (await s.saved(created)).state.rootActivity.structure!.payload.activities.at(-1)!;
    expect(input(copiedConsumer)).toEqual(selected); await s.select(copiedConsumer.nodeId);
    receipts.push({ definitionId: created.definition.id, operation: valid ? "consumer-only-valid" : "consumer-only-invalid", before: root,
      after: (await s.saved(created)).state, consumerId: copiedConsumer.nodeId });
    await capture(page, info, valid ? "external-valid-copy" : "external-invalid-copy");
    if (valid) {
      // Copy while the source is still editable, and observe the native clipboard status.
      await s.select("consumer"); await s.canvas(); await node("consumer").press("ControlOrMeta+c");
      await expect(page.locator(".wf-editor-save-status")).toContainText("Copied 1 activity.");
      const sourceUrl = page.url();
      await publishRun(created, copiedConsumer.nodeId, "producer", "00:00:01");
      const publishedStores = JSON.parse(execFileSync("python3", [resolve("../e2e-tests/activity-data-selection/publication_snapshot.py"),
        mainHostData(), created.definition.id, root.nodeId, "--require-published"], { encoding: "utf8" }));
      boundaries.push({ kind: "published-store-positive-control", definitionId: created.definition.id, rootNodeId: root.nodeId, stores: publishedStores });
      const destination = await s.seed("resource-local same IDs", s.root([echo(), consumerLeaf()]));
      await s.settleContext(); await s.open(destination); const before = (await s.saved(destination)).state;
      await s.canvas(); await node("consumer").press("ControlOrMeta+v");
      expect((await s.saved(destination)).state).toEqual(before);
      await expect(page.locator(".wf-sequence-step")).toHaveCount(2);
      // The refusal is announced in the editor's polite status region as a warning, whole at every width (#4694).
      const refusal = page.locator(".wf-editor-save-status[role=status]");
      await expect(refusal).toHaveText("Can't paste an activity from another workflow yet.");
      await expect(refusal).toHaveAttribute("data-attention", "true");
      await expect.poll(() => refusal.locator("span").evaluate(text => text.scrollWidth <= text.clientWidth),
        { message: "The refusal is not truncated" }).toBe(true);
      boundaries.push({ kind: "resource-local", source: created.definition.id, destination: destination.definition.id,
        sameIds: ["producer", "consumer"], clipboardCleared: true, crossResourceTransfer: "future T034/T035 obligation" });
      await capture(page, info, "foreign-resource-clipboard-cleared");
      // A desktop window can be any width: the warning stays whole and the action group stays reachable.
      const viewport = page.viewportSize()!;
      if (viewport.width > 1100) {
        for (const width of [1280, 1150, 1024, 768]) {
          await page.setViewportSize({ width, height: viewport.height });
          await expect.poll(() => refusal.locator("span").evaluate(text => text.scrollWidth <= text.clientWidth),
            { message: `The refusal is not truncated at ${width}px` }).toBe(true);
          await expect(page.getByRole("button", { name: "More workflow actions", exact: true })).toBeInViewport({ ratio: 1 });
          await capture(page, info, `foreign-resource-refusal-${width}`);
        }
        await page.setViewportSize(viewport);
      }
      // A tab opened after the copy explains a refused paste too: the tabs of one browser share the record of the last
      // copy (#6382). The new tab shares this page's sign-in and storage and starts with an empty session. Opened on another
      // workflow it names the workflow; opened on the source workflow it names the browser tabs. A page error in it fails the step.
      const pasteInNewTab = async (url: string, expected: string, target: Created, name: string) => {
        const tab = await page.context().newPage();
        const errors: string[] = [];
        tab.on("pageerror", error => errors.push(error.message));
        try {
          await tab.setViewportSize(viewport);
          await tab.goto(url);
          const consumer = tab.locator('.wf-sequence-step[data-id="consumer"],.wf-canvas .react-flow__node[data-id="consumer"]').first();
          await expect(consumer).toBeAttached();
          await expect(tab.getByText("Autosaving...", { exact: true })).toHaveCount(0, { timeout: 30_000 });
          if (viewport.width <= 600) for (const label of ["Collapse inspector panel", "Collapse activities panel"]) {
            const collapse = tab.getByRole("button", { name: label, exact: true });
            if (await collapse.isVisible()) await collapse.click({ timeout: 5_000 }).catch(async error => { if (await collapse.isVisible()) throw error; });
          }
          const unchanged = (await s.saved(target)).state;
          await consumer.press("ControlOrMeta+v");
          const refused = tab.locator(".wf-editor-save-status[role=status]");
          await expect(refused).toHaveText(expected);
          await expect(refused).toHaveAttribute("data-attention", "true");
          await expect.poll(() => refused.locator("span").evaluate(text => text.scrollWidth <= text.clientWidth),
            { message: `${name}: the refusal is not truncated` }).toBe(true);
          expect((await s.saved(target)).state).toEqual(unchanged);
          await capture(tab, info, name);
        } finally {
          await tab.close();
        }
        expect(errors, `page errors in the new tab for ${name}`).toEqual([]);
      };
      await pasteInNewTab(page.url(), "Can't paste an activity from another workflow yet.", destination, "foreign-resource-refusal-new-tab");
      await pasteInNewTab(sourceUrl, "Can't paste across browser tabs. Copy the activity here.", created, "source-refusal-new-tab");
      // "Duplicate tab" starts a page with a copy of this tab's session, tab ID included. The duplicate claims the ID, this
      // tab answers, and the duplicate takes a new one, so its copy reads here as another tab's copy (#6382).
      const tabIdKey = "elsa.studio.activityClipboard.tabId";
      const sharedTabId = await page.evaluate(key => sessionStorage.getItem(key), tabIdKey);
      expect(sharedTabId, "this tab has a clipboard tab ID").toBeTruthy();
      const destinationUrl = page.url();
      // The original shows the definitions list when it is duplicated, so no editor is loaded in it. Studio's tab module
      // still answers the duplicate's claim (#6404).
      await s.settleContext(); await page.goto(studioBackendLink(page, "/workflows/definitions"));
      await expect(page.getByRole("button", { name: "New workflow", exact: true }).first()).toBeVisible();
      const duplicate = await page.context().newPage();
      const duplicateErrors: string[] = [];
      duplicate.on("pageerror", error => duplicateErrors.push(error.message));
      try {
        await duplicate.addInitScript(([key, id]) => sessionStorage.setItem(key, id), [tabIdKey, sharedTabId!] as const);
        await duplicate.setViewportSize(viewport);
        await duplicate.goto(sourceUrl);
        const duplicateConsumer = duplicate.locator('.wf-sequence-step[data-id="consumer"],.wf-canvas .react-flow__node[data-id="consumer"]').first();
        await expect(duplicateConsumer).toBeAttached();
        await expect(duplicate.getByText("Autosaving...", { exact: true })).toHaveCount(0, { timeout: 30_000 });
        await expect.poll(() => duplicate.evaluate(key => sessionStorage.getItem(key), tabIdKey), { message: "the duplicate takes its own tab ID" })
          .not.toBe(sharedTabId);
        if (viewport.width <= 600) for (const label of ["Collapse inspector panel", "Collapse activities panel"]) {
          const collapse = duplicate.getByRole("button", { name: label, exact: true });
          if (await collapse.isVisible()) await collapse.click({ timeout: 5_000 }).catch(async error => { if (await collapse.isVisible()) throw error; });
        }
        await duplicateConsumer.press("Enter");
        await duplicateConsumer.press("ControlOrMeta+c");
        await expect(duplicate.locator(".wf-editor-save-status")).toHaveText("Copied 1 activity.");
      } finally {
        await duplicate.close();
      }
      expect(duplicateErrors, "page errors in the duplicated tab").toEqual([]);
      await s.settleContext(); await page.goto(sourceUrl);
      await expect(node("consumer")).toBeAttached();
      await expect(page.getByText("Autosaving...", { exact: true })).toHaveCount(0, { timeout: 30_000 });
      expect(await page.evaluate(key => sessionStorage.getItem(key), tabIdKey), "a reload keeps this tab's ID").toBe(sharedTabId);
      const sourceBefore = (await s.saved(created)).state;
      await s.canvas(); await node("consumer").press("ControlOrMeta+v");
      const duplicateRefusal = page.locator(".wf-editor-save-status[role=status]");
      await expect(duplicateRefusal).toHaveText("Can't paste across browser tabs. Copy the activity here.");
      await expect(duplicateRefusal).toHaveAttribute("data-attention", "true");
      expect((await s.saved(created)).state).toEqual(sourceBefore);
      await capture(page, info, "duplicate-tab-refusal");
      // The latest copy wins (#6404): this tab copies here, another tab then copies in another workflow, and this tab's
      // older copy no longer pastes; the refusal names the newer copy's workflow.
      await s.select("consumer"); await s.canvas(); await node("consumer").press("ControlOrMeta+c");
      await expect(page.locator(".wf-editor-save-status")).toHaveText("Copied 1 activity.");
      const newer = await page.context().newPage();
      const newerErrors: string[] = [];
      newer.on("pageerror", error => newerErrors.push(error.message));
      try {
        await newer.setViewportSize(viewport);
        await newer.goto(destinationUrl);
        const newerConsumer = newer.locator('.wf-sequence-step[data-id="consumer"],.wf-canvas .react-flow__node[data-id="consumer"]').first();
        await expect(newerConsumer).toBeAttached();
        await expect(newer.getByText("Autosaving...", { exact: true })).toHaveCount(0, { timeout: 30_000 });
        if (viewport.width <= 600) for (const label of ["Collapse inspector panel", "Collapse activities panel"]) {
          const collapse = newer.getByRole("button", { name: label, exact: true });
          if (await collapse.isVisible()) await collapse.click({ timeout: 5_000 }).catch(async error => { if (await collapse.isVisible()) throw error; });
        }
        await newerConsumer.press("Enter");
        await newerConsumer.press("ControlOrMeta+c");
        await expect(newer.locator(".wf-editor-save-status")).toHaveText("Copied 1 activity.");
      } finally {
        await newer.close();
      }
      expect(newerErrors, "page errors in the tab that copied later").toEqual([]);
      const sourceBeforeLatest = (await s.saved(created)).state;
      await s.canvas(); await node("consumer").press("ControlOrMeta+v");
      await expect(duplicateRefusal).toHaveText("Can't paste an activity from another workflow yet.");
      await expect(duplicateRefusal).toHaveAttribute("data-attention", "true");
      expect((await s.saved(created)).state).toEqual(sourceBeforeLatest);
      await capture(page, info, "latest-copy-wins-refusal");
    } else {
      await expect(page.locator(".wf-data-reference-problem")).toContainText("Replace it or clear it");
      const snapshot = () => JSON.parse(execFileSync("python3", [resolve("../e2e-tests/activity-data-selection/publication_snapshot.py"),
        mainHostData(), created.definition.id, root.nodeId], { encoding: "utf8" }));
      const before = snapshot();
      await page.getByRole("button", { name: "Review & publish", exact: true }).click();
      await expect(page.getByRole("alert").filter({ hasText: "Could not prepare a trustworthy publication review" }))
        .toContainText("No version was promoted or published");
      await expect(page.getByRole("dialog", { name: "Publish workflow", exact: true })).toHaveCount(0);
      const current = await s.saved(created);
      const refused = await page.request.post(process.env.ELSA_WORKBENCH_URL + "/publishing/workflows/preflight", {
        data: { definitionId: created.definition.id, state: current.state, layout: current.layout, slotName: "default", action: "replace" }
      });
      const refusal = { status: refused.status(), body: await refused.text() };
      expect(refused.ok(), refusal.body).toBe(false); expect(refusal.body).toMatch(/producer|ValueFlow/i);
      const after = snapshot(); expect(after).toEqual(before);
      boundaries.push({ kind: "invalid-publication-no-write", definitionId: created.definition.id, before, after,
        reference: input(copiedConsumer), refusal, gate: "actual publication review refuses before opening a dialog or promotion/publication" });
      await capture(page, info, "invalid-publication-refused");
      const viewport = page.viewportSize()!; await page.setViewportSize({ width: 320, height: 900 }); await s.select(copiedConsumer.nodeId);
      await capture(page, info, "invalid-reference-320"); await page.setViewportSize(viewport);
    }
  }
}
