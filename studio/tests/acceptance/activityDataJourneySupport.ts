import { writeFileSync } from "node:fs";
import { expect, type Locator, type Page, type Request, type TestInfo } from "@playwright/test";
import type { ExpressionDescriptorsResponse } from "../../src/essentials/Elsa.Studio.Workflows/Client/src/workflowTypes";
import { createActivityDataResponseCollector } from "./activityDataResponseCollector.mjs";
import { studioBackendLink } from "./studioBackendLink";
import { runStatus } from "./runStatus";
import { executeWorkflow } from "./executeWorkflow.mjs";

export type Capture = (page: Page, info: TestInfo, name: string) => Promise<void>;
export type Binding = { expressionType: string; value: unknown };
export type Node = { nodeId: string; activityVersionId: string; inputs: { referenceKey: string; value: Binding; conversion?: unknown; autoEvaluate?: boolean }[]; outputs: unknown[];
  intrinsic?: unknown;
  structure?: { kind: string; schemaVersion: string; payload: { activities: Node[]; variables?: unknown[]; [key: string]: unknown } } | null };
export type State = { rootActivity: Node; variables: unknown[]; inputs: unknown[]; outputs: unknown[] };
export type Created = { definition: { id: string }; draftId: string };
type Draft = { state: State; layout: unknown; activityPresentation: unknown };
export type Context = { request: { definitionId: string; nodeId: string; inputKey: string; documentRevision: string; expectedSnapshotHash?: string;
  query?: { source?: Binding; parameterSource?: unknown; expressionType?: string; memberPath?: string[] }; snapshot: State };
  response: { state: string; documentRevision: string; snapshotHash?: string;
    analysis?: { memberReadsEnabled?: boolean; expressionParametersEnabled?: boolean; expressionType?: string;
      sources: { binding: Binding | null; shape?: { state: string; kind: string }; parameterSource?: unknown; parameterPath?: string[] }[] } } };
type Execution = { activityExecutionId: string; authoredActivityId: string; status: string };

export function wireIdentity(value: unknown): string {
  return JSON.stringify(value, (_key, item) => item && typeof item === "object" && !Array.isArray(item)
    ? Object.fromEntries(Object.entries(item).sort(([a], [b]) => a.localeCompare(b))) : item);
}

/** Match the fresh admission call, never the post-edit provenance read that it triggers. */
export function findActivityDataAdmission(contexts: Context[], before: Context["request"], expected: Binding): Context | undefined {
  const memberPath = (expected.value as { memberPath?: string[] }).memberPath;
  return contexts.find(item => (item.response.state === "supported" || item.response.state === "empty") &&
    item.request.definitionId === before.definitionId && item.request.nodeId === before.nodeId && item.request.inputKey === before.inputKey &&
    item.request.documentRevision === before.documentRevision && item.response.documentRevision === before.documentRevision &&
    wireIdentity(item.request.snapshot) === wireIdentity(before.snapshot) && !!item.request.query?.source &&
    wireIdentity(item.request.query.memberPath) === wireIdentity(memberPath) &&
    !!item.response.analysis?.sources.some(source => wireIdentity(source.binding) === wireIdentity(expected)));
}

export type FeatureFact = { id: string; enabled: boolean; runtimeAvailable: boolean; dependencies: { id: string; optional: boolean }[] };
export const optionalBackendFeatures = ["HttpJavaScript", "JavaScriptActivities", "JavaScriptEndpoints", "JavaScriptExpressions",
  "JavaScriptJintEngine", "JavaScriptWorkflowsDesign", "Liquid"];

/** The live catalog's enabled bit is requested state. Dependencies come from resolved runtime descriptors. */
export function resolvedFeatureClosure(features: FeatureFact[]): string[] {
  const byId = new Map(features.map(feature => [feature.id, feature]));
  if (!features.length || byId.size !== features.length) throw new Error("Missing or ambiguous live feature catalog");
  for (const id of ["WorkflowsPublishingApi", "WorkflowDesignValidations"])
    if (!byId.get(id)?.enabled || !byId.get(id)?.runtimeAvailable) throw new Error(`Required rooted feature unavailable: ${id}`);
  const reached = new Set<string>();
  function visit(id: string) {
    if (reached.has(id)) return;
    const feature = byId.get(id);
    if (!feature?.runtimeAvailable || !Array.isArray(feature.dependencies)) throw new Error(`Required feature graph unresolved: ${id}`);
    reached.add(id);
    for (const dependency of feature.dependencies) {
      if (typeof dependency.id !== "string" || typeof dependency.optional !== "boolean") throw new Error("Malformed feature dependency");
      if (!dependency.optional) visit(dependency.id);
    }
  }
  for (const feature of features) if (feature.enabled) visit(feature.id);
  return [...reached].sort();
}

