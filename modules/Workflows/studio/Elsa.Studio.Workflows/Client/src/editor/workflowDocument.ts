import { useReducer, useMemo } from "react";
import type { ActivityCatalogItem, WorkflowDraft } from "../workflow-model/workflowTypes";
import { resolveScope, resolveScopeFrames, resolveScopeOwner, type ScopeFrame } from "../workflow-model/workflowAdapter";
import { findBpmnElement } from "../bpmn/bpmnAdapter";
import { cloneWorkflowDraftForUndo, getDraftContentRevision } from "./editorHelpers";
import { removeActivityPresentation } from "../activities/activityPresentation";
import type { WorkflowTestRunState, WorkflowTestRunWaitDraftState } from "./editorTypes";

/**
 * Drops the per-node side tables of nodes that just left the document. A draft keeps two of them —
 * `layout` and `activityPresentation` — both keyed by canvas node id, so a removal that forgets either
 * grows the saved draft on every delete and re-applies a stale position or label if that id is ever
 * reused. They are returned together because pruning one and not the other is the bug this exists to
 * prevent; callers that also write layout (a canvas commit, a cursor-positioned drop) apply their
 * upsert on top of the pruned records.
 *
 * `removedNodeIds` must be the *owned* id set — see `collectOwnedNodeIds`, which includes the BPMN
 * element ids that `collectActivityNodeIds` does not yield.
 */
export function forgetRemovedNodes(draft: WorkflowDraft, removedNodeIds: Iterable<string>) {
  const removed = removedNodeIds instanceof Set ? removedNodeIds : new Set(removedNodeIds);
  const activityPresentation = draft.activityPresentation ?? [];
  if (removed.size === 0) return { layout: draft.layout, activityPresentation };
  return {
    layout: draft.layout.filter(record => !removed.has(record.nodeId)),
    activityPresentation: removeActivityPresentation(activityPresentation, removed)
  };
}

// The workflow editor's document state — the interdependent cluster that used to cascade through many
// separate setDraft/setFrames/setSelectedNodeId/setTestRun calls scattered across
// WorkflowEditor. Modelling it as one reducer makes the transitions (and, crucially, *what resets when*)
// explicit and unit-testable, instead of implied by the ordering of setState calls in each handler.
export interface OrdinaryWorkflowEditHistory {
  // Left out by an edit whose parts arrive together, so that the parts before it stay in the same history entry.
  before?: { restore(): void };
  after?: { restore(): void };
}
/**
 * Marks a paste, a duplicate or a deletion. History records it at once instead of merging it with an edit that
 * follows in quick succession.
 */
export const editorCommandHistory: OrdinaryWorkflowEditHistory = {};
/** Transient reducer receipts retain each boundary even when React batches several edits. */
export interface OrdinaryWorkflowEditTransition {
  id: number;
  before: WorkflowDraft;
  after: WorkflowDraft;
  history: OrdinaryWorkflowEditHistory;
}
let nextOrdinaryEditId = 0;

export interface WorkflowDocumentState {
  historyTransitions?: readonly OrdinaryWorkflowEditTransition[];
  // The open draft. null until the definition has loaded.
  draft: WorkflowDraft | null;
  batchTransaction?: { id: string; applied: boolean };
  /** Request-only acknowledgement for an ordinary reviewed edit; never persisted in the draft. */
  editTransaction?: { id: string; applied: boolean };
  // Scope navigation breadcrumb: which nested activity slot the canvas is currently showing.
  frames: ScopeFrame[];
  // Selected activity within the current scope (drives the inspector).
  selectedNodeId: string | null;
  // Last transient test run; rendered only while its signature still matches the live draft.
  testRun: WorkflowTestRunState | null;
}

export const initialWorkflowDocumentState: WorkflowDocumentState = {
  draft: null,
  frames: [],
  selectedNodeId: null,
  testRun: null
};

