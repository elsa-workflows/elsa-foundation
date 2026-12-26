import { useCallback, useEffect, useMemo, useRef } from "react";
import { flushSync } from "react-dom";
import type { ActivityCatalogItem, WorkflowDraft } from "../../workflow-model/workflowTypes";
import { resolveScope, type ScopeFrame } from "../../workflow-model/workflowAdapter";
import type { BrowserStorageScope } from "../../shared/browserStorageScope";
import type { WorkflowDraftRecipe } from "../workflowDocument";
import {
  canAddCopies,
  pasteActivitiesIntoDraft,
  snapshotSelectedActivities,
  type ActivityClipboardSnapshot
} from "./duplicateActivities";

import type { ActivityReferenceResourceKind } from "./activityReferenceRemapping";
import {
  activityCopyOriginKey,
  currentActivityClipboardTabId,
  readActivityCopyOrigin,
  rememberActivityCopyOrigin,
  type ActivityCopyOrigin
} from "./activityClipboardOrigin";

/** A sequence takes the copies after a step, a graph at a position. */
interface PastePlace {
  insertAfterNodeId?: string;
  at?: { x: number; y: number };
}

interface ActivityClipboardParams {
  resourceKind: ActivityReferenceResourceKind;
  draft: WorkflowDraft | null;
  frames: ScopeFrame[];
  catalogByVersion: Map<string, ActivityCatalogItem>;
  selectedNodeIds: string[];
  disabled: boolean;
  definitionId: string;
  editDraft(recipe: WorkflowDraftRecipe): void;
  select(nodeIds: string[]): void;
  setStatus(value: string): void;
  /** The backend and principal whose copy record this editor reads and writes. */
  storageScope?: BrowserStorageScope;
}

// Why a paste without copied activities of its own did nothing, or null when the last copy is this tab's own copy of this
// workflow (its snapshot is gone with the editor that held it).
function refusedPasteStatus(origin: ActivityCopyOrigin, definitionId: string, resourceKind: ActivityReferenceResourceKind) {
  if (origin.definitionId !== definitionId || origin.resourceKind !== resourceKind)
    return origin.count === 1 ? "Can't paste an activity from another workflow yet." : "Can't paste activities from another workflow yet.";
  if (origin.tabId !== currentActivityClipboardTabId())
    return origin.count === 1 ? "Can't paste across browser tabs. Copy the activity here." : "Can't paste across browser tabs. Copy the activities here.";
  return null;
}

