import type { WorkflowEditorDocumentAdapter } from "./WorkflowEditorDocumentAdapter";
import { useCallback, useLayoutEffect, useRef, useState } from "react";
import { useStudioWorkspaceRetainedEffect, type StudioEndpointContext } from "@elsa-workflows/studio-sdk";
import type { WorkflowDraft } from "../workflow-model/workflowTypes";
import { updateDraft } from "../workflow-model/workflowDesignApi";
import { autosaveDelayMs } from "./constants";
import { describeWorkflowError, getDraftSignature } from "./editorHelpers";
import type { WorkflowEditorError } from "./editorTypes";
import type { WorkflowDraftRecipe } from "./workflowDocument";
import type { WorkflowLineageHold } from "./useDraftHistory";

/** What happened to the author's last changes to the draft. */
export type WorkflowSaveState = { state: "saving" } | { state: "saved"; at?: string } | { state: "unsaved" } | { state: "failed"; error: WorkflowEditorError };

interface WorkflowPersistenceParams {
  context: StudioEndpointContext;
  draft: WorkflowDraft | null;
  documentAdapter?: WorkflowEditorDocumentAdapter;
  autosaveEnabledByDefault?: boolean;
  editDraft(recipe: WorkflowDraftRecipe): void;
  /** Reconcile an acknowledged live edit with history before adopting the server's normalized representation. */
  onSaveReconciled?(requested: WorkflowDraft, saved: WorkflowDraft): void;
  /**
   * The designer-history autosave hold for reviewed Operation Batches (spec 1193 FR-010): autosave is skipped while the
   * current history position's line holds a batch the user has not explicitly saved, and an explicit save that covers
   * the live draft marks the batches of that line as saved.
   */
  lineageHold?: WorkflowLineageHold;
}

interface SaveDraftOptions {
  /** The history line captured together with the snapshot. */
  lineage?: Iterable<string>;
  /** Saved by the editor itself, so a hold for the user's review can still stop it and does not end with it. */
  automatic?: boolean;
}

