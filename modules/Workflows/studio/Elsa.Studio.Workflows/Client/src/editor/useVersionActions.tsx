import { useMay, type StudioEndpointContext } from "@elsa-workflows/studio-sdk";
import { StudioButton, StudioDialog, StudioDialogFooter } from "@elsa-workflows/studio-ui";
import { useQuery } from "@tanstack/react-query";
import { useState } from "react";
import { deleteWorkflowVersion, promoteDraft, restoreWorkflowVersion, supportsWorkflowVersionChanges } from "../workflow-model/workflowDesignApi";
import type { WorkflowVersionSummary } from "../workflow-model/workflowTypes";
import { getDialogs } from "../shared/dialogs";
import { notifySuccess, useNotificationGuard } from "../shared/notifications";
import { workflowPermissions } from "../shared/workflowPermissions";
import { describeWorkflowError } from "./editorHelpers";
import type { WorkflowEditorOperation, WorkflowErrorInput } from "./editorTypes";

export interface WorkflowVersionActions {
  busy: boolean;
  restore(version: WorkflowVersionSummary): void;
  remove(version: WorkflowVersionSummary): void;
}

/** Restores and deletes versions. A restore asks first when it would lose changes in the draft. */
export function useVersionActions({ context, enabled, busy, draftId, flushPendingSave, hasUnsavedEdits, reload, setAutosavePaused, setOperation, setError }: {
  context: StudioEndpointContext;
  enabled: boolean;
  busy: boolean;
  draftId: string | undefined;
  flushPendingSave(): Promise<void>;
  hasUnsavedEdits(): boolean;
  reload(options?: { shouldLoadDraft(): boolean }): Promise<void>;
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

  const run = async (work: (notify: (done: string) => void) => Promise<void>) => {
    const canNotify = captureNotificationGuard();
    setOperation("changingVersions");
    setAutosavePaused(true);
    setError("");
    try {
      await work(done => { if (canNotify()) notifySuccess(done); });
    } catch (error) {
      setError(describeWorkflowError(error, "The server could not change the versions."));
    } finally {
      setAutosavePaused(false);
      setOperation("idle");
    }
  };

  const restore = (version: WorkflowVersionSummary, draftChanges: "keep" | "save" | "discard") => run(async notify => {
    await flushPendingSave();
    if (draftChanges === "save" && draftId) await promoteDraft(context, draftId);
    // Edits that the author makes meanwhile stay in the draft.
    const showResult = () => reload({ shouldLoadDraft: () => !hasUnsavedEdits() });
    try {
      const restored = await restoreWorkflowVersion(context, version.id, draftChanges === "discard");
      notify(`Version ${version.version} restored as version ${restored.version}`);
    } catch (error) {
      if (describeWorkflowError(error, "").code === "draft-has-changes") {
        setDraftConflict(version);
        return;
      }
      // The server puts the old content in the draft before it checks it, so there it can be corrected.
      await showResult();
      throw error;
    }
    await showResult();
  });

  const remove = async (version: WorkflowVersionSummary) => {
    if (!(await getDialogs().confirm({ title: `Delete version ${version.version}?`, message: "You can't undo this.", confirmLabel: "Delete", tone: "danger" }))) return;
    await run(async notify => {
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
    remove: version => void remove(version)
  } : undefined;
  return {
    actions,
    dialog: draftConflict ? <StudioDialog open role="alertdialog" title="Your draft has changes that are not in a version" onClose={close} dismissOnOutsideClick={false}
      description={`Restoring version ${draftConflict.version} replaces your draft. Save the draft as a version first, or its changes are lost.`}
      footer={<StudioDialogFooter onCancel={close} confirmType="button" confirmLabel="Save and restore" onConfirm={() => answer("save")}
        leading={<StudioButton variant="danger" onClick={() => answer("discard")}>Discard changes</StudioButton>} />} /> : null
  };
}
