import React, { useEffect } from "react";
import { flushSync } from "react-dom";
import { createRoot, type Root } from "react-dom/client";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import type { StudioEndpointContext } from "@elsa-workflows/studio-sdk";
import type { WorkflowDraft } from "../../workflow-model/workflowTypes";
import { autosaveDelayMs } from "../constants";
import { useWorkflowPersistence } from "../useWorkflowPersistence";
import { useWorkflowDocument } from "../workflowDocument";
import type { WorkflowLineageHold } from "../useDraftHistory";

// #4085: the editor says "Saving…" from the edit until the debounced autosave is done. When that autosave is dropped (autosave
// turned off, paused for publication review, or held), it must stop claiming a save.
const api = vi.hoisted(() => ({ save: vi.fn() }));
vi.mock("../../workflow-model/workflowDesignApi", () => ({ updateDraft: api.save }));
const context = { baseUrl: "https://backend.example/autosave-status/" } as StudioEndpointContext;
const initial: WorkflowDraft = {
  id: "draft", definitionId: "definition", layout: [], validationErrors: [],
  state: { rootActivity: { nodeId: "root", activityVersionId: "root-v1", inputs: [], outputs: [] } }
};
let root: Root, container: HTMLDivElement;
let document: ReturnType<typeof useWorkflowDocument>;
let persistence: ReturnType<typeof useWorkflowPersistence>;
const state = () => persistence.saveState.state;
let lineageHeld = false, lineageHeldNow = false;
const lineageHold: WorkflowLineageHold = { get held() { return lineageHeld; }, isHeld: () => lineageHeldNow, lineage: () => new Set(), recordSave: () => {} };

function Probe() {
  document = useWorkflowDocument();
  persistence = useWorkflowPersistence({ context, draft: document.state.draft, editDraft: document.editDraft, lineageHold });
  const { markSaved } = persistence, { loadDraft } = document;
  useEffect(() => { markSaved(initial); loadDraft(initial); }, [markSaved, loadDraft]);
  return null;
}
async function act(run: () => unknown) {
  let result: unknown;
  flushSync(() => { result = run(); });
  await result;
  await vi.advanceTimersByTimeAsync(0);
}
function deferSave() {
  let finish!: (draft: WorkflowDraft) => void;
  api.save.mockImplementationOnce(() => new Promise<WorkflowDraft>(resolve => { finish = resolve; }));
  // The save ends a few ticks after the response: flush once more.
  return async (draft: WorkflowDraft) => { await act(() => finish(draft)); await act(() => undefined); };
}
async function edit(nodeId: string) {
  await act(() => document.editDraft(({ draft }) => ({ ...draft!, state: { rootActivity: { ...draft!.state.rootActivity!, nodeId } } })));
}

beforeEach(() => {
  vi.useFakeTimers(); vi.resetAllMocks(); lineageHeld = false; lineageHeldNow = false;
  api.save.mockImplementation(async (_context, draft) => draft);
  container = window.document.createElement("div"); window.document.body.append(container); root = createRoot(container);
  flushSync(() => root.render(<Probe />));
});
afterEach(() => { flushSync(() => root.unmount()); container.remove(); vi.useRealTimers(); });

