import { useCallback, useRef, useState, type SetStateAction } from "react";
import { getNotifications, notifySuccess, useNotificationGuard } from "../shared/notifications";
import type { StudioEndpointContext } from "@elsa-workflows/studio-sdk";
import type { ActivityCatalogItem, ValidationError, WorkflowDefinitionDetails, WorkflowDraft, WorkflowExecutionInputs, WorkflowTestRunStart, WorkflowTestRunView } from "../workflow-model/workflowTypes";
import { isCurrentPublicationSnapshot, readTriggerPlacementErrors } from "../validation/triggerPlacementValidation";
import {
  getWorkflowDefinitionVersion,
  getWorkflowPromotionVersionCapabilities,
  getDraft,
  preflightDraftPromotion,
  promoteDraft
} from "../workflow-model/workflowDesignApi";
import {
  getPublicationPolicy,
  isPublishingActivation,
  listPublicationSlots,
  preflightPublication,
  preflightPublicationSnapshot,
  publishVersion,
  startWorkflowDraftTestRun,
  type PublicationIntent
} from "../publishing/publishingApi";
import { getDraftValidations } from "../validation/draftValidationsApi";
import { decorateConversionDiagnostic } from "../activity-properties/conversionSettings";
import { buildExportPayload, downloadWorkflowJson } from "../workflow-model/workflowSerialization";
import {
  createDraftSnapshotId,
  describeWorkflowError,
  extractExpressionValidationDiagnosticMessages,
  getDraftSignature,
  isRejectedTestRun,
  readWorkflowErrorPayload
} from "./editorHelpers";
import type { WorkflowEditorOperation, WorkflowErrorInput, WorkflowTestRunState } from "./editorTypes";
import {
  anonymousArtifactFileName,
  describeExecutableArtifactExportFailure,
  downloadExecutableArtifact,
  publishFirstMessage,
  type PublishedExecutableTarget
} from "../executables/useExecutableArtifactExport";
import {
  createPublicationReview,
  publicationBlockedMessage,
  publicationIntentFor,
  publicationPreflightMatchesIntent,
  splitPublicationValidations,
  withLocalValidationErrors,
  withPublicationWarnings,
  type PublicationReviewState,
  type PublicationVersionSelection
} from "../publishing/publicationReview";

const triggerPlacementReviewFailure = "Review the trigger placement in the list of issues. No version was promoted or published.";

interface WorkflowOperationsParams {
  context: StudioEndpointContext;
  notificationScope?: object;
  draft: WorkflowDraft | null;
  details: WorkflowDefinitionDetails | null;
  catalog: ActivityCatalogItem[];
  busy: boolean;
  /**
   * The published version whose compiled artifact can be exported (foundation #1304), or null when the
   * workflow has no published version or the server does not advertise the export relation.
   */
  publishedExecutable?: PublishedExecutableTarget | null;
  saveDraft(draft: WorkflowDraft, options?: { lineage?: Iterable<string> }): Promise<WorkflowDraft>;
  /** The live history line, captured together with the publication review snapshot (spec 1193 FR-010). */
  lineage?(): Iterable<string>;
  flushPendingSave(): Promise<void>;
  reload(options?: { shouldLoadDraft(): boolean }): Promise<void>;
  startTestRun(testRun: WorkflowTestRunState): void;
  updateTestRunResult?(testRun: WorkflowTestRunState): void;
  setPublishedArtifact(id: string | null): void;
  setOperation(operation: SetStateAction<WorkflowEditorOperation>): void;
  setStatus(value: SetStateAction<string>): void;
  setError(value: WorkflowErrorInput): void;
  /** Opens the panel beside the canvas on one of its tabs. */
  showPanel(id: string): void;
  setAutosavePaused(paused: boolean): void;
  onPublicationPlacementRefused?(snapshot: WorkflowDraft, errors: ValidationError[]): void;
  collectLocalValidation?(draft: WorkflowDraft): Promise<ValidationError[]>;
}

