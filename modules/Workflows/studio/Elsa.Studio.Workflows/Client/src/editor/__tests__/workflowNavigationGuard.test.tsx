import React, { useEffect, useState } from "react";
import { flushSync } from "react-dom";
import { createRoot, type Root } from "react-dom/client";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { requestStudioNavigation, reviewStudioNavigation, type StudioEndpointContext } from "@elsa-workflows/studio-sdk";
import type { WorkflowDefinitionDetails, WorkflowDraft } from "../../workflow-model/workflowTypes";
import { setDialogs } from "../../shared/dialogs";
import { useWorkflowPersistence } from "../useWorkflowPersistence";
import { useDefinitionMetadata } from "../useDefinitionMetadata";
import { useWorkflowUnsavedChanges } from "../useWorkflowUnsavedChanges";
import { useWorkflowDocument } from "../workflowDocument";

const api = vi.hoisted(() => ({ save: vi.fn(), metadata: vi.fn() }));
vi.mock("../../workflow-model/workflowDesignApi", () => ({ updateDraft: api.save, updateDefinitionMetadata: api.metadata }));
const context = { baseUrl: "https://backend.example/full-shell/" } as StudioEndpointContext;
const initial: WorkflowDraft = {
  id: "draft", definitionId: "definition", layout: [], validationErrors: [],
  state: { rootActivity: { nodeId: "switch", activityVersionId: "switch-v1", inputs: [], outputs: [], structure: {
    kind: "Switch", schemaVersion: "1", payload: { cases: [{ caseId: "first", match: "First", condition: { referenceKey: "case:first", value: { expressionType: "Literal", value: true } }, activity: null }] }
  } } }
};
const details: WorkflowDefinitionDetails = { definition: { id: "definition", name: "Original", description: "Keep me", createdAt: "", lastModifiedAt: "", versionCount: 0 }, versions: [] };
let root: Root, container: HTMLDivElement;
let document: ReturnType<typeof useWorkflowDocument>;
let persistence: ReturnType<typeof useWorkflowPersistence>;
let metadata: ReturnType<typeof useDefinitionMetadata>;
let autosave = false;
let unsavedInputs = false;

function Probe() {
  document = useWorkflowDocument();
  persistence = useWorkflowPersistence({ context, draft: document.state.draft, autosaveEnabledByDefault: autosave, editDraft: document.editDraft });
  const { markSaved } = persistence, { loadDraft } = document;
  useEffect(() => { markSaved(initial); loadDraft(initial); }, [markSaved, loadDraft]);
  const [currentDetails, setDetails] = useState<WorkflowDefinitionDetails | null>(details);
  metadata = useDefinitionMetadata({ context, details: currentDetails, setDetails });
  useWorkflowUnsavedChanges({ draft: persistence, metadata, unsavedInputs, subject: "workflow" });
  return null;
}
function navigationAllowed() { return requestStudioNavigation("/workflows/editor?backend=first", "/settings/backends"); }
function leave() { return reviewStudioNavigation("/workflows/editor?backend=first", "/settings/backends"); }
function unloadAllowed() { return window.dispatchEvent(new Event("beforeunload", { cancelable: true })); }
async function update(run: () => unknown) {
  let result: unknown;
  flushSync(() => { result = run(); });
  await result;
  await vi.advanceTimersByTimeAsync(0);
  flushSync(() => root.render(<Probe />));
}
async function mount() { await update(() => root.render(<Probe />)); }
function changeCondition() {
  document.editDraft(({ draft }) => ({ ...draft!, state: { ...draft!.state, rootActivity: {
    ...draft!.state.rootActivity!, structure: { kind: "Switch", schemaVersion: "1", payload: { cases: [{ caseId: "first", match: "First", condition: { referenceKey: "case:first", value: { expressionType: "JavaScript", value: "1 + 1 === 2" } }, activity: null }] } }
  } } }));
}
async function editCondition() { await update(changeCondition); }

beforeEach(() => {
  vi.useFakeTimers(); vi.resetAllMocks(); autosave = false; unsavedInputs = false;
  api.save.mockImplementation(async (_context, draft) => draft);
  api.metadata.mockImplementation(async (_context, _id, patch) => ({ ...details, definition: { ...details.definition, ...patch } }));
  container = window.document.createElement("div"); window.document.body.append(container); root = createRoot(container);
});
afterEach(() => { flushSync(() => root.unmount()); container.remove(); vi.useRealTimers(); });