// An edit recipe receives the *current* document state and returns the next draft (or null to leave the
// draft untouched). Recipes preserve the functional-update safety of the old `setDraft(current => ...)`
// pattern — they always run against the latest state — while keeping the cascade rules in the reducer.
export type WorkflowDraftRecipe = (state: WorkflowDocumentState) => WorkflowDraft | null;

export type WorkflowDocumentAction =
  | { type: "draftComparedAndEdited"; transactionId: string; definitionId: string; expectedRevision: string; expectedSelection: string | null; draft: WorkflowDraft; selectedNodeId: string | null; expectedFrames: ScopeFrame[]; frames: ScopeFrame[]; isCurrent(): boolean }
  // A reviewed assistant change (spec 1193 FR-008): applied only when the definition, the SHA-256 content revision, the
  // selection and the scope frame are still exactly what the change was bound to; otherwise refused with zero change.
  // The frames the caller computed keep the user's scope when it survives and fall back to its nearest ancestor.
  | { type: "draftComparedAndReplacedByBatch"; transactionId: string; definitionId: string; expectedRevision: string; expectedSelection: string | null; draft: WorkflowDraft; selectedNodeId: string | null; expectedFrames: ScopeFrame[]; frames: ScopeFrame[] }

  // Loads the authoritative draft. Publication can keep the current view of the same definition.
  // The test run self-invalidates against the new draft.
  | { type: "draftLoaded"; draft: WorkflowDraft | null; preserveViewWith?: ActivityCatalogItem[] }
  // Assistant batch apply/undo replaces the whole design, so scope, selection and the pending test run
  // are all invalidated together.
  | { type: "draftReplacedByBatch"; draft: WorkflowDraft; selectedNodeId: string | null }
  // In-place edit that keeps the current scope + selection (property edits, canvas commit, activity update,
  // debounced save merge).
  | { type: "draftEdited"; recipe: WorkflowDraftRecipe; history?: OrdinaryWorkflowEditHistory; id?: number }
  | { type: "historyTransitionsCaptured"; ids: readonly number[] }
  // Edit that also moves the selection to a known node (adding/wrapping a root or a scoped activity).
  | { type: "draftEditedAndSelected"; recipe: WorkflowDraftRecipe; selectedNodeId: string | null }
  | { type: "selectionChanged"; selectedNodeId: string | null }
  // Scope navigation (breadcrumb clicks, slot entry, variable-repair jumps). Slot entry always goes
  // through here with a full frame path computed by planSlotNavigation — descending through a slot's
  // single container child needs multi-frame hops, so there is no single-frame "enter slot" transition.
  | { type: "scopeNavigated"; frames: ScopeFrame[]; selectedNodeId: string | null }
  | { type: "testRunStarted"; testRun: WorkflowTestRunState }
  | { type: "testRunResultUpdated"; testRun: WorkflowTestRunState }
  | { type: "testRunViewUpdated"; view: WorkflowTestRunState["view"] }
  | { type: "testRunWaitDraftUpdated"; waitId: string; state: WorkflowTestRunWaitDraftState }
  | { type: "testRunCleared" };

