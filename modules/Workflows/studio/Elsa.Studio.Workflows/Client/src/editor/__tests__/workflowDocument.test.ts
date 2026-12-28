import { describe, expect, it } from "vitest";
import type { ActivityNode, WorkflowDraft } from "../../workflow-model/workflowTypes";
import type { WorkflowTestRunState } from "../editorTypes";
import {
  initialWorkflowDocumentState,
  workflowDocumentReducer,
  type WorkflowDocumentState
} from "../workflowDocument";

function makeActivity(nodeId: string): ActivityNode {
  return { nodeId, activityVersionId: `${nodeId}-v1`, inputs: [], outputs: [] };
}

function sequence(nodeId: string, ...activities: ActivityNode[]): ActivityNode {
  return { ...makeActivity(nodeId), structure: {
    kind: "elsa.sequence.structure", schemaVersion: "1.0.0", payload: { activities }
  } };
}

function makeDraft(id: string, rootNodeId = "root"): WorkflowDraft {
  return {
    id,
    definitionId: "def-1",
    state: { rootActivity: makeActivity(rootNodeId) },
    layout: [],
    validationErrors: []
  };
}

const testRun: WorkflowTestRunState = {
  draftSignature: "sig",
  view: { testRunId: "tr", definitionId: "def-1", definitionVersionId: "v1", status: "Running" }
};

// A "dirty" starting state so we can assert exactly which fields each transition resets.
function dirtyState(): WorkflowDocumentState {
  return {
    draft: makeDraft("draft-a"),
    frames: [{ ownerNodeId: "owner", slotId: "body", label: "Owner / Body" }],
    selectedNodeId: "node-1",
    testRun
  };
}