export async function attachActivityDataJson(info: TestInfo, name: string, value: unknown) {
  const path = info.outputPath(name);
  writeFileSync(path, JSON.stringify(value, null, 2));
  await info.attach(name, { path, contentType: "application/json" });
}

const binding = (draft: Draft): Binding | null => draft.state.rootActivity.structure!.payload.activities
  .find(node => node.nodeId === "consumer")!.inputs.find(input => input.referenceKey === "text")?.value ?? null;

function expressionSource(input: Binding | null) {
  const value = input?.value;
  return typeof value === "string" ? value : (value as { source?: string } | null | undefined)?.source;
}

/** A matching save only signals when to read. The independent read must fit the same five seconds. */
export async function confirmDraftExpressionEdit(page: Pick<Page, "waitForResponse">, draftUrl: string,
  syntax: string, expected: string, edit: () => Promise<void>, read: (timeout: number) => Promise<Binding | null>) {
  const budgetMs = 5_000;
  const deadline = performance.now() + budgetMs;
  await Promise.all([
    page.waitForResponse(response => {
      if (response.url() !== draftUrl || !response.ok() || response.request().method() !== "PUT") return false;
      try {
        const body = response.request().postDataJSON() as Draft;
        const input = binding(body);
        return input?.expressionType === syntax && expressionSource(input) === expected;
      } catch { return false; } // A save without the exact draft input cannot confirm this edit.
    }, { timeout: budgetMs }),
    edit()
  ]);
  const remaining = Math.floor(deadline - performance.now());
  expect(remaining, "Time left for the independent draft read").toBeGreaterThan(0);
  const stored = await read(remaining);
  expect(performance.now(), "The independent draft read completed within five seconds").toBeLessThan(deadline);
  expect(stored?.expressionType).toBe(syntax);
  expect(expressionSource(stored)).toBe(expected);
  return stored;
}