export function workflowDocumentReducer(state: WorkflowDocumentState, action: WorkflowDocumentAction): WorkflowDocumentState {
  switch (action.type) {
    case "draftComparedAndEdited": {
      const applied = action.isCurrent() && !!state.draft && state.draft.definitionId === action.definitionId
        && getDraftContentRevision(state.draft) === action.expectedRevision && state.selectedNodeId === action.expectedSelection
        && JSON.stringify(state.frames) === JSON.stringify(action.expectedFrames);
      return applied ? { ...state, draft: action.draft, selectedNodeId: action.selectedNodeId, frames: action.frames,
        editTransaction: { id: action.transactionId, applied: true } }
        : { ...state, editTransaction: { id: action.transactionId, applied: false } };
    }
    case "draftComparedAndReplacedByBatch": {
      const applied = !!state.draft && state.draft.definitionId === action.definitionId
        && getDraftContentRevision(state.draft) === action.expectedRevision && state.selectedNodeId === action.expectedSelection
        && JSON.stringify(state.frames) === JSON.stringify(action.expectedFrames);
      // The last test run describes the replaced document, so it is cleared; designer-history Undo doesn't restore it.
      return applied ? { ...state, ...(state.historyTransitions ? { historyTransitions: [] } : {}), draft: action.draft, selectedNodeId: action.selectedNodeId, frames: action.frames, testRun: null,
        batchTransaction: { id: action.transactionId, applied: true } }
        : { ...state, batchTransaction: { id: action.transactionId, applied: false } };
    }
    case "draftLoaded": {
      const { draft, preserveViewWith } = action;
      const loaded = { ...state, ...(state.historyTransitions ? { historyTransitions: [] } : {}), draft };
      if (!draft || !preserveViewWith || draft.definitionId !== state.draft?.definitionId)
        return { ...loaded, frames: [], selectedNodeId: null };

      const root = draft.state.rootActivity;
      const frames = resolveScopeFrames(root, state.frames, preserveViewWith);
      const scope = resolveScope(root, frames, preserveViewWith);
      const selected = state.selectedNodeId;
      const stillVisible = scope?.slot.mode === "bpmn"
        ? Boolean(findBpmnElement(scope.owner, selected))
        : scope
          ? scope.slot.activities.some(activity => activity.nodeId === selected)
          : resolveScopeOwner(root, frames, preserveViewWith)?.nodeId === selected;
      return { ...loaded, frames, selectedNodeId: stillVisible ? selected : null };
    }
    case "draftReplacedByBatch":
      return {
        ...state,
        ...(state.historyTransitions ? { historyTransitions: [] } : {}),
        draft: action.draft,
        frames: [],
        selectedNodeId: action.selectedNodeId,
        testRun: null
      };
    case "draftEdited": {
      const before = action.history && state.draft ? cloneWorkflowDraftForUndo(state.draft) : null;
      const draft = action.recipe(state);
      if (!draft) return state;
      const historyTransitions = action.history && before && action.id !== undefined
        ? [...(state.historyTransitions ?? []), { id: action.id, before, after: cloneWorkflowDraftForUndo(draft), history: action.history }]
        : state.historyTransitions;
      return historyTransitions ? { ...state, draft, historyTransitions } : { ...state, draft };
    }
    case "historyTransitionsCaptured":
      return { ...state, historyTransitions: state.historyTransitions?.filter(event => !action.ids.includes(event.id)) };
    case "draftEditedAndSelected": {
      const draft = action.recipe(state);
      return { ...state, draft: draft ?? state.draft, selectedNodeId: action.selectedNodeId };
    }
    case "selectionChanged":
      return state.selectedNodeId === action.selectedNodeId ? state : { ...state, selectedNodeId: action.selectedNodeId };
    case "scopeNavigated":
      return { ...state, frames: action.frames, selectedNodeId: action.selectedNodeId };
    case "testRunStarted":
      return { ...state, testRun: action.testRun };
    case "testRunResultUpdated":
      return state.testRun?.view.testRunId === action.testRun.view.testRunId
        && state.testRun?.endpointContext === action.testRun.endpointContext
        ? { ...state, testRun: { ...state.testRun, ...action.testRun } } : state;
    case "testRunViewUpdated":
      return state.testRun?.view.testRunId === action.view.testRunId
        ? { ...state, testRun: { ...state.testRun, view: action.view } } : state;
    case "testRunWaitDraftUpdated":
      return state.testRun ? {
        ...state,
        testRun: { ...state.testRun, waitDrafts: { ...state.testRun.waitDrafts, [action.waitId]: action.state } }
      } : state;
    case "testRunCleared":
      return state.testRun === null ? state : { ...state, testRun: null };
    default:
      return state;
  }
}

