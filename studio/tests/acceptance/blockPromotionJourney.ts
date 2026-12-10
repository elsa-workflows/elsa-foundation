import { expect, type Page, type TestInfo } from "@playwright/test";
import { studioBackendLink } from "./studioBackendLink";
import { runStatus } from "./runStatus";
import { blockCommand, blocksMenu, chooseBlockCommand } from "./blockCommands";
import { executeWorkflow } from "./executeWorkflow.mjs";

type Capture = (page: Page, info: TestInfo, name: string) => Promise<void>;
type Node = { nodeId: string; activityVersionId: string; inputs: unknown[]; outputs: unknown[]; structure?: { kind: string; schemaVersion: string; payload: Record<string, unknown> } | null };
type WorkflowDraft = { state: { rootActivity: Node }; activityPresentation: { nodeId: string; displayName: string }[] };
type ActivityDraft = { draftId: string; provider: { payload: { rootActivity: Node } }; activityPresentation: { nodeId: string; displayName: string }[] };

/**
 * Promotes a named block to a reusable activity in both resource editors through the real composed hosts:
 * review, ordinary draft creation and publication, exact-version replacement, two independently bound calls
 * and Undo that keeps the shared reusable activity. API calls set up fixtures and read results only.
 */
export async function blockPromotionJourney(page: Page, info: TestInfo, capture: Capture) {
  const backend = process.env.ELSA_WORKBENCH_URL!;
  const stamp = `${info.project.name} ${Date.now()}`;
  const workflowIds: string[] = [], runIds: string[] = [], activityIds: string[] = [];
  const proof: Record<string, unknown> = { sourceSha: process.env.UX_SOURCE_SHA };
  const failures: unknown[] = [];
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
  const versions = { sequence: await version("Elsa.Activities.Sequence.Activities.Sequence"), line: await version("Elsa.Activities.Primitives.Activities.WriteLine") };
  const line = (nodeId: string, value: unknown): Node => ({ nodeId, activityVersionId: versions.line, inputs: [{ referenceKey: "text", value }], outputs: [] });
  const sequence = (nodeId: string, activities: Node[]): Node => ({ nodeId, activityVersionId: versions.sequence, inputs: [], outputs: [],
    structure: { kind: "elsa.sequence.structure", schemaVersion: "1.0.0", payload: { activities, variables: [] } } });
  const row = (id: string) => page.locator(`.wf-sequence-step[data-id="${id}"], .react-flow__node[data-id="${id}"]`).first();
  async function canvas() {
    if ((page.viewportSize()?.width ?? 1000) <= 600) for (const name of ["Collapse inspector panel", "Collapse activities panel"]) {
      const button = page.getByRole("button", { name, exact: true });
      if (await button.isVisible()) await button.click();
    }
  }

  async function runWorkflow(draftId: string, inputs?: Record<string, string>) {
    const promoted = await api<{ id: string }>(`/design/workflows/drafts/${draftId}/promote`, "POST", { operationKey: crypto.randomUUID() });
    const publication = await api<{ artifactId: string; sourceReferenceId: string }>(`/publishing/workflows/${promoted.id}/publish`, "POST", {});
    const started = await executeWorkflow<{ workflowExecutionId: string }>((p, d) => page.request.fetch(`${backend}${p}`, { method: "POST", data: d }), `/runtime/workflows/executables/${publication.artifactId}/execute`, { inputs, sourceReferenceId: publication.sourceReferenceId });
    runIds.push(started.workflowExecutionId);
    let instance: { instance: { status: string }; incidents?: unknown[] } | undefined;
    // The last instance the polling read, kept so a later failed read cannot drop it from the proof.
    let seen: typeof instance;
    try {
      await expect.poll(() => runStatus(async path => {
        const response = await page.request.fetch(`${backend}${path}`);
        if (response.ok()) seen = await response.json().catch(() => seen);
        return response;
      }, started.workflowExecutionId), { timeout: 30_000 }).toBe("Completed");
      instance = await api<{ instance: { status: string }; incidents?: unknown[] }>(`/runtime/workflows/instances/${started.workflowExecutionId}`);
    } finally {
      // A run that faulted or never finished still leaves its last read, with its incidents, in the proof.
      if (!instance) {
        const last = await page.request.fetch(`${backend}/runtime/workflows/instances/${started.workflowExecutionId}`).catch(() => undefined);
        if (last?.ok()) instance = await last.json().catch(() => undefined);
      }
      proof[`run-${started.workflowExecutionId}`] = instance ?? seen;
    }
    // A step inside a reusable activity call reports the call's template root as its authored id, and the kernel host
    // serves no layout to name it (#6704). Its parents lead to the call that ran it. The kernel host keeps no activity
    // input values (#5647), so the text each call passed to its body is not read back here.
    type Execution = { activityExecutionId: string; executableNodeId: string; authoredActivityId: string; activityType: string; status: string; provenance: { parentActivityExecutionId: string | null } };
    const executions = (await api<{ items: { execution: Execution }[] }>(`/runtime/workflows/instances/${started.workflowExecutionId}/activity-executions`)).items.map(item => item.execution);
    const byId = new Map(executions.map(execution => [execution.activityExecutionId, execution]));
    const inside: { call: string; status: string; path: string[] }[] = [];
    for (const execution of executions.filter(item => item.activityType === "Elsa.Activities.Primitives.Activities.WriteLine" && item.authoredActivityId === "root" && item.executableNodeId !== "root")) {
      const path: string[] = [];
      let parent = execution.provenance.parentActivityExecutionId ? byId.get(execution.provenance.parentActivityExecutionId) : undefined;
      while (parent && parent.authoredActivityId === "root" && parent.executableNodeId !== "root") {
        path.push(parent.executableNodeId);
        parent = parent.provenance.parentActivityExecutionId ? byId.get(parent.provenance.parentActivityExecutionId) : undefined;
      }
      expect(parent, `The call that ran ${execution.activityExecutionId}`).toBeTruthy();
      inside.push({ call: parent!.authoredActivityId, status: execution.status, path });
    }
    return { runId: started.workflowExecutionId, inside: inside.sort((left, right) => left.call.localeCompare(right.call)) };
  }

  async function promote(host: "workflow" | "activity", name: string) {
    const dialog = page.getByRole("dialog", { name: "Promote to reusable activity", exact: true });
    const command = "Promote to reusable activity…";
    await row("block").click();
    const trigger = await blockCommand(page, command);
    await expect(trigger).toBeEnabled();
    // Cancel first: nothing is created and the source stays as it was.
    await trigger.click();
    await expect(dialog).toContainText("1 input");
    await dialog.getByRole("textbox", { name: "Name", exact: true }).fill(name);
    await capture(page, info, `${host}-promotion-review`);
    await dialog.getByRole("button", { name: "Cancel", exact: true }).click();
    await expect(dialog).toBeHidden();
    await expect(blocksMenu(page)).toBeFocused();
    expect((await api<{ items: unknown[] }>(`/design/activities/definitions?search=${encodeURIComponent(name)}`)).items).toHaveLength(0);

    // The completing pass activates everything from the keyboard: the block is selected with Enter on its focused row,
    // the Blocks menu opens with Enter, fields are typed and each command is focused and pressed with Enter. No pointer
    // is used in this pass.
    const press = async (locator: ReturnType<Page["getByRole"]>) => { await locator.focus(); await locator.press("Enter"); };
    await row("block").focus(); await row("block").press("Enter");
    await expect(row("block")).toHaveAttribute("aria-pressed", "true");
    await press(await blockCommand(page, command, { keyboard: true }));
    await dialog.getByRole("textbox", { name: "Name", exact: true }).focus();
    await page.keyboard.press("ControlOrMeta+A");
    await page.keyboard.type(name);
    await press(dialog.getByRole("button", { name: "Create reusable activity draft", exact: true }));
    await expect(dialog).toContainText("Draft created");
    await capture(page, info, `${host}-promotion-created`);
    await press(dialog.getByRole("button", { name: "Prepare publication", exact: true }));
    const publish = dialog.getByRole("button", { name: /^Publish \d+\.\d+\.\d+$/ });
    await expect(publish).toBeEnabled();
    await press(publish);
    await expect(dialog).toContainText("Replace the block with this exact version.");
    await capture(page, info, `${host}-promotion-published`);
    await recordMaterial(host, name, dialog);
    await press(dialog.getByRole("button", { name: "Replace block with this version", exact: true }));
    await expect(dialog).toBeHidden();
    await expect(row("block"), "Focus lands on the replaced call").toBeFocused();
    await expect(page.getByRole("status").filter({ hasText: "Undo restores the block; the reusable activity stays published." })).toBeVisible();
    await capture(page, info, `${host}-promotion-replaced`);
    const definitions = await api<{ items: { definition: { definitionId: string; headVersionId: string } }[] }>(`/design/activities/definitions?search=${encodeURIComponent(name)}`);
    expect(definitions.items).toHaveLength(1);
    activityIds.push(definitions.items[0].definition.definitionId);
    return definitions.items[0].definition;
  }

  try {
    // Workflow host: a block reading the workflow's Greeting input becomes a reusable activity with one input.
    const greeting = { referenceKey: "greeting", name: "Greeting", displayName: "Greeting", description: "", category: "", uiHint: "singleline", storageDriverType: null,
      type: { alias: "String", collectionKind: "Single" }, isRequired: true, isNullable: false };
    const workflow = await api<{ definition: { id: string }; draft: { id: string } }>("/design/workflows/definitions", "POST", {
      name: `Block promotion ${stamp}`,
      initialState: { rootActivity: sequence("root", [sequence("block", [line("inside", { expressionType: "Input", value: { referenceKey: "greeting" } })]), line("after", { expressionType: "Literal", value: "after" })]),
        variables: [], inputs: [greeting], outputs: [] },
      layout: [{ nodeId: "block", x: 80, y: 100 }, { nodeId: "after", x: 380, y: 100 }],
      activityPresentation: [{ nodeId: "block", displayName: "Prepare shipment" }]
    });
    workflowIds.push(workflow.definition.id);
    const draftId = workflow.draft.id;
    const saved = () => api<WorkflowDraft>(`/design/workflows/drafts/${draftId}`);
    await page.goto(studioBackendLink(page, `/workflows/definitions?definition=${workflow.definition.id}`)); await canvas();
    await page.getByRole("button", { name: "Save", exact: true }).click();
    await expect(page.locator(".wf-editor-save-status")).toHaveText("Saved");
    await expect(row("block")).toBeVisible();
    const reusable = await promote("workflow", `Prepare shipment ${stamp}`);
    const calls = () => (saved().then(draft => draft.state.rootActivity.structure!.payload.activities as Node[]));
    await expect.poll(async () => (await calls())[0]?.activityVersionId).toBe(reusable.headVersionId);
    expect((await calls())[0]).toMatchObject({ nodeId: "block", inputs: [{ value: { expressionType: "Input", value: { referenceKey: "greeting" } } }] });
    const replaced = await runWorkflow(draftId, { Greeting: "hello" });
    expect(replaced.inside.map(({ call, status }) => ({ call, status }))).toEqual([{ call: "block", status: "Completed" }]);
    proof.workflowReplacement = { definitionId: workflow.definition.id, reusable, run: replaced };

    // Two independently bound calls of the exact published version.
    const inputKey = ((await calls())[0].inputs[0] as { referenceKey: string }).referenceKey;
    const callers = await api<{ definition: { id: string }; draft: { id: string } }>("/design/workflows/definitions", "POST", {
      name: `Block promotion callers ${stamp}`, layout: [], activityPresentation: [],
      initialState: { rootActivity: sequence("root", ["one", "two"].map(value => ({ nodeId: `call-${value}`, activityVersionId: reusable.headVersionId,
        inputs: [{ referenceKey: inputKey, value: { expressionType: "Literal", value } }], outputs: [] }))), variables: [], inputs: [], outputs: [] }
    });
    workflowIds.push(callers.definition.id);
    const twoCalls = await runWorkflow(callers.draft.id);
    expect(twoCalls.inside.map(({ call, status }) => ({ call, status }))).toEqual([{ call: "call-one", status: "Completed" }, { call: "call-two", status: "Completed" }]);
    proof.twoCalls = twoCalls;

    // One Undo restores the block; the reusable activity stays published.
    await page.getByRole("button", { name: "Undo", exact: true }).click();
    await expect.poll(async () => (await calls())[0]?.structure?.kind ?? null).toBe("elsa.sequence.structure");
    await expect(row("block")).toBeVisible();
    const kept = await api<{ definition: { definitionId: string; headVersionId: string } }>(`/design/activities/definitions/${reusable.definitionId}`);
    expect(kept.definition.headVersionId).toBe(reusable.headVersionId);
    await expect(page.getByRole("status").filter({ hasText: "Undo restores the block" })).toHaveCount(0);
    await capture(page, info, "workflow-promotion-undone");
    // Redo re-applies the exact call as one step.
    await page.getByRole("button", { name: "Redo", exact: true }).click();
    await expect.poll(async () => (await calls())[0]?.activityVersionId).toBe(reusable.headVersionId);
    proof.workflowUndo = { restored: "block", redone: (await calls())[0], reusableKept: kept.definition };
    // Resume: with the block restored, choose the exact published version later instead of creating another.
    await page.getByRole("button", { name: "Undo", exact: true }).click();
    await expect.poll(async () => (await calls())[0]?.structure?.kind ?? null).toBe("elsa.sequence.structure");
    // Open the review on the settled, saved document, as an author would after the Undo.
    await expect(page.locator(".wf-editor-save-status")).toHaveText(/^(Saved|Autosaved)$/);
    await row("block").click();
    await chooseBlockCommand(page, "Promote to reusable activity…");
    const resume = page.getByRole("dialog", { name: "Promote to reusable activity", exact: true });
    await expect(resume).toContainText("Proposed reusable activity");
    const existing = resume.getByRole("radio", { name: "Use a published version", exact: true });
    // The choice must stay under the pointer while it is pressed: a radio whose size followed focus slid away on desktop.
    // The shared dialog scales in as it opens, so the choice is measured once that animation has finished.
    await resume.evaluate(element => Promise.all(element.getAnimations({ subtree: true }).map(animation => animation.finished)));
    await existing.scrollIntoViewIfNeeded();
    const pressedAt = (await existing.boundingBox())!;
    await page.mouse.move(pressedAt.x + 2, pressedAt.y + pressedAt.height / 2);
    await page.mouse.down();
    expect(await existing.boundingBox()).toEqual(pressedAt);
    await page.mouse.up();
    await expect(existing).toBeChecked();
    await resume.getByRole("combobox", { name: "Published version", exact: true }).selectOption(reusable.headVersionId);
    await capture(page, info, "workflow-promotion-resume");
    await resume.getByRole("button", { name: "Replace block with this version", exact: true }).click();
    await expect(resume).toBeHidden();
    await expect(row("block"), "Focus lands on the call after choosing a published version").toBeFocused();
    await expect.poll(async () => (await calls())[0]?.activityVersionId).toBe(reusable.headVersionId);
    expect((await api<{ items: unknown[] }>(`/design/activities/definitions?search=${encodeURIComponent(`Prepare shipment ${stamp}`)}`)).items).toHaveLength(1);
    proof.workflowResume = { versionId: reusable.headVersionId, call: (await calls())[0] };

    // A block whose script reads workflow state outside its parameters cannot be promoted. The review names the
    // reason and its location, offers no create, and the source and catalog stay as they were.
    const opaque = await api<{ definition: { id: string }; draft: { id: string } }>("/design/workflows/definitions", "POST", {
      name: `Block promotion refusal ${stamp}`, layout: [{ nodeId: "block", x: 80, y: 100 }], activityPresentation: [{ nodeId: "block", displayName: "Read settings" }],
      initialState: { rootActivity: sequence("root", [sequence("block", [line("inside", { expressionType: "JavaScript", value: { language: "JavaScript", source: "variables.secret",
        resultType: { alias: "String", collectionKind: "single" }, options: {}, capabilityProfile: "binding-readonly-v1", parameters: {} } })])]), variables: [], inputs: [], outputs: [] }
    });
    workflowIds.push(opaque.definition.id);
    await page.goto(studioBackendLink(page, `/workflows/definitions?definition=${opaque.definition.id}`)); await canvas();
    // Opening expands wire inputs; an ordinary save acknowledges their canonical form before the baseline is taken.
    await page.getByRole("button", { name: "Save", exact: true }).click();
    await expect(page.locator(".wf-editor-save-status")).toHaveText("Saved");
    const opaqueBefore = await api(`/design/workflows/drafts/${opaque.draft.id}`);
    await expect(row("block")).toBeVisible();
    await row("block").click();
    await chooseBlockCommand(page, "Promote to reusable activity…");
    const refused = page.getByRole("dialog", { name: "Promote to reusable activity", exact: true });
    await expect(refused.getByRole("alert")).toContainText("This block cannot become a reusable activity");
    await expect(refused.getByRole("alert")).toContainText("This expression has no language-owned proof of closed explicit parameter reads.");
    await expect(refused.getByRole("button", { name: "Create reusable activity draft", exact: true })).toBeDisabled();
    await capture(page, info, "workflow-promotion-refused");
    await refused.getByRole("button", { name: "Cancel", exact: true }).click();
    expect(await api(`/design/workflows/drafts/${opaque.draft.id}`)).toEqual(opaqueBefore);
    proof.workflowRefusal = { definitionId: opaque.definition.id, unchanged: true };

    // Activity Definition host: the same command in the reusable graph editor. Its own root Sequence maps Done to
    // its public outcome, so the host resource is valid before and after the replacement.
    const rootContract = await api<{ contract: { outcomes: { referenceKey: string; name: string; isEmitted: boolean }[] } }>(`/design/activities/versions/${versions.sequence}`);
    const done = rootContract.contract.outcomes.find(item => item.isEmitted && (item.name || item.referenceKey).toLowerCase() === "done");
    expect(done).toBeTruthy();
    const graph = await api<{ definition: { definitionId: string }; draft: { draftId: string } }>("/design/activities/definitions", "POST", {
      category: "Qualification", displayName: `Block promotion host ${stamp}`, description: null,
      contract: { contractSchemaVersion: "1", inputs: [], outputs: [], outcomes: [{ referenceKey: "done", name: "Done", isEmitted: true }] },
      provider: { providerKey: "elsa.activity-graph", schemaVersion: "2", payload: { rootActivity: sequence("root", [sequence("block", [line("inside", { expressionType: "Literal", value: "packed" })]), line("after", { expressionType: "Literal", value: "after" })]),
        variables: [], outputMappings: [], outcomeMappings: [{ sourceOutcomeReferenceKey: done!.referenceKey, boundaryOutcomeReferenceKey: "done" }] } },
      layout: [{ nodeId: "block", data: { x: 80, y: 100 } }, { nodeId: "after", data: { x: 380, y: 100 } }], activityPresentation: [{ nodeId: "block", displayName: "Pack items" }]
    });
    activityIds.push(graph.definition.definitionId);
    const graphDraft = () => api<ActivityDraft>(`/design/activities/drafts/${graph.draft.draftId}`);
    await page.goto(studioBackendLink(page, `/workflows/activity-definitions?definition=${graph.definition.definitionId}&section=editor&draft=${graph.draft.draftId}`)); await canvas();
    await expect(row("block")).toBeVisible();
    const nested = await promoteWithoutInputs(`Pack items ${stamp}`);
    const graphCalls = async () => (await graphDraft()).provider.payload.rootActivity.structure!.payload.activities as Node[];
    await expect.poll(async () => (await graphCalls())[0]?.activityVersionId).toBe(nested.headVersionId);
    await page.getByRole("button", { name: "Undo Activity Graph edit", exact: true }).click();
    await expect.poll(async () => (await graphCalls())[0]?.structure?.kind ?? null).toBe("elsa.sequence.structure");
    await capture(page, info, "activity-promotion-undone");
    await page.getByRole("button", { name: "Redo Activity Graph edit", exact: true }).click();
    await expect.poll(async () => (await graphCalls())[0]?.activityVersionId).toBe(nested.headVersionId);
    proof.activityReplacement = { definitionId: graph.definition.definitionId, reusable: nested };
  } catch (error) { failures.push(error); } finally {
    const cleanup: { kind: string; id: string; status: string }[] = [];
    for (const [kind, ids, prefix] of [["run", runIds, "/runtime/workflows/instances"], ["workflow", workflowIds, "/design/workflows/definitions"]] as const) for (const id of ids) {
      try { await api(`${prefix}/${id}`, "DELETE"); cleanup.push({ kind, id, status: "deleted" }); }
      catch (error) { failures.push(error); cleanup.push({ kind, id, status: "failed" }); }
    }
    await info.attach("block-promotion-proof.json", { body: JSON.stringify({ ...proof, cleanup, disposableActivityDefinitionIds: activityIds }, null, 2), contentType: "application/json" });
  }
  if (failures.length === 1) throw failures[0];
  if (failures.length) throw new AggregateError(failures, "Block promotion journey or owned fixture cleanup failed");

  // The reviewed candidate as Studio shows it, beside the exact published version the server returns.
  async function recordMaterial(host: string, name: string, dialog: ReturnType<Page["getByRole"]>) {
    const definition = (await api<{ items: { definition: { headVersionId: string } }[] }>(`/design/activities/definitions?search=${encodeURIComponent(name)}`)).items[0]?.definition;
    const published = definition ? await api<unknown>(`/design/activities/versions/${definition.headVersionId}`) : null;
    // The shared disclosure keeps its body in the page while folded.
    const candidate = await dialog.locator(".studio-disclosure-fold").filter({ has: page.getByRole("button", { name: "Reusable activity material", exact: true }) }).locator("pre").textContent();
    proof[`${host}Material`] = { candidate: candidate ? JSON.parse(candidate) : null, published };
  }

  async function promoteWithoutInputs(name: string) {
    const dialog = page.getByRole("dialog", { name: "Promote to reusable activity", exact: true });
    await row("block").click();
    await chooseBlockCommand(page, "Promote to reusable activity…");
    await expect(dialog).toContainText("0 inputs");
    await dialog.getByRole("textbox", { name: "Name", exact: true }).fill(name);
    await capture(page, info, "activity-promotion-review");
    await dialog.getByRole("button", { name: "Create reusable activity draft", exact: true }).click();
    await expect(dialog).toContainText("Draft created");
    await dialog.getByRole("button", { name: "Prepare publication", exact: true }).click();
    const publish = dialog.getByRole("button", { name: /^Publish \d+\.\d+\.\d+$/ });
    await expect(publish).toBeEnabled();
    await publish.click();
    await expect(dialog).toContainText("Replace the block with this exact version.");
    await recordMaterial("activity", name, dialog);
    await dialog.getByRole("button", { name: "Replace block with this version", exact: true }).click();
    await expect(dialog).toBeHidden();
    await expect(row("block"), "Focus lands on the call in the activity graph").toBeFocused();
    await capture(page, info, "activity-promotion-replaced");
    const definitions = await api<{ items: { definition: { definitionId: string; headVersionId: string } }[] }>(`/design/activities/definitions?search=${encodeURIComponent(name)}`);
    expect(definitions.items).toHaveLength(1);
    activityIds.push(definitions.items[0].definition.definitionId);
    return definitions.items[0].definition;
  }
}