// The editor's async command handlers: export JSON, save, promote+publish, and dispatch a transient test
// run. Each guards on `busy`, drives the shared `operation` flag, and reports progress via status/error.
export function useWorkflowOperations({
  context,
  notificationScope = context,
  draft,
  details,
  catalog,
  busy,
  publishedExecutable = null,
  saveDraft,
  lineage,
  flushPendingSave,
  reload,
  startTestRun,
  updateTestRunResult,
  setPublishedArtifact,
  setOperation,
  setStatus,
  setError,
  showPanel,
  setAutosavePaused,
  onPublicationPlacementRefused,
  collectLocalValidation
}: WorkflowOperationsParams) {
  const captureOperationFeedback = useNotificationGuard(notificationScope);
  const exportOwnerRef = useRef({ scope: notificationScope, request: 0 });
  if (exportOwnerRef.current.scope !== notificationScope) exportOwnerRef.current = { scope: notificationScope, request: 0 };
  const [publicationReview, setPublicationReview] = useState<PublicationReviewState | null>(null);
  const latestDraftRef = useRef(draft);
  latestDraftRef.current = draft;
  const publicationReviewRequest = useRef(0);
  const publicationMutationInFlight = useRef(false);
  const publicationPreparationInFlight = useRef(false);
  const [quickPublishing, setQuickPublishing] = useState(false);
  const reportPlacementRefusal = useCallback((error: unknown, snapshot: WorkflowDraft | null) => {
    const errors = readTriggerPlacementErrors(error);
    if (!errors.length || !snapshot) return null;
    if (!isCurrentPublicationSnapshot(latestDraftRef.current, snapshot)) return "stale";
    onPublicationPlacementRefused?.(snapshot, errors);
    return "current";
  }, [onPublicationPlacementRefused]);
  const [expressionValidationWarning, setExpressionValidationWarning] = useState<{
    draft: WorkflowDraft;
    inputs: WorkflowExecutionInputs;
    start: WorkflowTestRunStart;
    startLabel: string;
    workflowInputNames: string[];
    onStarted?: (view: WorkflowTestRunView) => Promise<void>;
  } | null>(null);
  const exportJson = useCallback(() => {
    if (!draft) return;
    const name = details?.definition.name;
    const canNotify = captureOperationFeedback();
    downloadWorkflowJson(buildExportPayload(draft, name), name);
    if (canNotify()) notifySuccess("Exported workflow as JSON.");
  }, [captureOperationFeedback, draft, details]);

  // Distinct from `exportJson` above: that serializes the design draft, this downloads the *compiled*
  // artifact closure the server produced for the published version (foundation #1304). The payload is
  // saved exactly as it arrived — Studio never assembles or reshapes a closure (FR-C-004).
  const exportExecutableArtifact = useCallback(async () => {
    if (busy) return;
    if (!publishedExecutable) {
      setError({ message: publishFirstMessage });
      return;
    }
    const canNotify = captureOperationFeedback();
    const owner = exportOwnerRef.current;
    const request = ++owner.request;
    const ownsExport = () => exportOwnerRef.current === owner && owner.request === request;
    setOperation("exportingArtifact");
    setStatus("Exporting executable artifact...");
    setError("");
    try {
      const fileName = await downloadExecutableArtifact(context, publishedExecutable);
      // Both name segments come from the root artifact's identity; the double fallback means it carried
      // none, which is worth saying rather than shipping an anonymous file as if it were normal.
      if (ownsExport()) {
        if (fileName === anonymousArtifactFileName) setStatus(`Exported ${fileName} — the artifact carried no definition id or version.`);
        if (canNotify()) notifySuccess(`Exported executable artifact as ${fileName}.`);
      }
    } catch (e) {
      if (ownsExport()) setError(describeExecutableArtifactExportFailure(e));
    } finally {
      // A retained tab still needs its operation cleared after its notification visit retires.
      if (ownsExport()) {
        setOperation(current => current === "exportingArtifact" ? "idle" : current);
        setStatus(current => current === "Exporting executable artifact..." ? "" : current);
      }
    }
  }, [busy, captureOperationFeedback, context, publishedExecutable, setError, setOperation, setStatus]);

  /** Saves this render's draft; a caller that captured the history line when the author acted passes it. */
  const save = useCallback(async (options?: { lineage?: Iterable<string> }) => {
    if (!draft || busy) return;
    // A caller that captured the history line when the author acted passes it; otherwise saveDraft decides the line
    // by comparing this draft with the live one, so a stale render's draft is never credited with the live line.
    const line = options?.lineage ? [...options.lineage] : undefined;
    setOperation("saving");
    try {
      await saveDraft(draft, { lineage: line });
    } catch {
      // The save state tells the user.
    } finally {
      setOperation("idle");
    }
  }, [draft, busy, saveDraft, setOperation]);

  const reviewPublication = useCallback(async (
    review: PublicationReviewState,
    intent: PublicationIntent,
    versionSelection: PublicationVersionSelection
  ) => {
    const request = ++publicationReviewRequest.current;
    setPublicationReview(current => current ? {
      ...current,
      phase: "review",
      intent,
      versionSelection,
      reviewPending: true,
      reviewFailed: false,
      preflight: undefined,
      versionPreflight: undefined,
      failureMessage: undefined
    } : current);
    setError("");
    try {
      const requestedVersion = versionSelection.mode === "exact"
        ? versionSelection.requestedVersion.trim()
        : undefined;
      const { preflight, versionPreflight } = await preflightReview(context, review, intent, requestedVersion);
      if (request !== publicationReviewRequest.current) return;
      setPublicationReview(current => current ? {
        ...current,
        phase: "review",
        intent,
        versionSelection,
        reviewPending: false,
        reviewFailed: false,
        preflight,
        versionPreflight,
        proposedVersion: versionPreflight?.resolvedVersion ?? current.proposedVersion,
        failureMessage: undefined
      } : current);
    } catch (error) {
      if (request !== publicationReviewRequest.current) return;
      const placement = reportPlacementRefusal(error, review.draftSnapshot);
      if (placement) {
        setPublicationReview(null);
        setAutosavePaused(false);
        setStatus("");
        if (placement === "current") setError(triggerPlacementReviewFailure);
        return;
      }
      const reason = decorateConversionDiagnostic(error instanceof Error ? error.message : String(error));
      setPublicationReview(current => current ? {
        ...current,
        phase: "review",
        intent,
        versionSelection,
        reviewPending: false,
        reviewFailed: true,
        preflight: undefined,
        versionPreflight: undefined,
        failureMessage: `Authoritative review failed. No changes were saved, promoted, or published. ${reason}`
      } : current);
      setError(`Could not prepare an authoritative publication review. No changes were saved, promoted, or published. ${reason}`);
    }
  }, [context, reportPlacementRefusal, setAutosavePaused, setError, setStatus]);

  const executePublication = useCallback(async (
    publicationReview: PublicationReviewState,
    intent: PublicationIntent,
    versionSelection: PublicationVersionSelection,
    direct = false
  ) => {
    if (!publicationReview || publicationReview.phase === "success" || publicationReview.publicationUnsupported) return;
    if (intent.action === "sideBySide" && !intent.slotName?.trim()) {
      setError("Enter a meaningful slot name for side-by-side publication.");
      return;
    }
    if (intent.action === "sideBySide" && intent.slotName?.trim().toLowerCase() === "default") {
      setError("The default slot is reserved for replacement publication. Choose another named slot.");
      return;
    }
    if (publicationReview.validationErrors.length) {
      setPublicationReview(current => current ? { ...current, phase: "validationBlocked", intent } : current);
      setError("Resolve validation errors before publishing. No changes were saved or promoted.");
      return;
    }
    const reviewedPreflight = publicationReview.preflight;
    const versionMatches = publicationReview.versionSelection.mode === versionSelection.mode
      && (versionSelection.mode === "automatic"
        || publicationReview.versionSelection.mode === "exact"
        && publicationReview.versionSelection.requestedVersion.trim() === versionSelection.requestedVersion.trim());
    if (publicationReview.reviewPending
      || !publicationPreflightMatchesIntent(reviewedPreflight, intent)
      || !versionMatches) {
      await reviewPublication(publicationReview, intent, versionSelection);
      return;
    }
    if (!reviewedPreflight.canActivate) {
      setError(publicationBlockedMessage(reviewedPreflight));
      return;
    }
    if (publicationReview.versionPreflight && !publicationReview.versionPreflight.isReady) {
      setError("The selected version is not ready for promotion. Resolve the version issue before publishing.");
      return;
    }
    if (publicationMutationInFlight.current) return;
    publicationMutationInFlight.current = true;
    const canNotify = captureOperationFeedback();
    setOperation("publishing");
    setError("");
    // A draft that equals a version is not saved again: Studio writes content of another author in its own way, so the
    // saved draft would differ from the version.
    let promotedVersionId = publicationReview.promotedVersionId;
    let versionId = promotedVersionId ?? publicationReview.versionPreflight?.existingVersionId;
    let savedDraft = publicationReview.savedDraft;
    try {
      if (!versionId) {
        if (!savedDraft) {
          setPublicationReview(current => current ? { ...current, phase: "publishing", progressStep: "saving", intent } : current);
          const justSaved = await saveDraft(publicationReview.draftSnapshot, { lineage: publicationReview.draftLineage });
          savedDraft = justSaved;
          setPublicationReview(current => current ? { ...current, savedDraft: justSaved, draftSnapshot: justSaved, intent } : current);
        }
        const persistedDraft = savedDraft;
        // Only errors block; a warning on the saved draft is listed in the review and publication goes on (spec 261).
        const validationErrors = splitPublicationValidations(persistedDraft.validationErrors).errors;
        if (!persistedDraft.state.rootActivity) validationErrors.unshift("Workflow has no root activity.");
        if (validationErrors.length) {
          setPublicationReview(current => current ? {
            ...current,
            phase: "savedFailure",
            progressStep: undefined,
            validationErrors,
            executableStatus: "blocked",
            savedDraft: persistedDraft,
            draftSnapshot: persistedDraft,
            failureMessage: "The reviewed draft was saved, but validation blocked promotion. No version or publication was created. Close the review, correct the validation errors, and try again.",
            intent
          } : current);
          setStatus("");
          setError("The reviewed draft was saved, but it failed validation and was not promoted or published.");
          return;
        }

        setPublicationReview(current => current ? { ...current, phase: "publishing", progressStep: "promoting", savedDraft: persistedDraft, draftSnapshot: persistedDraft, intent } : current);
        const promoted = await promoteDraft(
          context,
          persistedDraft.id,
          versionSelection.mode === "exact" ? versionSelection.requestedVersion.trim() : undefined);
        versionId = promotedVersionId = promoted.id;
        setPublicationReview(current => current ? { ...current, promotedVersionId, proposedVersion: promoted.version } : current);
      }

      setPublicationReview(current => current ? { ...current, progressStep: "publishing", preflight: reviewedPreflight, intent } : current);
      const published = await publishVersion(context, versionId, {
        ...intent,
        action: reviewedPreflight.resolvedAction,
        slotName: reviewedPreflight.slotName,
        preflightToken: reviewedPreflight.preflightToken
      });
      setPublishedArtifact(published.artifactId);
      setPublicationReview(current => direct ? null : current ? {
        ...current,
        phase: "success",
        progressStep: undefined,
        preflight: reviewedPreflight,
        intent,
        promotedVersionId,
        published
      } : current);
      if (direct) {
        setStatus("");
        if (canNotify()) notifySuccess(`Published to ${published.slotName}`);
      } else {
        setStatus(`Published to ${published.slotName}`);
      }
      try {
        // Direct publication leaves the editor usable. Refresh only if the author has not made
        // newer edits since the published snapshot; autosave will persist those edits after resuming.
        const shouldLoadDraft = () => {
          const currentDraft = latestDraftRef.current;
          const currentSignature = currentDraft && getDraftSignature(currentDraft);
          return currentDraft?.id === publicationReview.draftSnapshot.id
            && (currentSignature === getDraftSignature(publicationReview.draftSnapshot)
              || Boolean(savedDraft && currentSignature === getDraftSignature(savedDraft)));
        };
        await reload({ shouldLoadDraft });
        if (!shouldLoadDraft()) {
          setStatus("Newer edits remain in your draft.");
        }
      } catch (reloadError) {
        setError(`Publication succeeded, but the editor could not refresh: ${reloadError instanceof Error ? reloadError.message : String(reloadError)}`);
      }
      setAutosavePaused(false);
    } catch (e) {
      const placement = reportPlacementRefusal(e, publicationReview.draftSnapshot);
      if (placement) {
        setPublicationReview(null);
        setAutosavePaused(false);
        setStatus("");
        if (placement === "current") setError(`Review the trigger placement in the list of issues. ${promotedVersionId
          ? `Promoted version '${promotedVersionId}' was retained; no publication was activated.`
          : savedDraft ? "The draft was saved; no version was promoted or published." : "No version was promoted or published."}`);
        return;
      }
      setStatus("");
      const failure = describeWorkflowError(e, "Publication failed.");
      const failureMessage = decorateConversionDiagnostic(failure.detail || failure.message);
      const publicationValidationErrors = extractExpressionValidationDiagnosticMessages(e);
      const publicationUnsupported = failure.code === "definition_unsupported";
      if (versionId && isStalePreflightError(e)) {
        setPublicationReview(current => current ? {
          ...current,
          phase: "partialFailure",
          progressStep: undefined,
          promotedVersionId,
          preflight: undefined,
          intent,
          failureMessage: "The reviewed publication target became stale before activation. The version was retained; review the target again before publishing."
        } : current);
      } else if (versionId) {
        setPublicationReview(current => current ? {
          ...current,
          phase: "partialFailure",
          progressStep: undefined,
          promotedVersionId,
          intent,
          ...(publicationValidationErrors.length
            ? { validationErrors: publicationValidationErrors, executableStatus: "blocked" as const }
            : {}),
          publicationUnsupported,
          failureMessage: publicationUnsupported
            ? `${failureMessage} Close this review to edit the workflow.`
            : publicationValidationErrors.length
              ? `Publication was blocked by ${publicationValidationErrors.length} expression validation error${publicationValidationErrors.length === 1 ? "" : "s"} (listed above). The version was retained; correct the expressions, then review and publish again.`
              : `Publication failed: ${failureMessage}. The version was retained; retry Publish or close this review and publish it later.`
        } : current);
      } else if (savedDraft) {
        const failedSavedDraft = savedDraft;
        // A validation-only 409 from promotion carries the enriched error list (foundation #937); surface
        // it so the dialog shows what to fix instead of only a count. Falls back to the retry copy otherwise.
        const promotionValidationErrors = parsePromotionValidationErrors(e);
        setPublicationReview(current => current ? {
          ...current,
          phase: "savedFailure",
          progressStep: undefined,
          savedDraft: failedSavedDraft,
          draftSnapshot: failedSavedDraft,
          ...(promotionValidationErrors.length
            ? { validationErrors: promotionValidationErrors, executableStatus: "blocked" as const }
            : {}),
          intent,
          failureMessage: promotionValidationErrors.length
            ? `The reviewed draft was saved, but promotion was refused by ${promotionValidationErrors.length} validation error${promotionValidationErrors.length === 1 ? "" : "s"} (listed above). Correct them, then review and publish again. No version or publication was created.`
            : `The reviewed draft was saved, but promotion failed: ${failureMessage}. No version or publication was created. Retry Publish to promote the already-saved snapshot.`
        } : current);
      } else {
        setPublicationReview(current => current ? { ...current, phase: "review", progressStep: undefined, intent } : current);
      }
      setError(failureMessage);
    } finally {
      publicationMutationInFlight.current = false;
      setOperation("idle");
    }
  }, [captureOperationFeedback, context, reload, reportPlacementRefusal, reviewPublication, saveDraft, setAutosavePaused, setError, setOperation, setPublishedArtifact, setStatus]);

  const confirmPublication = useCallback(async (
    intent: PublicationIntent,
    versionSelection: PublicationVersionSelection = publicationReview?.versionSelection ?? { mode: "automatic" }
  ) => {
    if (publicationReview) await executePublication(publicationReview, intent, versionSelection);
  }, [executePublication, publicationReview]);

  const preparePublication = useCallback(async (mode: "publish" | "review" = "review") => {
    if (!draft || busy || publicationPreparationInFlight.current || publicationMutationInFlight.current) return;
    publicationPreparationInFlight.current = true;
    setAutosavePaused(true);
    setOperation("publicationPreflight");
    setStatus("");
    setError("");
    // Settle any in-flight or pending autosave before capturing the review snapshot. Previously a save
    // racing the review left "Review & publish" appearing to do nothing; now it awaits.
    // The snapshot is this render's draft; its history line is captured now with it, before any await, since the author
    // may Undo or Redo while the save settles or the review is open.
    const draftLineage = lineage ? [...lineage()] : undefined;
    let draftSnapshot: WorkflowDraft | null = null;
    try {
      await flushPendingSave();
      draftSnapshot = structuredClone(draft);
      // Policy and preflight reads never promote a version. Both actions use the same snapshot
      // and authoritative evidence; only direct Publish proceeds without an author review dialog.
      const [policy, slotsView, versionCapabilities] = await Promise.all([
        getPublicationPolicy(context, draftSnapshot.definitionId),
        listPublicationSlots(context, draftSnapshot.definitionId),
        getWorkflowPromotionVersionCapabilities(context)
      ]);
      const slots = slotsView.available ? slotsView.slots : [];
      // Only a publishing-sourced activation has a design version. A slot occupied by another activation
      // source stays in the review as occupied, without a version, rather than failing the review.
      const publishedSlots = slots.filter(isPublishingActivation);
      const incompleteSlot = publishedSlots.find(slot => !slot.publication?.versionId);
      if (incompleteSlot) throw new Error(`Publication slot '${incompleteSlot.slotName}' did not include its active version.`);
      const versionsById = new Map<string, Awaited<ReturnType<typeof getWorkflowDefinitionVersion>>>();
      await Promise.all(publishedSlots.map(async slot => {
        const versionId = slot.publication!.versionId;
        if (!versionsById.has(versionId)) versionsById.set(versionId, await getWorkflowDefinitionVersion(context, versionId));
      }));
      const slotVersions = Object.fromEntries(publishedSlots.map(slot => [slot.slotName, versionsById.get(slot.publication!.versionId)!]));
      let review = createPublicationReview({
        draft: draftSnapshot,
        details,
        policy,
        slots,
        slotsUnavailableReason: slotsView.available ? undefined : slotsView.reason,
        slotVersions,
        catalog
      });
      review.versionPreflightSupported = versionCapabilities.preflight;
      review.exactVersionSupported = versionCapabilities.exact;
      review.draftLineage = draftLineage;
      // Spec 261 FR-515: list the server's validation warnings (for example a replay-safe compensation step) in the
      // review. They never block; a host without the validations relation, or a failed read, shows none.
      review = withPublicationWarnings(review, await getDraftValidations(context, draftSnapshot.id).catch(() => null));
      if (collectLocalValidation) review = withLocalValidationErrors(review, await collectLocalValidation(draftSnapshot));
      if (!review.validationErrors.length && !(review.intent.action === "sideBySide" && !review.intent.slotName)) {
        const intent = publicationIntentFor(review, review.intent.action ?? "replace", review.intent.slotName ?? review.policy.defaultSlotName);
        const { preflight, versionPreflight } = await preflightReview(context, review, intent);
        review = {
          ...review,
          intent,
          preflight,
          versionPreflight,
          proposedVersion: versionPreflight?.resolvedVersion ?? review.proposedVersion
        };
      }
      const canPublishDirectly = mode === "publish"
        && !review.validationErrors.length
        && !review.slotsUnavailableReason
        && publicationPreflightMatchesIntent(review.preflight, review.intent)
        && review.preflight.canActivate
        && (!review.versionPreflight || review.versionPreflight.isReady);
      if (canPublishDirectly) setQuickPublishing(true);
      setPublicationReview(review);
      if (canPublishDirectly) {
        await executePublication(review, review.intent, review.versionSelection, true);
      } else {
        setStatus(mode === "publish" ? "Publication needs review." : "");
      }
    } catch (error) {
      const placement = reportPlacementRefusal(error, draftSnapshot);
      if (placement === "stale") {
        setPublicationReview(null);
        setAutosavePaused(false);
        setStatus("");
        return;
      }
      setPublicationReview(null);
      setAutosavePaused(false);
      setStatus("");
      setError(placement === "current"
        ? triggerPlacementReviewFailure
        : `Could not prepare a trustworthy publication review. No version was promoted or published. ${error instanceof Error ? error.message : String(error)}`);
    } finally {
      publicationPreparationInFlight.current = false;
      setQuickPublishing(false);
      setOperation("idle");
    }
  }, [collectLocalValidation, draft, details, catalog, busy, context, executePublication, flushPendingSave, lineage, reportPlacementRefusal, setAutosavePaused, setError, setOperation, setStatus]);

  const dismissPublicationReview = useCallback(() => {
    publicationReviewRequest.current += 1;
    setPublicationReview(null);
    setAutosavePaused(false);
    if (publicationReview?.phase === "success") {
      setStatus(current => current === `Published to ${publicationReview.published?.slotName}` ? "" : current);
    }
  }, [publicationReview, setAutosavePaused, setStatus]);

  const cancelPublication = useCallback(() => {
    dismissPublicationReview();
    if (publicationReview?.phase === "success") return;
    setStatus(publicationReview?.promotedVersionId
      ? "Publication review closed; the promoted version remains available."
      : publicationReview?.savedDraft
        ? "Publication review closed; the draft was saved, but no version was promoted or published."
        : "Publication cancelled; no changes were saved, promoted, or published.");
  }, [dismissPublicationReview, publicationReview, setStatus]);

  const openPublishedExecutable = useCallback(() => {
    dismissPublicationReview();
    showPanel("artifacts");
  }, [dismissPublicationReview, showPanel]);

  const dispatchTestRun = useCallback(async (
    draftSnapshot: WorkflowDraft,
    inputs: WorkflowExecutionInputs,
    start: WorkflowTestRunStart = { kind: "direct" },
    startLabel = "Direct start",
    workflowInputNames: string[] = [],
    onStarted?: (view: WorkflowTestRunView) => Promise<void>,
    acknowledgeUnavailableExpressionValidation = false
  ): Promise<WorkflowTestRunView | null> => {
    const canNotify = captureOperationFeedback();
    draftSnapshot = structuredClone(draftSnapshot);
    const draftSignature = getDraftSignature(draftSnapshot);
    setStatus("");
    try {
      setOperation("testRunPreparing");
      const snapshotId = createDraftSnapshotId(draftSnapshot);

      setOperation("testRunStarting");
      const nextTestRun = await startWorkflowDraftTestRun(context, {
        definitionId: draftSnapshot.definitionId,
        snapshotId,
        state: draftSnapshot.state,
        layout: draftSnapshot.layout,
        activityPresentation: draftSnapshot.activityPresentation,
        inputs,
        start,
        acknowledgeUnavailableExpressionValidation
      });
      if (isExpressionValidationUnavailable(nextTestRun) && !acknowledgeUnavailableExpressionValidation) {
        setExpressionValidationWarning({ draft: draftSnapshot, inputs, start, startLabel, workflowInputNames, onStarted });
        setStatus("Expression validation is unavailable. Confirmation is required before this Test Run can proceed.");
        return null;
      }
      startTestRun({ draftSignature, startedHere: true, snapshot: draftSnapshot, endpointContext: context, view: nextTestRun, startLabel, workflowInputNames });
      showPanel("runtime");
      const rejected = isRejectedTestRun(nextTestRun);
      const runtimeIssue = nextTestRun.commandDispatchStatus === "AcceptedButFaulted" || (nextTestRun.incidentCount ?? 0) > 0;
      const prepared = nextTestRun.status === "Prepared" && !nextTestRun.workflowExecutionId;
      const deferred = nextTestRun.status === "DispatchDeferred";
      const duplicate = nextTestRun.status === "DispatchDuplicate";
      // Runtime and the attached-run status retain progress and problems after this confirmation fades.
      if (canNotify() && !rejected && !runtimeIssue) getNotifications().notify({
        level: deferred || duplicate ? "info" : "success",
        title: prepared ? "Test trigger prepared" : deferred ? "Test run dispatch deferred" : duplicate ? "Test run already dispatched" : "Test run started",
        message: prepared ? "Waiting for a test event." : undefined
      });
      if (onStarted && !isRejectedTestRun(nextTestRun)) await onStarted(nextTestRun);
      return nextTestRun;
    } catch (e) {
      setStatus("");
      setError(describeWorkflowError(e, "The test run could not be dispatched."));
      return null;
    } finally {
      setOperation("idle");
    }
  }, [captureOperationFeedback, context, startTestRun, showPanel, setOperation, setStatus, setError]);

  const run = useCallback(() => {
    if (!draft?.state.rootActivity || busy) return;
    showPanel("test-drive");
  }, [draft?.state.rootActivity, busy, showPanel]);

  const runTestDrive = useCallback(async (
    draftSnapshot: WorkflowDraft,
    inputs: WorkflowExecutionInputs,
    start: WorkflowTestRunStart,
    startLabel: string,
    workflowInputNames: string[],
    onStarted?: (view: WorkflowTestRunView) => Promise<void>
  ) => dispatchTestRun(draftSnapshot, inputs, start, startLabel, workflowInputNames, onStarted), [dispatchTestRun]);

  const updateTestDriveResult = useCallback((draftSignature: string, view: WorkflowTestRunView, startLabel: string, workflowInputNames: string[], driverActionResult?: WorkflowTestRunState["driverActionResult"], driverActionError?: string) => {
    (updateTestRunResult ?? startTestRun)({
      draftSignature,
      endpointContext: context,
      view,
      startLabel,
      workflowInputNames,
      ...(driverActionResult ? { driverActionResult } : {}),
      ...(driverActionError ? { driverActionError } : {})
    });
  }, [context, startTestRun, updateTestRunResult]);

  const confirmUnavailableExpressionValidation = useCallback(async () => {
    const pending = expressionValidationWarning;
    if (!pending) return;
    setExpressionValidationWarning(null);
    await dispatchTestRun(pending.draft, pending.inputs, pending.start, pending.startLabel, pending.workflowInputNames, pending.onStarted, true);
  }, [dispatchTestRun, expressionValidationWarning]);
  const cancelUnavailableExpressionValidation = useCallback(() => {
    setExpressionValidationWarning(null);
    setStatus("Test Run canceled because expression validation was unavailable.");
  }, [setStatus]);

  return {
    exportJson,
    exportExecutableArtifact,
    save,
    preparePublication,
    publicationReview: quickPublishing ? null : publicationReview,
    reviewPublication,
    confirmPublication,
    cancelPublication,
    openPublishedExecutable,
    expressionValidationWarning,
    confirmUnavailableExpressionValidation,
    cancelUnavailableExpressionValidation,
    run,
    runTestDrive,
    updateTestDriveResult
  };
}