/** Real composed-host support. Setup uses REST; every authored selection is made through Studio, from an observed offer. */
export async function activityDataSupport(page: Page, info: TestInfo, registerCleanup: (cleanup: () => Promise<void>) => void) {
  const base = process.env.ELSA_WORKBENCH_URL!;
  expect(base, "Owned Workbench URL").toBeTruthy();
  const composition = process.env.UX_ACTIVITY_DATA_COMPOSITION ?? "normal";
  const contexts: Context[] = [], scripts: string[] = [], definitions: string[] = [];
  const selections: { definitionId: string; binding: Binding; offered: Binding; admission: Context; before: Context["request"] }[] = [];
  const runtime: { definitionId: string; workflowExecutionId: string; expected: string; committed: string; consumer: Execution; producers: Execution[]; readFrom: string }[] = [];
  const observations: string[] = [];
  const transportControls: { kind: "cancelled" | "cancelled-context-response"; request: unknown; failure: string }[] = [];
  const contextResponses = createActivityDataResponseCollector(`${base}/design/workflows/activity-data/context`, contexts, transportControls);
  let compositionObservation: { features: FeatureFact[]; mandatoryClosure: string[]; expressionTypes: string[]; syntaxChoices: string[] } | undefined;
  let writes = 0;
  const contextUrl = (url: string) => url.includes("/design/workflows/activity-data/context");
  const contextRequests = new Set<Request>();
  page.on("requestfailed", request => { contextRequests.delete(request); contextResponses.requestFailed(request); });
  page.on("requestfinished", request => { contextRequests.delete(request); });
  page.on("response", response => {
    if (contextUrl(response.url()) && response.ok()) {
      contextResponses.observe(response);
    }
  });
  page.on("request", request => {
    if (contextUrl(request.url())) contextRequests.add(request);
    if (request.resourceType() === "script") scripts.push(request.url());
    if (request.method() === "PUT" && /\/design\/workflows\/drafts\//.test(request.url())) writes++;
  });
  async function api<T>(path: string, method = "GET", data?: unknown, timeout?: number): Promise<T> {
    const response = await page.request.fetch(base + path, { method, data, timeout });
    const text = await response.text();
    expect(response.ok(), `${method} ${path}: ${response.status()} ${text}`).toBe(true);
    return text ? JSON.parse(text) as T : undefined as T;
  }
  // Registered before setup: failures and stock-timeout exits still attach partial observations and delete owned definitions.
  registerCleanup(async () => {
    const failures: unknown[] = [], cleanup: { id: string; status: string }[] = [];
    try { await contextResponses.settle(); } catch (error) { failures.push(error); }
    for (const id of definitions) {
      try { await api(`/design/workflows/definitions/${id}`, "DELETE", undefined, 15_000); cleanup.push({ id, status: "deleted" }); }
      catch (error) { failures.push(error); cleanup.push({ id, status: "failed" }); }
    }
    await attachActivityDataJson(info, "activity-data-proof.json", { sourceSha: process.env.UX_SOURCE_SHA,
      composition, contexts, selections, runtime, observations, scripts, cleanup, compositionObservation, transportControls });
    if (failures.length) throw new AggregateError(failures, "Owned activity-data cleanup or evidence collection failed");
  });
  await api("/_elsa/identity/login", "POST", { username: "admin", password: "Password123!" });
  async function version(key: string) {
    const result = await api<{ items: { definition: { activityTypeKey: string; headVersionId: string } }[] }>(`/design/activities/definitions?search=${encodeURIComponent(key)}`);
    const entry = result.items.find(item => item.definition.activityTypeKey === key);
    expect(entry, key).toBeTruthy(); return entry!.definition.headVersionId;
  }
  const [sequenceVersion, flowchartVersion, lineVersion] = await Promise.all([
    version("Elsa.Sequence"), version("Elsa.Flowchart"),
    version("Elsa.WriteLine")
  ]);
  const line = (): Node => ({ nodeId: "consumer", activityVersionId: lineVersion, inputs: [], outputs: [] });
  // The kernel host keeps no activity input values, so a run is read back through a workflow output: the fixture's
  // Observe Text consumer returns its Text input, and a Set Output after it hands that result to the output Observed.
  const observedDefinitions = new Set<string>();
  async function observer(): Promise<Node> {
    return { nodeId: "consumer", activityVersionId: await version("Fixture.ObserveText"), inputs: [], outputs: [] };
  }
  const observed = (): Node => ({ nodeId: "observed", activityVersionId: "elsa.intrinsic.set-output@1", outputs: [],
    intrinsic: { kind: "SetOutput", valueType: { alias: "String", collectionKind: "Single" } },
    inputs: [{ referenceKey: "name", value: { expressionType: "Literal", value: "Observed" } },
      { referenceKey: "value", value: { expressionType: "ActivityResult", value: { producerNodeId: "consumer", projectionKey: "Result", isOptional: false } } }] });
  const observedOutput = { referenceKey: "observed", name: "Observed", type: { alias: "String", collectionKind: "Single" }, isNullable: true };
  const root = (activities: Node[], kind = "sequence", variables: unknown[] = []): Node => ({ nodeId: "root",
    activityVersionId: kind === "sequence" ? sequenceVersion : flowchartVersion, inputs: [], outputs: [],
    structure: { kind: `elsa.${kind}.structure`, schemaVersion: "1.0.0", payload: kind === "sequence" ? { activities, variables } : {
      activities, startNodeId: activities[0].nodeId, nodeMetadata: {}, connectionMetadata: {},
      connections: activities.slice(1).map((activity, index) => ({ id: `edge-${index}`, source: { nodeId: activities[index].nodeId, port: "Done" }, target: { nodeId: activity.nodeId } }))
    } } });
  // Every seed is the editable draft a person starts from: its consumer input is often left for the journey to bind.
  // Submit validates before it creates a version (#2792) and refuses such a draft, and no journey needs that version.
  async function seed(name: string, rootActivity: Node, inputs: unknown[] = [], variables: unknown[] = [], outputs: unknown[] = []) {
    const displayName = `Activity data ${name} ${info.project.name} ${Date.now()}`;
    const state = { rootActivity, inputs, variables, outputs };
    const result = await api<{ definition: Created["definition"]; draft: { id: string } }>("/design/workflows/definitions", "POST", {
      name: displayName, initialState: state, layout: [], activityPresentation: []
    });
    const created: Created = { definition: result.definition, draftId: result.draft.id };
    definitions.push(created.definition.id);
    if (rootActivity.structure?.payload.activities.some(node => node.nodeId === "observed")) observedDefinitions.add(created.definition.id);
    return created;
  }
  const draftPath = (created: Created) => `/design/workflows/drafts/${created.draftId}`;
  const saved = (created: Created, timeout?: number) => api<Draft>(draftPath(created), "GET", undefined, timeout);
  async function stored(created: Created, timeout?: number) { return binding(await saved(created, timeout)); }
  const confirmExpressionEdit = (created: Created, syntax: string, expected: string, edit: () => Promise<void>) =>
    confirmDraftExpressionEdit(page, base + draftPath(created), syntax, expected, edit, timeout => stored(created, timeout));
  async function canvas() {
    if (page.viewportSize()!.width <= 600) {
      // At phone width an open inspector is a sheet over the canvas (#4779); leave it before reaching for a node.
      const back = page.getByRole("button", { name: "Back to canvas", exact: true });
      if (await back.isVisible()) {
        await back.click();
        // Back to canvas moves focus to the canvas selection in the next animation frame (GraphAuthoringWorkbench). A key
        // pressed on another node before that frame lands on the selection instead, so let the frame pass.
        await page.evaluate(() => new Promise(resolve => requestAnimationFrame(() => resolve(null))));
      }
      for (const name of ["Collapse inspector panel", "Collapse activities panel"]) {
        const collapse = page.getByRole("button", { name, exact: true });
        // A narrowing layout can collapse the panel itself between the check and the click; then nothing is left to do.
        if (await collapse.isVisible()) await collapse.click({ timeout: 5_000 }).catch(async error => { if (await collapse.isVisible()) throw error; });
      }
    }
  }
  async function select(nodeId = "consumer") {
    // A press on a node while the canvas still settles (a phone inspector sheet closing, publication returning the
    // Inspector to the root) can be lost, so select again until the Inspector shows the node.
    await expect(async () => {
      await canvas();
      await page.locator(`.wf-sequence-step[data-id="${nodeId}"],.react-flow__node[data-id="${nodeId}"]`).first().press("Enter");
      if (page.viewportSize()!.width <= 600) {
        const expand = page.getByRole("button", { name: "Expand inspector panel", exact: true });
        if (await expand.isVisible()) await expand.click();
      }
      if (nodeId === "consumer") await expect(page.locator(".wf-inspector-context h3")).toHaveText(/^(Write Line|Observe Text)$/, { timeout: 2_000 });
    }).toPass({ timeout: 20_000 });
  }
  async function open(created: Created) {
    const signedInProfile = new URL(page.url()).searchParams.get("backend");
    await page.goto(studioBackendLink(page, `/workflows/definitions?definition=${created.definition.id}`));
    expect(new URL(page.url()).searchParams.get("backend"), "The definition link keeps the signed-in Studio backend profile").toBe(signedInProfile);
    await expect(page.locator('.wf-sequence-step[data-id="consumer"],.react-flow__node[data-id="consumer"]').first()).toBeAttached();
    await select(); await expect(page.getByText("Autosaving...", { exact: true })).toHaveCount(0, { timeout: 30_000 });
  }
  // A reload or navigation discards the old document's response bodies. Call this first: every context
  // request has ended and every observed body is read. Failures stay recorded for settle().
  async function settleContext() {
    await expect.poll(() => contextRequests.size, { message: "Activity data context requests ended before the page goes away", timeout: 30_000 }).toBe(0);
    await contextResponses.drain();
  }
  const chooser = () => page.getByRole("dialog", { name: "Choose data for Text", exact: true });
  const trigger = () => page.getByRole("button", { name: "Choose data for Text", exact: true });
  const replace = () => page.getByRole("button", { name: "Replace data for Text", exact: true });
  const reference = () => page.locator(".wf-data-reference-source");
  const memberName = () => chooser().getByRole("textbox", { name: "Member name", exact: true });
  const path = () => chooser().getByRole("navigation", { name: "Member path", exact: true });
  async function chooseWholeExpressionSource(created: Created, source: Locator) {
    await settleContext();
    const listing = [...contexts].reverse().find(item => item.request.definitionId === created.definition.id &&
      item.request.nodeId === "consumer" && item.request.inputKey === "text" && item.request.query?.expressionType === "JavaScript" &&
      !item.request.query.source && !item.request.query.parameterSource && item.response.state === "supported");
    const memberReads = listing?.response.analysis?.memberReadsEnabled;
    expect(typeof memberReads, "The chooser reports whether member reads are enabled").toBe("boolean");
    await source.press("Enter");
    if (memberReads) {
      // An advisory declared type leaves the Activity Data source unknown. The host offers literal member entry.
      await expect(memberName()).toBeVisible();
      await expect(chooser().getByRole("listbox", { name: "Members", exact: true })).toHaveCount(0);
      const wholeValue = chooser().getByRole("button", { name: "Use whole value", exact: true });
      await expect(wholeValue).toBeEnabled();
      await wholeValue.press("Enter");
    }
    await expect(chooser()).toHaveCount(0);
  }
  async function commit(created: Created, expected: Binding, action: () => Promise<void>) {
    await contextResponses.settle();
    const oldBinding = await stored(created);
    const before = [...contexts].reverse().find(item => item.request.definitionId === created.definition.id && item.request.nodeId === "consumer" && item.request.inputKey === "text" &&
      wireIdentity(item.request.snapshot.rootActivity.structure!.payload.activities.find(node => node.nodeId === "consumer")!.inputs.find(input => input.referenceKey === "text")?.value ?? null) === wireIdentity(oldBinding));
    expect(before, "Current pre-edit snapshot before selection").toBeTruthy();
    const boundary = contexts.length;
    await action(); await expect(chooser()).toHaveCount(0); await contextResponses.settle();
    const admission = findActivityDataAdmission(contexts.slice(boundary), before!.request, expected);
    expect(admission, "Fresh supported pre-edit admission, not a post-edit provenance read").toBeTruthy();
    const offer = admission!.response.analysis!.sources.find(source => wireIdentity(source.binding) === wireIdentity(expected))!.binding!;
    await expect.poll(() => stored(created)).toEqual(offer);
    selections.push({ definitionId: created.definition.id, binding: (await stored(created))!, offered: offer, admission: admission!, before: before!.request });
  }
  async function history(created: Created, before: Binding | null, after: Binding | null) {
    await page.getByRole("button", { name: "Undo", exact: true }).click();
    await expect.poll(() => stored(created)).toEqual(before);
    await page.getByRole("button", { name: "Redo", exact: true }).click();
    await expect.poll(() => stored(created)).toEqual(after); await select();
  }
  async function codeApply(created: Created) {
    const before = await stored(created); await canvas();
    await page.getByRole("tab", { name: "Code", exact: true }).click();
    const code = page.getByRole("textbox", { name: "Workflow JSON", exact: true });
    const apply = page.locator(".wf-code-view").getByRole("button", { name: "Apply", exact: true });
    await expect(code).toBeVisible();
    // A whitespace-only edit, typed again if the editor was not ready for the first; Apply stores the same document.
    await expect(async () => {
      await code.press("ControlOrMeta+End"); await code.press("Enter");
      await expect(apply).toBeEnabled({ timeout: 2_000 });
    }).toPass({ timeout: 20_000 });
    await apply.click();
    await page.getByRole("tab", { name: "Designer", exact: true }).click();
    await expect.poll(() => stored(created)).toEqual(before); await open(created);
  }
  // A run reads 404 until its first turn commits; the shared read answers that as a status the poll waits out.
  const status = (workflowExecutionId: string) => runStatus(path => page.request.fetch(base + path), workflowExecutionId);
  async function publishRun(created: Created, expected: string, inputs: unknown = {}, producer = false, authoring: "native" | "expression" = "native") {
    const authoredBinding = await stored(created);
    await page.getByRole("button", { name: "Review & publish", exact: true }).click();
    const dialog = page.getByRole("dialog", { name: "Publish workflow", exact: true });
    await expect(dialog.getByRole("button", { name: "Publish", exact: true })).toBeEnabled({ timeout: 60_000 });
    await dialog.getByRole("button", { name: "Publish", exact: true }).click();
    const published = page.getByRole("dialog", { name: "Published", exact: true });
    await expect(published).toBeVisible({ timeout: 60_000 }); await published.getByRole("button", { name: "Close", exact: true }).click();
    const slots = await api<{ items: { slotName: string; activeActivationId: string }[] }>(`/runtime/workflows/activation-slots/${created.definition.id}`);
    const activation = slots.items.find(slot => slot.slotName === "default")?.activeActivationId; expect(activation).toBeTruthy();
    const publication = await api<{ artifactId: string; sourceReferenceId: string }>(`/publishing/publications/${activation}`);
    const run = await executeWorkflow<{ workflowExecutionId: string }>((p, d) => page.request.fetch(base + p, { method: "POST", data: d }), `/runtime/workflows/executables/${publication.artifactId}/execute`, { inputs, sourceReferenceId: publication.sourceReferenceId });
    const instance = `/runtime/workflows/instances/${run.workflowExecutionId}`;
    await expect.poll(() => status(run.workflowExecutionId), { timeout: 60_000 }).toBe("Completed");
    const executions = await api<{ items: { execution: Execution }[] }>(`${instance}/activity-executions`);
    const producers = executions.items.filter(item => item.execution.authoredActivityId === "producer").map(item => item.execution);
    if (producer) { expect(producers).toHaveLength(1); expect(producers[0].status).toBe("Completed"); }
    const consumer = executions.items.find(item => item.execution.authoredActivityId === "consumer")!.execution;
    expect(consumer.status).toBe("Completed");
    let payload: { payload: { kind: string; preview: string } };
    if (observedDefinitions.has(created.definition.id)) {
      // Observe Text returned what it received, and the Set Output after it handed that to the workflow output.
      const finished = await api<{ outputs: Record<string, { value: unknown; isRedacted: boolean }> }>(instance);
      const observed = finished.outputs.Observed; expect(observed, "The finished run's Observed output").toBeTruthy();
      expect(observed.isRedacted).toBe(false);
      payload = { payload: { kind: typeof observed.value, preview: String(observed.value) } };
    } else {
      const detail = await api<{ valueSnapshots: { inputKey: string; evidenceId: string }[] }>(`${instance}/activity-executions/${consumer.activityExecutionId}`);
      const evidence = detail.valueSnapshots.find(item => item.inputKey === "text"); expect(evidence).toBeTruthy();
      payload = await api<{ payload: { kind: string; preview: string } }>(`${instance}/activity-executions/${consumer.activityExecutionId}/value-evidence/${evidence!.evidenceId}/payload`);
    }
    expect(payload.payload.preview).toBe(expected);
    runtime.push({ definitionId: created.definition.id, workflowExecutionId: run.workflowExecutionId, expected, committed: payload.payload.preview, consumer, producers,
      readFrom: observedDefinitions.has(created.definition.id) ? "workflow output Observed" : "consumer value evidence" });
    // Publication returns the Inspector to the workflow root. Navigate back explicitly before the next input edit.
    await select();
    if (authoring === "native") await expect(replace()).toBeVisible();
    else await expect(page.getByRole("button", { name: "Insert data", exact: true })).toBeVisible();
    expect(await stored(created), "Publication/runtime did not change the authored input").toEqual(authoredBinding);
    return { instance, consumerInput: payload.payload, publication, run };
  }
  // Read the exact committed workflow output through the operator's Runs journey.
  async function captureCommittedRun(created: Created, result: Awaited<ReturnType<typeof publishRun>>, capture: Capture, name: string) {
    const id = result.run.workflowExecutionId;
    await settleContext();
    await page.goto(studioBackendLink(page, `/workflows/instances?workflowExecutionId=${encodeURIComponent(id)}`));
    const runName = new RegExp(`^Inspect workflow run ${id.replace(/[.*+?^${}()|[\]\\]/g, "\\$&")} · `);
    const row = page.getByRole("row", { name: runName });
    await expect(row).toHaveCount(1);
    await expect(row.getByText("Completed", { exact: true })).toBeVisible();
    await row.scrollIntoViewIfNeeded();
    await capture(page, info, `${name}-list`);
    await row.getByRole("button", { name: runName }).click();
    await expect.poll(() => new URL(page.url()).pathname).toBe(`/workflows/instances/${encodeURIComponent(id)}`);
    // Phones open in Timeline; navigate to Diagram before keyboard-selecting the activity.
    if (page.viewportSize()!.width < 600) {
      const diagram = page.getByRole("tablist", { name: "Run workspace views", exact: true }).getByRole("tab", { name: "Diagram", exact: true });
      await diagram.click();
      await expect(diagram).toHaveAttribute("aria-selected", "true");
    }
    const runCanvas = page.getByRole("region", { name: "Workflow run canvas", exact: true });
    await expect(runCanvas).toBeVisible();
    await runCanvas.locator('.wf-sequence-step[data-id="consumer"], .react-flow__node[data-id="consumer"]').first().press("Enter");
    await page.getByRole("tab", { name: "Details", exact: true }).click();
    const maximize = page.getByRole("button", { name: "Maximize run details panel", exact: true });
    const maximizedByJourney = await maximize.isVisible();
    if (maximizedByJourney) await maximize.click();
    const outputs = page.getByRole("region", { name: "Workflow outputs", exact: true });
    const output = outputs.getByRole("listitem").filter({ has: page.getByText("Observed", { exact: true }) });
    await expect(output).toHaveCount(1);
    const value = output.locator("code");
    await expect(value).toHaveText(result.consumerInput.preview);
    await expect(output.getByText("Observed", { exact: true })).toBeVisible();
    await output.scrollIntoViewIfNeeded();
    await expect(output.getByText("Observed", { exact: true })).toBeInViewport();
    await expect(value).toBeInViewport({ ratio: 1 });
    await capture(page, info, name);
    observations.push(`${name}: exact run ${id} displayed Observed=${result.consumerInput.preview}`);
    // The panel preference survives navigation to the next run. Restore only the change this helper made.
    if (maximizedByJourney) {
      await page.getByRole("button", { name: "Restore run details panel", exact: true }).click();
      await expect(maximize).toBeVisible();
    }
    await open(created);
  }
  async function assertComposition(expectedNativeSyntax: "Activity output member" | "Variable member" | "Activity output…") {
    await contextResponses.settle();
    expect(contexts.some(item => item.response.analysis?.memberReadsEnabled === (composition !== "member-reads-off")), "Measured member capability").toBe(true);
    if (composition === "minimal") {
      const catalog = await api<{ features: FeatureFact[] }>("/modularity/features");
      const features = catalog.features.map(({ id, enabled, runtimeAvailable, dependencies }) => ({ id, enabled, runtimeAvailable, dependencies }));
      const mandatoryClosure = resolvedFeatureClosure(features);
      expect(mandatoryClosure.filter(id => optionalBackendFeatures.includes(id)), "Optional backend features absent from actual resolved dependency closure").toEqual([]);
      const descriptors = await api<ExpressionDescriptorsResponse>("/expressions/descriptors");
      expect(descriptors.items, "Actual expression descriptor response items").toBeDefined();
      const expressionTypes = descriptors.items!.map(item => item.type);
      expect(expressionTypes).toContain("Literal"); expect(expressionTypes.filter(name => /JavaScript|Liquid/i.test(name))).toEqual([]);
      await page.getByRole("button", { name: /^Text expression syntax/ }).click();
      const options = page.getByRole("listbox").getByRole("option"); await expect(options.first()).toBeVisible();
      const syntaxChoices = await options.allTextContents();
      expect(syntaxChoices).toContain("Literal"); expect(syntaxChoices).toContain(expectedNativeSyntax);
      expect(syntaxChoices.some(text => /JavaScript|Liquid/i.test(text))).toBe(false); await page.keyboard.press("Escape");
      expect(scripts.filter(url => /expressioneditors?\.(javascript|liquid)|javascript.expression|liquid.expression/i.test(url))).toEqual([]);
      compositionObservation = { features, mandatoryClosure, expressionTypes, syntaxChoices };
      observations.push("minimal installed syntax menu and requested scripts exclude optional JavaScript/Liquid editors");
    }
  }
  return { api, runStatus: status, version, line, observer, observed, observedOutput, root, seed, saved, stored, binding, confirmExpressionEdit, canvas, select, open, chooser, trigger, replace, reference, memberName, path, chooseWholeExpressionSource,
    commit, history, codeApply, publishRun, captureCommittedRun, assertComposition, settleContext, contexts, observations, selections, transportControls, writes: () => writes };
}
