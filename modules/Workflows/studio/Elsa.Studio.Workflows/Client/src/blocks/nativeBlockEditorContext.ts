import { canonicalizeStateForWire, expandStateFromWire } from "../workflow-model/activityInputWire";
import { normalizeActivityStructures } from "../workflow-model/workflowAdapter";
import type { ActivityCatalogItem, WorkflowDefinitionState } from "../workflow-model/workflowTypes";
import type { NativeBlockContext, NativeBlockDocument } from "./nativeBlocks";

/** The pure planner reads wire bindings; resource editors own expanded input properties. */
export function nativeBlockPlannerContext(context: NativeBlockContext, createPosition: { x: number; y: number }): NativeBlockContext {
  return { ...context, sourceKey: JSON.stringify([context.sourceKey, createPosition.x, createPosition.y]), document: { ...context.document,
    rootActivity: canonicalizeStateForWire({ rootActivity: context.document.rootActivity }).rootActivity ?? context.document.rootActivity
  } };
}

export function nativeBlockEditorDocument(document: NativeBlockDocument, catalog: ActivityCatalogItem[]): NativeBlockDocument {
  // Match the host's ordinary structure normalization before its one history edit,
  // preserving absent leaf structures so the host effect adds no following edit.
  const root = normalizeActivityStructures(document.rootActivity, catalog) ?? document.rootActivity;
  return { ...document, rootActivity: expandStateFromWire({ rootActivity: root }).rootActivity ?? root };
}

/** A Workflow editor's state after a native block edit: the new root, plus any workflow variables the edit declared. */
export function nativeBlockWorkflowState<TState extends WorkflowDefinitionState>(state: TState, document: NativeBlockDocument): TState {
  const variables = document.workflowVariables;
  const changed = variables !== undefined && JSON.stringify(variables) !== JSON.stringify(state.variables ?? []);
  return { ...state, rootActivity: document.rootActivity, ...(changed ? { variables } : {}) };
}
