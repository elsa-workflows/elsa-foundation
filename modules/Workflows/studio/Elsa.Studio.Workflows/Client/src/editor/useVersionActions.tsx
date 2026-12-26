import { useMay, type StudioEndpointContext } from "@elsa-workflows/studio-sdk";
import { StudioButton, StudioDialog, StudioDialogFooter } from "@elsa-workflows/studio-ui";
import { useQuery } from "@tanstack/react-query";
import { useState } from "react";
import { deleteWorkflowVersion, promoteDraft, restoreWorkflowVersion, supportsWorkflowVersionChanges } from "../workflow-model/workflowDesignApi";
import type { WorkflowDraft, WorkflowVersionSummary } from "../workflow-model/workflowTypes";
import { getDialogs } from "../shared/dialogs";
import { notifySuccess, useNotificationGuard } from "../shared/notifications";
import { workflowPermissions } from "../shared/workflowPermissions";
import { describeWorkflowError } from "./editorHelpers";
import type { WorkflowEditorOperation, WorkflowErrorInput } from "./editorTypes";

export interface WorkflowVersionActions {
  busy: boolean;
  restore(version: WorkflowVersionSummary): void;
  /** Whether the version is gone. */
  remove(version: WorkflowVersionSummary): Promise<boolean>;
}

/** Restores and deletes versions. A restore asks first when it would lose changes in the draft. */
export function useVersionActions({ context, enabled, busy, draftId, flushPendingSave, isSaved, hasUnsavedEdits, markUnsaved, reload, setAutosavePaused, setOperation, setError }: {
  context: StudioEndpointContext;
  enabled: boolean;
  busy: boolean;
  draftId: string | undefined;
  flushPendingSave(): Promise<void>;
  isSaved(draft: WorkflowDraft): boolean;
  hasUnsavedEdits(): boolean;
  markUnsaved(): void;
  reload(options: { shouldLoadDraft(stored: WorkflowDraft | null): boolean }): Promise<void>;
  setAutosavePaused(paused: boolean): void;
  setOperation(operation: WorkflowEditorOperation): void;
  setError(error: WorkflowErrorInput): void;
}) {
  const captureNotificationGuard = useNotificationGuard(context);
  const mayManage = useMay()(workflowPermissions.manage);
  const [draftConflict, setDraftConflict] = useState<WorkflowVersionSummary | null>(null);
  const supported = useQuery({
    queryKey: ["workflow-version-changes", context.baseUrl], enabled: enabled && mayManage, retry: false,
    queryFn: () => supportsWorkflowVersionChanges(context)
  }).data;

  const run = async (version: WorkflowVersionSummary, work: (notify: (done: string) => void) => Promise<void>) => {
    const canNotify = captureNotificationGuard();
    setOperation("changingVersions");
    setAutosavePaused(true);
    setError("");
    try {
      await work(done => { if (canNotify()) notifySuccess(done); });
      return true;
    } catch (error) {
      const refusal = describeWorkflowError(error, "The server could not change the versions.");
      setError(refusal.status === 404 ? `Version ${version.version} no longer exists.` : refusal);
      return false;
    } finally {
      setAutosavePaused(false);
      setOperation("idle");
    }
  };

  /** Shows the stored draft when a restore changed it. Edits that the author made meanwhile win, and are saved over it. */
  const refresh = async () => {
    let inStep = false;
    try {
      await reload({ shouldLoadDraft: stored => {
        const unchanged = stored !== null && isSaved(stored);
        inStep = unchanged || !hasUnsavedEdits();
        return inStep && !unchanged;
      } });
    } finally {
      if (!inStep) markUnsaved();
    }
  };

  const restore = (version: WorkflowVersionSummary, draftChanges: "keep" | "save" | "discard") => run(version, async notify => {
    await flushPendingSave();
    if (draftChanges === "save" && draftId) await promoteDraft(context, draftId);
    let restored: WorkflowVersionSummary;
    try {
      restored = await restoreWorkflowVersion(context, version.id, draftChanges === "discard");
    } catch (error) {
      // The server puts the old content in the draft before it checks it, so there it can be corrected.
      await refresh().catch(() => undefined);
      if (describeWorkflowError(error, "").code !== "draft-has-changes") throw error;
      setDraftConflict(version);
      return;
    }
    const done = `Version ${version.version} restored as version ${restored.version}`;
    try {
      await refresh();
    } catch (error) {
      throw new Error(`${done}, but the editor could not refresh and still shows the draft from before. ${describeWorkflowError(error, "").message}`);
    }
    notify(done);
  });

  const remove = async (version: WorkflowVersionSummary) => {
    if (!(await getDialogs().confirm({ title: `Delete version ${version.version}?`, message: "You can't undo this.", confirmLabel: "Delete", tone: "danger" }))) return false;
    return run(version, async notify => {
      await deleteWorkflowVersion(context, version.id);
      notify(`Version ${version.version} deleted`);
      await reload({ shouldLoadDraft: () => false });
    });
  };

  const close = () => setDraftConflict(null);
  const answer = (draftChanges: "save" | "discard") => {
    close();
    if (draftConflict) void restore(draftConflict, draftChanges);
  };
  const actions: WorkflowVersionActions | undefined = supported ? {
    busy,
    restore: version => void restore(version, "keep"),
    remove
  } : undefined;
  return {
    actions,
    dialog: draftConflict ? <StudioDialog open role="alertdialog" title="Your draft has changes that are not in a version" onClose={close} dismissOnOutsideClick={false}
      description={`Restoring version ${draftConflict.version} replaces your draft. Save the draft as a version first, or its changes are lost.`}
      footer={<StudioDialogFooter onCancel={close} confirmType="button" confirmLabel="Save and restore" onConfirm={() => answer("save")}
        leading={<StudioButton variant="danger" onClick={() => answer("discard")}>Discard and restore</StudioButton>} />} /> : null
  };
}