export function useActivityClipboard({
  draft,
  frames,
  catalogByVersion,
  selectedNodeIds,
  disabled,
  definitionId,
  resourceKind,
  editDraft,
  select,
  setStatus,
  storageScope
}: ActivityClipboardParams) {
  const clipboardRef = useRef<ActivityClipboardSnapshot | null>(null);
  // The copy ID of this editor's snapshot, to tell whether a newer copy was made elsewhere since.
  const copyIdRef = useRef<string | undefined>(undefined);
  const originKey = activityCopyOriginKey(storageScope);

  useEffect(() => {
    clipboardRef.current = null;
    copyIdRef.current = undefined;
  }, [definitionId]);

  const scope = useMemo(
    () => disabled ? null : resolveScope(draft?.state.rootActivity ?? null, frames, catalogByVersion),
    [catalogByVersion, disabled, draft, frames]
  );
  const canDuplicate = !!scope && canAddCopies(scope.slot, 1);

  const snapshotFrom = useCallback((nodeIds: string[]) => {
    if (!draft || !scope) return null;
    return snapshotSelectedActivities({
      selectedNodeIds: nodeIds,
      scopeActivities: scope.slot.activities,
      scopeOwner: scope.owner,
      catalog: catalogByVersion,
      layout: draft.layout,
      presentation: draft.activityPresentation ?? []
    });
  }, [catalogByVersion, draft, scope]);

  const applySnapshot = useCallback((snapshot: ActivityClipboardSnapshot, status: string, place: PastePlace = {}) => {
    if (disabled) return false;
    let copies: string[] | null = null;
    // Window-level keydown is outside React's event system, so the document reducer
    // is scheduled instead of flushed. preventDefault and the status line need the
    // recipe result in this turn.
    flushSync(() => {
      editDraft(({ draft: current, frames: currentFrames }) => {
        if (!current) return null;
        const result = pasteActivitiesIntoDraft({
          draft: current,
          frames: currentFrames,
          snapshot,
          resourceKind,
          catalog: catalogByVersion,
          ...place
        });
        if (!result) return null;
        copies = result.selectedNodeIds;
        return result.draft;
      });
    });
    if (!copies) return false;
    select(copies);
    setStatus(status);
    return true;
  }, [catalogByVersion, disabled, editDraft, resourceKind, select, setStatus]);

  const copy = useCallback(() => {
    const snapshot = snapshotFrom(selectedNodeIds);
    if (!snapshot) return false;
    clipboardRef.current = snapshot;
    copyIdRef.current = rememberActivityCopyOrigin(originKey, { resourceKind, definitionId, count: snapshot.activities.length, tabId: currentActivityClipboardTabId() }).copyId;
    setStatus(snapshot.activities.length === 1 ? "Copied 1 activity." : `Copied ${snapshot.activities.length} activities.`);
    return true;
  }, [definitionId, originKey, resourceKind, selectedNodeIds, setStatus, snapshotFrom]);

  const paste = useCallback((place?: PastePlace) => {
    const snapshot = clipboardRef.current;
    if (disabled) return false;
    const origin = readActivityCopyOrigin(originKey);
    // The latest copy wins, as with the system clipboard: this editor's own copy no longer counts once a newer copy was
    // made in another workflow or tab (#6404). A record without a copy ID cannot be told apart, so the snapshot stands.
    const newerElsewhere = !!origin?.copyId && origin.copyId !== copyIdRef.current;
    if (!snapshot || newerElsewhere) {
      const refusal = origin ? refusedPasteStatus(origin, definitionId, resourceKind) : null;
      if (refusal) { setStatus(refusal); return false; }
      if (!snapshot) return false;
      // The newer copy is of this workflow in this tab, made by another editor, or by a duplicate of this tab before it
      // took its own ID.
      setStatus(snapshot.activities.length === 1 ? "Can't paste an older copy. Copy the activity again." : "Can't paste an older copy. Copy the activities again.");
      return false;
    }
    if (scope && !canAddCopies(scope.slot, snapshot.activities.length)) {
      setStatus(`Can't paste here. ${scope.slot.label} holds only one activity.`);
      return false;
    }
    return applySnapshot(
      snapshot,
      snapshot.activities.length === 1 ? "Pasted 1 activity." : `Pasted ${snapshot.activities.length} activities.`,
      place
    );
  }, [applySnapshot, definitionId, disabled, originKey, resourceKind, scope, setStatus]);

  /** Whether pasting does something, or at least can say why not. */
  const hasCopy = () => {
    if (clipboardRef.current) return true;
    const origin = readActivityCopyOrigin(originKey);
    return !!origin && refusedPasteStatus(origin, definitionId, resourceKind) !== null;
  };

  const duplicate = useCallback((nodeIds: string[] = selectedNodeIds) => {
    const snapshot = snapshotFrom(nodeIds);
    if (!snapshot) return false;
    if (scope && !canDuplicate) {
      setStatus(`Can't duplicate here. ${scope.slot.label} holds only one activity.`);
      // The refusal answers the shortcut, which the browser would otherwise take as "bookmark this page".
      return true;
    }
    clipboardRef.current = snapshot;
    copyIdRef.current = rememberActivityCopyOrigin(originKey, { resourceKind, definitionId, count: snapshot.activities.length, tabId: currentActivityClipboardTabId() }).copyId;
    return applySnapshot(
      snapshot,
      snapshot.activities.length === 1 ? "Duplicated 1 activity." : `Duplicated ${snapshot.activities.length} activities.`,
      { insertAfterNodeId: snapshot.activities.at(-1)?.nodeId }
    );
  }, [applySnapshot, canDuplicate, definitionId, originKey, resourceKind, scope, selectedNodeIds, setStatus, snapshotFrom]);

  return {
    copy,
    paste,
    hasCopy,
    duplicate,
    canDuplicate
  };
}