// Owns draft persistence: the serialised save queue (so concurrent saves apply in order), the
// last-saved signature that gates autosave, and the debounced autosave effect. `saveDraft` reconciles
// the server copy back into the live draft via the document reducer; `markSaved` lets the loader seed
// the baseline so a freshly loaded draft doesn't immediately autosave.
export function useWorkflowPersistence({ context, draft, documentAdapter, autosaveEnabledByDefault = true, editDraft, onSaveReconciled, lineageHold }: WorkflowPersistenceParams) {
  const onSaveReconciledRef = useRef(onSaveReconciled);
  onSaveReconciledRef.current = onSaveReconciled;
  const lineageHoldRef = useRef(lineageHold);
  lineageHoldRef.current = lineageHold;
  const lineageHeld = lineageHold?.held ?? false;
  const [autosaveEnabled, setAutosaveEnabled] = useState(autosaveEnabledByDefault);
  const [autosavePaused, setAutosavePaused] = useState(false);
  const reviewHoldRef = useRef(false);
  const reviewHoldGenerationRef = useRef(0);
  const [reviewHeld, setReviewHeld] = useState(false);
  const holdForReview = useCallback((hold: boolean) => { const previous = reviewHoldRef.current; reviewHoldGenerationRef.current++; reviewHoldRef.current = hold; setReviewHeld(hold); return previous; }, []);
  const [saving, setSaving] = useState(false);
  const [autosaveScheduled, setAutosaveScheduled] = useState(false);
  const [saveFailure, setSaveFailure] = useState<WorkflowEditorError | null>(null);
  const [savedAt, setSavedAt] = useState<string>();
  const lastSavedDraftSignatureRef = useRef("");
  const [persistedDraft, setPersistedDraft] = useState<WorkflowDraft | null>(null);
  const saveRequestIdRef = useRef(0);
  const saveQueueRef = useRef<Promise<unknown>>(Promise.resolve());
  const queuedSavesRef = useRef(0);
  // Keep the latest draft addressable so flushPendingSave can persist unsaved edits without a stale closure.
  const latestDraftRef = useRef<WorkflowDraft | null>(draft);
  latestDraftRef.current = draft;
  /** Whether this is the content that was saved last. */
  const isSaved = useCallback((draft: WorkflowDraft) => getDraftSignature(draft) === lastSavedDraftSignatureRef.current, []);
  const hasUnsavedEdits = useCallback(() => latestDraftRef.current !== null && !isSaved(latestDraftRef.current), [isSaved]);

  const markSaved = useCallback((savedDraft: WorkflowDraft | null) => {
    reviewHoldGenerationRef.current++;
    reviewHoldRef.current = false; setReviewHeld(false);
    lastSavedDraftSignatureRef.current = savedDraft ? getDraftSignature(savedDraft) : "";
    setPersistedDraft(savedDraft);
    setSaveFailure(null);
    setSavedAt(undefined);
  }, []);

  /** The server holds another draft than the editor shows, so what it shows has to be saved again. */
  const markUnsaved = useCallback(() => {
    lastSavedDraftSignatureRef.current = "";
    setPersistedDraft(null);
  }, []);

  /**
   * Saves a snapshot. A caller that captured a snapshot of (or derived one from) the live draft declares the history line
   * it captured together with it in `options.lineage`; without one a save of anything but the live draft writes an
   * unknown line, which clears the batch saved set.
   */
  const saveDraft = useCallback(async (draftSnapshot: WorkflowDraft, options?: SaveDraftOptions) => {
    // Capture when requested, before waiting in the queue. An old save cannot release a newer
    // reviewed edit, even when that old request only starts after the new hold was acquired.
    const requestedReviewGeneration = reviewHoldGenerationRef.current;
    const requestedSignature = getDraftSignature(draftSnapshot);
    // The line of the state this save writes, captured when the save is requested: the caller's declared line for a
    // snapshot it captured together with that line, else the live line's when it saves the live draft, else not known
    // (null). The live match is by signature: edits that return to the line's content and are then saved explicitly
    // mark its batches saved without writing anything new, which is harmless, as the owner then holds content equal
    // to what the line represents.
    const requestedLive = latestDraftRef.current;
    const writtenLineage = options?.lineage ? [...options.lineage]
      : requestedLive && getDraftSignature(requestedLive) === requestedSignature ? [...(lineageHoldRef.current?.lineage() ?? [])] : null;
    const queuedSave = async () => {
      if (options?.automatic && (reviewHoldRef.current || lineageHoldRef.current?.isHeld())) return draftSnapshot;
      const requestId = ++saveRequestIdRef.current;
      setSaveFailure(null);
      try {
        const saved = await (documentAdapter?.save ?? updateDraft)(context, draftSnapshot);
        const savedSignature = getDraftSignature(saved);
        lastSavedDraftSignatureRef.current = savedSignature;
        setPersistedDraft(saved);
        setSavedAt(new Date().toISOString());
        const live = latestDraftRef.current;
        const coversLiveDraft = live?.id === draftSnapshot.id && live.definitionId === draftSnapshot.definitionId && getDraftSignature(live) === requestedSignature;
        if (coversLiveDraft) onSaveReconciledRef.current?.(draftSnapshot, saved);
        const coversReviewGeneration = requestedReviewGeneration === reviewHoldGenerationRef.current;
        if (!options?.automatic && coversLiveDraft && coversReviewGeneration) { reviewHoldRef.current = false; setReviewHeld(false); }
        // An explicit save marks the batches of the line it wrote, even when the author kept editing while it was in flight:
        // those later edits stay unsaved on their own, and autosave as usual unless they bring a new batch.
        lineageHoldRef.current?.recordSave(writtenLineage, !options?.automatic);
        // Reconcile the just-persisted draft: if the live draft still matches what we sent, adopt the
        // server copy wholesale; otherwise the author kept editing, so only fold in the fresh validation.
        editDraft(({ draft: current }) => {
          if (!current || current.id !== saved.id) return null;
          return getDraftSignature(current) === requestedSignature
            ? saved
            : { ...current, validationErrors: saved.validationErrors };
        });
        return saved;
      } catch (e) {
        if (requestId === saveRequestIdRef.current) {
          setSaveFailure(describeWorkflowError(e, "The server did not accept them."));
        }
        throw e;
      }
    };
    queuedSavesRef.current += 1;
    setSaving(true);
    const queued = saveQueueRef.current.then(queuedSave, queuedSave).finally(() => {
      queuedSavesRef.current -= 1;
      if (queuedSavesRef.current === 0) setSaving(false);
    });
    saveQueueRef.current = queued.catch(() => undefined);
    return queued;
  }, [context, documentAdapter, editDraft]);

  // Settles pending persistence before a publish review: persists the latest draft when it has unsaved
  // edits (so the review captures the same state that will be saved), then awaits the whole save queue.
  // Guarantees "Review & publish" acts on a consistent, saved snapshot instead of silently no-opping.
  const flushPendingSave = useCallback(async () => {
    const current = latestDraftRef.current;
    if (current && hasUnsavedEdits()) {
      await saveDraft(current);
    }
    await saveQueueRef.current.catch(() => undefined);
  }, [hasUnsavedEdits, saveDraft]);

  const savesByItself = autosaveEnabled && !autosavePaused && !reviewHeld && !lineageHeld;
  const savesByItselfRef = useRef(savesByItself);
  savesByItselfRef.current = savesByItself;
  const autosaveTimeoutRef = useRef<number | undefined>(undefined);
  // An edit is also saved after its workspace tab went to the background.
  useStudioWorkspaceRetainedEffect(() => {
    if (!savesByItself || !draft) return;

    if (isSaved(draft)) return;

    setAutosaveScheduled(true);
    autosaveTimeoutRef.current = window.setTimeout(() => {
      setAutosaveScheduled(false);
      // The save itself reports a failure to the user.
      void saveDraft(draft, { automatic: true }).catch(() => undefined);
    }, autosaveDelayMs);
    return () => { window.clearTimeout(autosaveTimeoutRef.current); setAutosaveScheduled(false); };
  }, [savesByItself, draft, isSaved, saveDraft]);

  /**
   * Ends the saves that run or are due, for an author who leaves, together with the edits made meanwhile. Returns false
   * when edits are left: a save failed, or the author saves by hand.
   */
  const settleSaves = useCallback(async () => {
    window.clearTimeout(autosaveTimeoutRef.current);
    setAutosaveScheduled(false);
    let written = "";
    for (;;) {
      await saveQueueRef.current;
      const current = latestDraftRef.current;
      const signature = current ? getDraftSignature(current) : written;
      if (signature === written || signature === lastSavedDraftSignatureRef.current) return true;
      if (!current || !savesByItselfRef.current) return false;
      try { await saveDraft(current); } catch { return false; }
      written = signature;
    }
  }, [saveDraft]);

  // An edit back to the saved version leaves nothing that could not be saved.
  useLayoutEffect(() => {
    if (draft && isSaved(draft)) setSaveFailure(null);
  }, [draft, isSaved]);

  const saveState: WorkflowSaveState = saving || autosaveScheduled ? { state: "saving" }
    : saveFailure ? { state: "failed", error: saveFailure }
    : draft && (!persistedDraft || getDraftSignature(draft) !== getDraftSignature(persistedDraft)) ? { state: "unsaved" }
    : { state: "saved", at: savedAt };

  return { persistedDraft, holdForReview, reviewHeld, saveDraft, flushPendingSave, isSaved, hasUnsavedEdits, saveState, saving, settleSaves, autosaveEnabled, setAutosaveEnabled, autosavePaused, setAutosavePaused, markSaved, markUnsaved };
}