describe("workflow navigation guards", () => {
  it("saves what it can and asks when an input holds something that can't be saved", async () => {
    const confirm = vi.fn(async () => false);
    setDialogs({ confirm, prompt: async () => null, alert: async () => undefined });
    autosave = true; unsavedInputs = true; await mount(); await editCondition();
    await update(async () => { expect(await leave()).toBe(false); });
    expect(api.save).toHaveBeenCalledTimes(1);
    expect(confirm).toHaveBeenCalledTimes(1);
    expect(unloadAllowed()).toBe(false);
  });

  it("saves what is left when the author leaves, and asks once when that is refused", async () => {
    const confirm = vi.fn(async () => true);
    setDialogs({ confirm, prompt: async () => null, alert: async () => undefined });
    autosave = true; await mount(); await editCondition();
    await update(async () => metadata.updateDefinitionMeta({ name: "Renamed" }));
    api.save.mockRejectedValueOnce(new Error("offline")); api.metadata.mockRejectedValueOnce(new Error("offline"));
    await update(async () => { expect(await leave()).toBe(true); });
    expect(confirm).toHaveBeenCalledTimes(1);

    await update(async () => { expect(await leave()).toBe(true); });
    expect(confirm).toHaveBeenCalledTimes(1);
    expect(api.save).toHaveBeenLastCalledWith(context, expect.objectContaining({ state: document.state.draft!.state }));
    expect(api.metadata).toHaveBeenCalledWith(context, "definition", { name: "Renamed", description: "Keep me" });
  });

  it("saves an edit that is made while the leaving save runs", async () => {
    autosave = true; await mount(); await editCondition();
    let finish = (_saved: WorkflowDraft) => {};
    api.save.mockImplementationOnce(() => new Promise<WorkflowDraft>(resolve => { finish = resolve; }));
    const first = document.state.draft!, leaving = leave();
    await update(async () => document.editDraft(({ draft }) => ({ ...draft!, state: { ...draft!.state, variables: [{ referenceKey: "late", name: "Late", type: { alias: "String", collectionKind: "Single" } }] } })));
    await update(async () => { await metadata.updateDefinitionMeta({ name: "Late name" }); finish(first); });
    await update(async () => { expect(await leaving).toBe(true); });
    expect(api.save).toHaveBeenLastCalledWith(context, expect.objectContaining({ state: expect.objectContaining({ variables: [expect.objectContaining({ name: "Late" })] }) }));
    expect(api.metadata).toHaveBeenCalledTimes(1);
  });

  it("waits for a save by hand and leaves without a question", async () => {
    const confirm = vi.fn(async () => true);
    setDialogs({ confirm, prompt: async () => null, alert: async () => undefined });
    await mount(); await editCondition();
    let finish = (_saved: WorkflowDraft) => {};
    api.save.mockImplementationOnce(() => new Promise<WorkflowDraft>(resolve => { finish = resolve; }));
    const saved = document.state.draft!;
    await update(() => { void persistence.saveDraft(saved); });
    const leaving = leave();
    finish(saved);
    await update(async () => { expect(await leaving).toBe(true); });
    expect(confirm).not.toHaveBeenCalled();
  });

  it("writes nothing after the author discarded the changes", async () => {
    setDialogs({ confirm: async () => true, prompt: async () => null, alert: async () => undefined });
    autosave = true; await mount(); await editCondition();
    await update(async () => metadata.updateDefinitionMeta({ name: "Discarded" }));
    api.save.mockRejectedValue(new Error("offline")); api.metadata.mockRejectedValue(new Error("offline"));
    await update(async () => { expect(await leave()).toBe(true); });
    api.save.mockClear(); api.metadata.mockClear();
    flushSync(() => root.render(null));
    await vi.runAllTimersAsync();
    expect(api.save).not.toHaveBeenCalled(); expect(api.metadata).not.toHaveBeenCalled();
  });

  it("saves a step and a new name while the workspace tab is in the background", async () => {
    autosave = true;
    const show = (mode: "visible" | "hidden") => flushSync(() => root.render(<React.Activity mode={mode}><Probe /></React.Activity>));
    show("visible"); await vi.advanceTimersByTimeAsync(0);
    flushSync(() => metadata.updateDefinitionMeta({ name: "Renamed" }));
    flushSync(changeCondition);
    show("hidden"); await vi.advanceTimersByTimeAsync(5000);
    expect(api.save).toHaveBeenCalledOnce();
    expect(api.metadata).toHaveBeenCalledWith(context, "definition", { name: "Renamed", description: "Keep me" });
  });

  it("asks before it leaves unsaved changes of an author who saves by hand", async () => {
    const confirm = vi.fn(async () => true);
    setDialogs({ confirm, prompt: async () => null, alert: async () => undefined });
    await mount(); await editCondition();
    await update(async () => { expect(await leave()).toBe(true); });
    expect(confirm).toHaveBeenCalledTimes(1); expect(api.save).not.toHaveBeenCalled();
  });

  it("allows a saved workflow, blocks an unsaved Switch condition with autosave disabled, and releases after undo", async () => {
    await mount(); expect(navigationAllowed()).toBe(true);
    await editCondition(); expect(navigationAllowed()).toBe(false); expect(unloadAllowed()).toBe(false); expect(api.save).not.toHaveBeenCalled();
    await update(async () => document.editDraft(() => initial));
    expect(navigationAllowed()).toBe(true); expect(unloadAllowed()).toBe(true);
  });

  it("blocks during debounce and a failed autosave, then releases only after a successful save", async () => {
    autosave = true; await mount(); await editCondition();
    expect(navigationAllowed()).toBe(false);
    api.save.mockRejectedValueOnce(new Error("offline"));
    await update(async () => vi.advanceTimersByTimeAsync(1200));
    expect(api.save).toHaveBeenCalledTimes(1); expect(navigationAllowed()).toBe(false);
    await update(async () => { await persistence.flushPendingSave(); });
    expect(navigationAllowed()).toBe(true);
  });

  it("blocks queued writes even when the current signature already matches the saved draft", async () => {
    await mount(); let finish!: (draft: WorkflowDraft) => void;
    api.save.mockImplementation(() => new Promise<WorkflowDraft>(resolve => { finish = resolve; }));
    let saved!: Promise<WorkflowDraft>;
    await update(() => { saved = persistence.saveDraft(initial); });
    await update(async () => { await Promise.resolve(); });
    expect(navigationAllowed()).toBe(false);
    await update(async () => { finish(initial); await saved; });
    expect(navigationAllowed()).toBe(true);
  });

  it("keeps a newer edit guarded when an older save completes and removes listeners on unmount", async () => {
    await mount(); await editCondition();
    const old = document.state.draft!; let finish!: (draft: WorkflowDraft) => void;
    api.save.mockImplementation(() => new Promise<WorkflowDraft>(resolve => { finish = resolve; }));
    let saved!: Promise<WorkflowDraft>;
    await update(async () => { saved = persistence.saveDraft(old); });
    await update(async () => document.editDraft(({ draft }) => ({ ...draft!, layout: [{ nodeId: "switch", x: 40, y: 0 }] })));
    await update(async () => { finish(old); await saved; });
    expect(navigationAllowed()).toBe(false);
    flushSync(() => root.unmount()); expect(navigationAllowed()).toBe(true); expect(unloadAllowed()).toBe(true);
    root = createRoot(container);
  });

  it("guards debounced and failed metadata until retry succeeds without dropping the other field", async () => {
    await mount(); await update(async () => metadata.updateDefinitionMeta({ name: "Renamed" }));
    expect(navigationAllowed()).toBe(false); expect(unloadAllowed()).toBe(false);
    api.metadata.mockRejectedValueOnce(new Error("offline"));
    await update(async () => vi.advanceTimersByTimeAsync(800));
    expect(navigationAllowed()).toBe(false);
    await update(async () => { expect(await metadata.flushDefinitionMeta()).toBe(true); });
    expect(api.metadata).toHaveBeenLastCalledWith(context, "definition", { name: "Renamed", description: "Keep me" });
    expect(navigationAllowed()).toBe(true);
  });

  it("keeps a metadata edit made during a save guarded until that edit is also persisted", async () => {
    await mount(); let finish!: (saved: WorkflowDefinitionDetails) => void;
    api.metadata.mockImplementationOnce(() => new Promise<WorkflowDefinitionDetails>(resolve => { finish = resolve; }));
    await update(async () => metadata.updateDefinitionMeta({ name: "Renamed" }));
    let saved!: Promise<boolean>;
    await update(async () => { saved = metadata.flushDefinitionMeta(); });
    await update(async () => metadata.updateDefinitionMeta({ description: "New description" }));
    await update(async () => { finish({ ...details, definition: { ...details.definition, name: "Renamed" } }); await saved; });
    expect(navigationAllowed()).toBe(false);
    await update(async () => { await metadata.flushDefinitionMeta(); });
    expect(navigationAllowed()).toBe(true);
  });
});