describe("workflowDocumentReducer", () => {
  it("starts empty", () => {
    expect(initialWorkflowDocumentState).toEqual({
      draft: null,
      frames: [],
      selectedNodeId: null,
      testRun: null
    });
  });

  it("draftLoaded resets scope + selection but preserves testRun", () => {
    const draft = makeDraft("draft-b");
    const next = workflowDocumentReducer(dirtyState(), { type: "draftLoaded", draft });
    expect(next.draft).toBe(draft);
    expect(next.frames).toEqual([]);
    expect(next.selectedNodeId).toBeNull();
    // A stale run self-invalidates against the loaded draft.
    expect(next.testRun).toBe(testRun);
  });

  it("keeps the activity selected in its nested scope when publication loads the new draft", () => {
    const start = dirtyState();
    const frames = [{ ownerNodeId: "owner", slotId: "elsa.sequence.structure:activities", label: "Owner / Activities" }];
    const root = sequence("root", sequence("owner", makeActivity("node-1")));
    const draft = { ...makeDraft("draft-b"), state: { rootActivity: root } };
    const next = workflowDocumentReducer({ ...start, frames }, { type: "draftLoaded", draft, preserveViewWith: [] });

    expect(next.draft).toBe(draft);
    expect(next.frames).toEqual(frames);
    expect(next.selectedNodeId).toBe("node-1");
    expect(next.testRun).toBe(testRun);
  });

  it("falls back to the closest surviving scope and clears a removed selection", () => {
    const outer = { ownerNodeId: "outer", slotId: "elsa.sequence.structure:activities", label: "Outer / Activities" };
    const inner = { ownerNodeId: "owner", slotId: "elsa.sequence.structure:activities", label: "Owner / Activities" };
    const start = { ...dirtyState(), frames: [outer, inner] };
    const draft = { ...makeDraft("draft-b"), state: { rootActivity: sequence("root", sequence("outer", makeActivity("other"))) } };
    const next = workflowDocumentReducer(start, { type: "draftLoaded", draft, preserveViewWith: [] });

    expect(next.frames).toEqual([outer]);
    expect(next.selectedNodeId).toBeNull();
  });

  it("keeps a selected BPMN element by its canvas ID", () => {
    const root = { ...makeActivity("process"), structure: {
      kind: "elsa.bpmn.structure", schemaVersion: "1.0.0",
      payload: { activities: [], elements: [{ elementId: "gateway", elementType: "bpmn:exclusiveGateway" }] }
    } };
    const draft = { ...makeDraft("draft-b"), state: { rootActivity: root } };
    const state = { ...dirtyState(), frames: [], selectedNodeId: "gateway" };

    expect(workflowDocumentReducer(state, { type: "draftLoaded", draft, preserveViewWith: [] }).selectedNodeId).toBe("gateway");
  });

  it("clears the selection when a refresh loads a different definition", () => {
    const draft = { ...makeDraft("draft-b"), definitionId: "def-2", state: { rootActivity: sequence("root", makeActivity("node-1")) } };
    const next = workflowDocumentReducer({ ...dirtyState(), frames: [] }, { type: "draftLoaded", draft, preserveViewWith: [] });

    expect(next.selectedNodeId).toBeNull();
  });

  it("draftLoaded can clear the draft", () => {
    const next = workflowDocumentReducer(dirtyState(), { type: "draftLoaded", draft: null });
    expect(next.draft).toBeNull();
  });

  it("draftReplacedByBatch resets scope, selection and testRun", () => {
    const draft = makeDraft("draft-c");
    const next = workflowDocumentReducer(dirtyState(), { type: "draftReplacedByBatch", draft, selectedNodeId: "last-node" });
    expect(next.draft).toBe(draft);
    expect(next.frames).toEqual([]);
    expect(next.selectedNodeId).toBe("last-node");
    expect(next.testRun).toBeNull();
  });

  it("draftEdited applies the recipe and preserves scope, selection and testRun", () => {
    const start = dirtyState();
    const edited = makeDraft("draft-a", "root-edited");
    const next = workflowDocumentReducer(start, { type: "draftEdited", recipe: () => edited });
    expect(next.draft).toBe(edited);
    expect(next.frames).toBe(start.frames);
    expect(next.selectedNodeId).toBe("node-1");
    expect(next.testRun).toBe(testRun);
  });

  it("draftEdited leaves state untouched when the recipe returns null", () => {
    const start = dirtyState();
    const next = workflowDocumentReducer(start, { type: "draftEdited", recipe: () => null });
    expect(next).toBe(start);
  });

  it("draftEdited recipe receives the current state", () => {
    const start = dirtyState();
    let received: WorkflowDocumentState | null = null;
    workflowDocumentReducer(start, { type: "draftEdited", recipe: state => { received = state; return null; } });
    expect(received).toBe(start);
  });

  it("draftEditedAndSelected updates draft and selection together", () => {
    const start = dirtyState();
    const edited = makeDraft("draft-a", "root-edited");
    const next = workflowDocumentReducer(start, { type: "draftEditedAndSelected", recipe: () => edited, selectedNodeId: "new-node" });
    expect(next.draft).toBe(edited);
    expect(next.selectedNodeId).toBe("new-node");
    expect(next.frames).toBe(start.frames);
  });

  it("draftEditedAndSelected still moves selection when the recipe returns null", () => {
    const start = dirtyState();
    const next = workflowDocumentReducer(start, { type: "draftEditedAndSelected", recipe: () => null, selectedNodeId: "new-node" });
    expect(next.draft).toBe(start.draft);
    expect(next.selectedNodeId).toBe("new-node");
  });

  it("selectionChanged sets the selected node and no-ops when unchanged", () => {
    const start = dirtyState();
    const changed = workflowDocumentReducer(start, { type: "selectionChanged", selectedNodeId: "node-2" });
    expect(changed.selectedNodeId).toBe("node-2");

    const unchanged = workflowDocumentReducer(start, { type: "selectionChanged", selectedNodeId: "node-1" });
    expect(unchanged).toBe(start);
  });

  it("scopeNavigated replaces frames and selection", () => {
    const frames = [{ ownerNodeId: "o2", slotId: "s2", label: "L2" }];
    const next = workflowDocumentReducer(dirtyState(), { type: "scopeNavigated", frames, selectedNodeId: "node-3" });
    expect(next.frames).toBe(frames);
    expect(next.selectedNodeId).toBe("node-3");
  });

  it("scopeNavigated can land with a node of the target scope pre-selected (slot entry)", () => {
    const start = dirtyState();
    const frames = [...start.frames, { ownerNodeId: "o3", slotId: "s3", label: "L3" }];
    const next = workflowDocumentReducer(start, { type: "scopeNavigated", frames, selectedNodeId: "child-1" });
    expect(next.frames).toBe(frames);
    expect(next.selectedNodeId).toBe("child-1");
  });

  it("test run transitions set and clear the run", () => {
    const empty = { ...dirtyState(), testRun: null };
    const started = workflowDocumentReducer(empty, { type: "testRunStarted", testRun });
    expect(started.testRun).toBe(testRun);

    const cleared = workflowDocumentReducer(started, { type: "testRunCleared" });
    expect(cleared.testRun).toBeNull();

    // Clearing an already-empty run is a no-op reference.
    expect(workflowDocumentReducer(empty, { type: "testRunCleared" })).toBe(empty);
  });

  it("refreshes the run view while retaining the captured draft, inputs, and action exchange", () => {
    const withEvidence: WorkflowTestRunState = {
      ...testRun,
      startLabel: "HTTP request",
      workflowInputNames: ["orderId"],
      driverActionResult: { contributionId: "http-editor", value: { kind: "http-exchange", body: "response" } }
    };
    const start = { ...dirtyState(), testRun: withEvidence };
    const refreshedView = { ...testRun.view, status: "Stopped", workflowExecutionId: "execution-1" };
    const next = workflowDocumentReducer(start, { type: "testRunViewUpdated", view: refreshedView });

    expect(next.testRun).toMatchObject({
      ...withEvidence,
      view: refreshedView,
      startLabel: "HTTP request",
      workflowInputNames: ["orderId"],
      driverActionResult: withEvidence.driverActionResult
    });
  });

  it("ignores a late view update belonging to an earlier Test Run", () => {
    const start = { ...dirtyState(), testRun };
    const next = workflowDocumentReducer(start, {
      type: "testRunViewUpdated", view: { ...testRun.view, testRunId: "an-older-run", status: "Stopped" }
    });
    expect(next).toBe(start);
  });

  it("retains the dispatched snapshot on driver result updates and ignores another run's result", () => {
    const snapshot = makeDraft("dispatched");
    const start = { ...dirtyState(), testRun: { ...testRun, snapshot } };
    const update = { ...testRun, view: { ...testRun.view, status: "Dispatched" }, startLabel: "Driver action" };
    const next = workflowDocumentReducer(start, { type: "testRunResultUpdated", testRun: update });
    expect(next.testRun?.snapshot).toBe(snapshot);
    expect(next.testRun?.startLabel).toBe("Driver action");
    expect(workflowDocumentReducer(next, { type: "testRunResultUpdated", testRun: { ...update, view: { ...update.view, testRunId: "old" } } })).toBe(next);
  });

  it("retains wait data and retry identity in the owner-held Test Run state", () => {
    const start = { ...dirtyState(), testRun };
    const waitDraft = {
      modeId: "event",
      draft: '{"payload":{"id":"evt-1"}}',
      attempt: { signature: '{"waitId":"wait-1"}', deliveryId: "delivery-1" }
    };
    const next = workflowDocumentReducer(start, { type: "testRunWaitDraftUpdated", waitId: "wait-1", state: waitDraft });

    expect(next.testRun?.waitDrafts?.["wait-1"]).toEqual(waitDraft);
    expect(start.testRun?.waitDrafts).toBeUndefined();
  });

  it("does not mutate the input state", () => {
    const start = dirtyState();
    const before = JSON.stringify(start);
    workflowDocumentReducer(start, { type: "draftReplacedByBatch", draft: makeDraft("x"), selectedNodeId: "n" });
    workflowDocumentReducer(start, { type: "scopeNavigated", frames: [{ ownerNodeId: "o", slotId: "s", label: "l" }], selectedNodeId: null });
    expect(JSON.stringify(start)).toBe(before);
  });
});
