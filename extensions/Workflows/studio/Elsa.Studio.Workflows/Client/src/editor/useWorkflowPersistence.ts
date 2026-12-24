import type { WorkflowEditorDocumentAdapter } from "./WorkflowEditorDocumentAdapter";
import { useCallback, useEffect, useRef, useState, type Dispatch, type SetStateAction } from "react";
import { studioNavigationRequestedEvent, type StudioEndpointContext } from "@elsa-workflows/studio-sdk";
import type { WorkflowDraft } from "../workflow-model/workflowTypes";
import { updateDraft } from "../workflow-model/workflowDesignApi";
import { autosaveDelayMs } from "./constants";
import { describeWorkflowError, getDraftSignature } from "./editorHelpers";
import type { WorkflowErrorInput } from "./editorTypes";
import type { WorkflowDraftRecipe } from "./workflowDocument";
import type { WorkflowLineageHold } from "./useDraftHistory";

interface WorkflowPersistenceParams {
  context: StudioEndpointContext;
  draft: WorkflowDraft | null;
  documentAdapter?: WorkflowEditorDocumentAdapter;
  autosaveEnabledByDefault?: boolean;
  editDraft(recipe: WorkflowDraftRecipe): void;
  /** Reconcile an acknowledged live edit with history before adopting the server's normalized representation. */
  onSaveReconciled?(requested: WorkflowDraft, saved: WorkflowDraft): void;
  /** The editor's status setter; an updater lets a dropped autosave release only the status it wrote itself. */
  setStatus: Dispatch<SetStateAction<string>>;
  setError(value: WorkflowErrorInput): void;
  /**
   * The designer-history autosave hold for reviewed Operation Batches (spec 1193 FR-010): autosave is skipped while the
   * current history position's line holds a batch the user has not explicitly saved, and an explicit save that covers
   * the live draft marks the batches of that line as saved.
   */
  lineageHold?: WorkflowLineageHold;
}

const autosavingStatus = "Autosaving...";