// Hook wrapper exposing the reducer as a small set of intent-named methods. WorkflowEditor and its
// extracted hooks drive the document exclusively through these, so no handler touches the raw setters.
export function useWorkflowDocument() {
  const [state, dispatch] = useReducer(workflowDocumentReducer, initialWorkflowDocumentState);

  const actions = useMemo(() => ({
    compareAndEditDraft(transactionId: string, definitionId: string, expectedRevision: string, expectedSelection: string | null, draft: WorkflowDraft,
      selectedNodeId: string | null, expectedFrames: ScopeFrame[], frames: ScopeFrame[], isCurrent: () => boolean) {
      dispatch({ type: "draftComparedAndEdited", transactionId, definitionId, expectedRevision, expectedSelection, draft, selectedNodeId, expectedFrames, frames, isCurrent });
    },
    compareAndReplaceDraftByBatch(transactionId: string, definitionId: string, expectedRevision: string, expectedSelection: string | null, draft: WorkflowDraft, selectedNodeId: string | null,
      expectedFrames: ScopeFrame[], frames: ScopeFrame[]) {
      dispatch({ type: "draftComparedAndReplacedByBatch", transactionId, definitionId, expectedRevision, expectedSelection, draft, selectedNodeId, expectedFrames, frames });
    },
    // Load a freshly fetched / applied draft (or clear it). Used by load() and JSON apply.
    loadDraft(draft: WorkflowDraft | null, preserveViewWith?: ActivityCatalogItem[]) {
      dispatch({ type: "draftLoaded", draft, preserveViewWith });
    },
    // Replace the draft from an assistant batch apply/undo, invalidating scope, selection and run.
    replaceDraftByBatch(draft: WorkflowDraft, selectedNodeId: string | null) {
      dispatch({ type: "draftReplacedByBatch", draft, selectedNodeId });
    },
    // In-place draft edit that keeps scope + selection.
    editDraft(recipe: WorkflowDraftRecipe, history?: OrdinaryWorkflowEditHistory) {
      dispatch({ type: "draftEdited", recipe, history, id: history ? ++nextOrdinaryEditId : undefined });
    },
    acknowledgeHistoryTransitions(ids: readonly number[]) {
      dispatch({ type: "historyTransitionsCaptured", ids });
    },
    // Draft edit that also selects a node (add/wrap root, add scoped activity).
    editDraftAndSelect(recipe: WorkflowDraftRecipe, selectedNodeId: string | null) {
      dispatch({ type: "draftEditedAndSelected", recipe, selectedNodeId });
    },
    select(selectedNodeId: string | null) {
      dispatch({ type: "selectionChanged", selectedNodeId });
    },
    // Jump to an explicit breadcrumb path (breadcrumb clicks, variable-repair navigation).
    navigateToScope(frames: ScopeFrame[], selectedNodeId: string | null = null) {
      dispatch({ type: "scopeNavigated", frames, selectedNodeId });
    },
    resetToRoot() {
      dispatch({ type: "scopeNavigated", frames: [], selectedNodeId: null });
    },
    startTestRun(testRun: WorkflowTestRunState) {
      dispatch({ type: "testRunStarted", testRun });
    },
    updateTestRunResult(testRun: WorkflowTestRunState) {
      dispatch({ type: "testRunResultUpdated", testRun });
    },
    updateTestRunView(view: WorkflowTestRunState["view"]) {
      dispatch({ type: "testRunViewUpdated", view });
    },
    updateTestRunWaitDraft(waitId: string, draftState: WorkflowTestRunWaitDraftState) {
      dispatch({ type: "testRunWaitDraftUpdated", waitId, state: draftState });
    },
    clearTestRun() {
      dispatch({ type: "testRunCleared" });
    }
  }), []);

  return { state, ...actions };
}

export type WorkflowDocumentApi = ReturnType<typeof useWorkflowDocument>;