function isExpressionValidationUnavailable(testRun: { status: string; reason?: string | null }) {
  return testRun.status.toLowerCase() === "rejected" &&
    /expression validation is unavailable/i.test(testRun.reason ?? "");
}

/**
 * The server compares its stored draft with the latest version. When something else changed that draft, for example a
 * second tab, the answer is not about what the author sees, and Publish saves and promotes the author's draft.
 */
async function preflightPromotion(context: StudioEndpointContext, draftSnapshot: WorkflowDraft, requestedVersion?: string) {
  const assessment = await preflightDraftPromotion(context, draftSnapshot.id, requestedVersion);
  if (!assessment.existingVersionId) return assessment;
  const storedDraft = await getDraft(context, draftSnapshot.id);
  return getDraftSignature(storedDraft) === getDraftSignature(draftSnapshot)
    ? assessment
    : { ...assessment, existingVersionId: null, resolvedVersion: null };
}

/** Reviews what Publish will activate: the version when there is one already, otherwise the draft. */
async function preflightReview(
  context: StudioEndpointContext,
  review: PublicationReviewState,
  intent: PublicationIntent,
  requestedVersion?: string
) {
  const { draftSnapshot } = review;
  const versionPreflight = review.versionPreflightSupported
    ? await preflightPromotion(context, draftSnapshot, requestedVersion)
    : undefined;
  const versionId = review.promotedVersionId ?? versionPreflight?.existingVersionId;
  const preflight = versionId
    ? await preflightPublication(context, versionId, intent)
    : await preflightPublicationSnapshot(context, {
      definitionId: draftSnapshot.definitionId,
      state: draftSnapshot.state,
      layout: draftSnapshot.layout,
      ...intent
    });
  return { preflight, versionPreflight };
}