// Owns draft persistence: the serialised save queue (so concurrent saves apply in order), the
// last-saved signature that gates autosave, and the debounced autosave effect. `saveDraft` reconciles
// the server copy back into the live draft via the document reducer; `markSaved` lets the loader seed
// the baseline so a freshly loaded draft doesn't immediately autosave.
export function useWorkflowPersistence({ context, draft, documentAdapter, autosaveEnabledByDefault = true, editDraft, onSaveReconciled, setStatus, setError, lineageHold }: WorkflowPersistenceParams) {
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
  const lastSavedDraftSignatureRef = useRef("");
  const [persistedDraft, setPersistedDraft] = useState<WorkflowDraft | null>(null);
  const saveRequestIdRef = useRef(0);
  const saveQueueRef = useRef<Promise<unknown>>(Promise.resolve());
  const inFlightSavesRef = useRef(0);
  const queuedSavesRef = useRef(0);
  // Keep the latest draft addressable so flushPendingSave can persist unsaved edits without a stale closure.
  const latestDraftRef = useRef<WorkflowDraft | null>(draft);
  latestDraftRef.current = draft;
  // Each scheduled autosave takes a token and shows "Autosaving..." until it ends. A save that ends reporting its own
  // status replaces it; one that ends without (cancelled before the debounce, skipped under a hold, or a save whose
  // result no longer covers the live draft or review) clears it, provided no newer autosave has been scheduled since and
  // no other action has replaced the status.
  const autosaveTokenRef = useRef(0);
  const releaseAutosavingStatus = useCallback((token: number) => {
    if (token === autosaveTokenRef.current) setStatus(current => current === autosavingStatus ? "" : current);
  }, [setStatus]);

  useEffect(() => {
    const preventNavigation = (event: Event) => {
      const current = latestDraftRef.current;
      if (queuedSavesRef.current > 0 || current && getDraftSignature(current) !== lastSavedDraftSignatureRef.current) event.preventDefault();
    };
    window.addEventListener(studioNavigationRequestedEvent, preventNavigation);
    window.addEventListener("beforeunload", preventNavigation);
    return () => {
      window.removeEventListener(studioNavigationRequestedEvent, preventNavigation);
      window.removeEventListener("beforeunload", preventNavigation);
    };
  }, []);

  const markSaved = useCallback((savedDraft: WorkflowDraft | null) => {
    reviewHoldGenerationRef.current++;
    reviewHoldRef.current = false; setReviewHeld(false);
    lastSavedDraftSignatureRef.current = savedDraft ? getDraftSignature(savedDraft) : "";
    setPersistedDraft(savedDraft);
  }, []);

  /**
   * Saves a snapshot. A caller that captured a snapshot of (or derived one from) the live draft declares the history line
   * it captured together with it in `options.lineage`; without one a save of anything but the live draft writes an
   * unknown line, which clears the batch saved set.
   */
  const saveDraft = useCallback(async (draftSnapshot: WorkflowDraft, savedStatus: string, options?: { lineage?: Iterable<string> }) => {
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
      if (savedStatus === "Autosaved" && (reviewHoldRef.current || lineageHoldRef.current?.isHeld())) return draftSnapshot;
      const requestId = ++saveRequestIdRef.current;
      setError("");
      inFlightSavesRef.current += 1;
      setSaving(true);
      try {
        const saved = await (documentAdapter?.save ?? updateDraft)(context, draftSnapshot);
        const savedSignature = getDraftSignature(saved);
        lastSavedDraftSignatureRef.current = savedSignature;
        setPersistedDraft(saved);
        const live = latestDraftRef.current;
        const coversLiveDraft = live?.id === draftSnapshot.id && live.definitionId === draftSnapshot.definitionId && getDraftSignature(live) === requestedSignature;
        if (coversLiveDraft) onSaveReconciledRef.current?.(draftSnapshot, saved);
        const coversReviewGeneration = requestedReviewGeneration === reviewHoldGenerationRef.current;
        if (savedStatus !== "Autosaved" && coversLiveDraft && coversReviewGeneration) { reviewHoldRef.current = false; setReviewHeld(false); }
        // An explicit save marks the batches of the line it wrote, even when the author kept editing while it was in flight:
        // those later edits stay unsaved on their own, and autosave as usual unless they bring a new batch.
        lineageHoldRef.current?.recordSave(writtenLineage, savedStatus !== "Autosaved");
        // Reconcile the just-persisted draft: if the live draft still matches what we sent, adopt the
        // server copy wholesale; otherwise the author kept editing, so only fold in the fresh validation.
        editDraft(({ draft: current }) => {
          if (!current || current.id !== saved.id) return null;
          return getDraftSignature(current) === requestedSignature
            ? saved
            : { ...current, validationErrors: saved.validationErrors };
        });
        if (requestId === saveRequestIdRef.current && coversLiveDraft && coversReviewGeneration) setStatus(savedStatus);
        return saved;
      } catch (e) {
        if (requestId === saveRequestIdRef.current) {
          setStatus("");
          setError(describeWorkflowError(e, "Could not save the workflow draft."));
        }
        throw e;
      } finally {
        inFlightSavesRef.current -= 1;
        if (inFlightSavesRef.current === 0) setSaving(false);
      }
    };
    queuedSavesRef.current += 1;
    const queued = saveQueueRef.current.then(queuedSave, queuedSave).finally(() => { queuedSavesRef.current -= 1; });
    saveQueueRef.current = queued.catch(() => undefined);
    return queued;
  }, [context, documentAdapter, editDraft, setStatus, setError]);

  // Settles pending persistence before a publish review: persists the latest draft when it has unsaved
  // edits (so the review captures the same state that will be saved), then awaits the whole save queue.
  // Guarantees "Review & publish" acts on a consistent, saved snapshot instead of silently no-opping.
  const flushPendingSave = useCallback(async () => {
    const current = latestDraftRef.current;
    if (current && getDraftSignature(current) !== lastSavedDraftSignatureRef.current) {
      await saveDraft(current, "Saved");
    }
    await saveQueueRef.current.catch(() => undefined);
  }, [saveDraft]);

  useEffect(() => {
    if (!autosaveEnabled || autosavePaused || reviewHeld || lineageHeld || !draft) return;

    const draftSignature = getDraftSignature(draft);
    if (draftSignature === lastSavedDraftSignatureRef.current) return;

    const token = ++autosaveTokenRef.current;
    const release = () => releaseAutosavingStatus(token);
    setStatus(autosavingStatus);
    let fired = false;
    const timeoutId = window.setTimeout(() => {
      fired = true;
      if (reviewHoldRef.current || lineageHoldRef.current?.isHeld()) { release(); return; }
      void saveDraft(draft, "Autosaved").then(release, release);
    }, autosaveDelayMs);

    // Before the timer fires, cancelling drops this autosave; after, its save settles and releases it. A new edit re-runs
    // this effect, which takes a new token and shows "Autosaving..." again in the same commit.
    return () => { window.clearTimeout(timeoutId); if (!fired) release(); };
  }, [autosaveEnabled, autosavePaused, reviewHeld, lineageHeld, draft, saveDraft, setStatus, releaseAutosavingStatus]);

  return { persistedDraft, holdForReview, reviewHeld, saveDraft, flushPendingSave, saving, autosaveEnabled, setAutosaveEnabled, autosavePaused, setAutosavePaused, markSaved };
}