describe("autosave status (#4085)", () => {
  it("stops saying it saves when autosave is turned off while the autosave is pending", async () => {
    await edit("edited");
    expect(state()).toBe("saving");
    await act(() => persistence.setAutosaveEnabled(false));
    expect(state()).toBe("unsaved");
    await act(() => vi.advanceTimersByTimeAsync(autosaveDelayMs));
    expect(api.save).not.toHaveBeenCalled();
    expect(state()).toBe("unsaved");
  });

  it("stops saying it saves when a publication review pauses the pending autosave", async () => {
    await edit("edited");
    await act(() => persistence.setAutosavePaused(true));
    expect(state()).toBe("unsaved");
  });

  it("stops saying it saves when a review hold drops the pending autosave", async () => {
    await edit("edited");
    await act(() => persistence.holdForReview(true));
    expect(state()).toBe("unsaved");
  });

  it("stops saying it saves when a hold taken while the autosave waited in the save queue skips it", async () => {
    let finish!: (draft: WorkflowDraft) => void;
    api.save.mockImplementationOnce(() => new Promise<WorkflowDraft>(resolve => { finish = resolve; }));
    await edit("explicit");
    const snapshot = document.state.draft!;
    const explicit = persistence.saveDraft(snapshot);
    await edit("autosaved");
    await act(() => vi.advanceTimersByTimeAsync(autosaveDelayMs));
    expect(state()).toBe("saving");
    // The autosave timer fired and queued its save behind the explicit one; the hold is taken before it runs.
    await act(() => persistence.holdForReview(true));
    await act(async () => { finish(snapshot); await explicit; });
    expect(api.save).toHaveBeenCalledTimes(1);
    expect(state()).toBe("unsaved");
  });

  it("stops saying it saves when a lineage hold drops the pending autosave", async () => {
    await edit("edited");
    lineageHeld = true; lineageHeldNow = true;
    await act(() => root.render(<Probe />));
    expect(state()).toBe("unsaved");
  });

  it("stops saying it saves when the timer fires under a lineage hold React has not committed yet", async () => {
    await edit("edited");
    lineageHeldNow = true;
    await act(() => vi.advanceTimersByTimeAsync(autosaveDelayMs));
    expect(api.save).not.toHaveBeenCalled();
    expect(state()).toBe("unsaved");
  });

  it("stops saying it saves when an in-flight autosave settles after autosave was turned off and the draft moved on", async () => {
    const finish = deferSave();
    await edit("first");
    const sent = document.state.draft!;
    await act(() => vi.advanceTimersByTimeAsync(autosaveDelayMs));
    expect(api.save).toHaveBeenCalledTimes(1);
    await act(() => persistence.setAutosaveEnabled(false));
    await edit("second");
    expect(state()).toBe("saving");
    await finish(sent);
    expect(state()).toBe("unsaved");
  });

  it("stops saying it saves when an in-flight autosave settles after a review hold", async () => {
    const finish = deferSave();
    await edit("edited");
    const sent = document.state.draft!;
    await act(() => vi.advanceTimersByTimeAsync(autosaveDelayMs));
    await act(() => persistence.holdForReview(true));
    expect(state()).toBe("saving");
    await finish(sent);
    expect(state()).toBe("saved");
  });

  it("keeps saying it saves for a newer pending autosave when an older in-flight save settles", async () => {
    const finish = deferSave();
    await edit("first");
    const sent = document.state.draft!;
    await act(() => vi.advanceTimersByTimeAsync(autosaveDelayMs));
    await edit("second");
    await finish(sent);
    expect(state()).toBe("saving");
    await act(() => vi.advanceTimersByTimeAsync(autosaveDelayMs));
    expect(api.save).toHaveBeenCalledTimes(2);
    expect(state()).toBe("saved");
  });

  it("reports the draft as saved when the pending autosave completes", async () => {
    await edit("edited");
    await act(() => vi.advanceTimersByTimeAsync(autosaveDelayMs));
    expect(api.save).toHaveBeenCalledTimes(1);
    expect(state()).toBe("saved");
  });

  it("reports a rejected autosave until the next save works", async () => {
    api.save.mockRejectedValueOnce(new Error("The draft is too large."));
    await edit("edited");
    await act(() => vi.advanceTimersByTimeAsync(autosaveDelayMs));
    expect(persistence.saveState).toMatchObject({ state: "failed", error: { message: "The draft is too large." } });
    await act(() => persistence.saveDraft(document.state.draft!));
    expect(state()).toBe("saved");
  });

  it("has nothing left to save when a rejected change is undone", async () => {
    api.save.mockRejectedValueOnce(new Error("The draft is too large."));
    await edit("edited");
    await act(() => vi.advanceTimersByTimeAsync(autosaveDelayMs));
    await edit(initial.state.rootActivity!.nodeId);
    expect(state()).toBe("saved");
  });

  it("reports a refused save of a draft that has no changes", async () => {
    await edit(initial.state.rootActivity!.nodeId);
    api.save.mockRejectedValueOnce(new Error("Someone else changed this template."));
    await act(() => persistence.saveDraft(initial).catch(() => undefined));
    await act(() => undefined);
    expect(state()).toBe("failed");
  });
});