function isStalePreflightError(error: unknown) {
  if (!error || typeof error !== "object") return false;
  const candidate = error as { status?: unknown; statusCode?: unknown; response?: { status?: unknown } };
  const problem = describeWorkflowError(error, "Publication failed.");
  const conflict = candidate.status === 409 || candidate.statusCode === 409 || candidate.response?.status === 409 || problem.status === 409;
  return conflict && (problem.code === "publication_snapshot_stale" || problem.code === "slot_revision_conflict");
}

/**
 * Extracts the per-error validation messages from a promotion 409 ProblemDetails (foundation #937).
 * Tolerates both FastEndpoints shapes: `errors` as an array of `{ reason | message }` and as a
 * dictionary of `path -> string[]`. Returns an empty list when the payload carries no structured errors.
 */
export function parsePromotionValidationErrors(error: unknown): string[] {
  const payload = readWorkflowErrorPayload(error);
  if (!payload || typeof payload !== "object") return [];
  const errors = (payload as { errors?: unknown }).errors;
  const messages: string[] = [];

  if (Array.isArray(errors)) {
    for (const entry of errors) {
      if (typeof entry === "string") { messages.push(entry); continue; }
      if (entry && typeof entry === "object") {
        const record = entry as Record<string, unknown>;
        const message = record.reason ?? record.message ?? record.detail ?? record.errorMessage;
        if (typeof message === "string" && message.trim()) messages.push(message.trim());
      }
    }
  } else if (errors && typeof errors === "object") {
    for (const value of Object.values(errors as Record<string, unknown>)) {
      if (typeof value === "string" && value.trim()) messages.push(value.trim());
      else if (Array.isArray(value)) {
        for (const item of value) if (typeof item === "string" && item.trim()) messages.push(item.trim());
      }
    }
  }

  // Drop the summary "N validation error(s) present." line the backend keeps for backward compatibility
  // when we have the itemized entries; keep it only if it's the only thing available.
  const itemized = messages.filter(message => !/^Cannot promote draft .* validation error\(s\) present\.?$/i.test(message));
  return itemized.length ? Array.from(new Set(itemized)) : Array.from(new Set(messages));
}
