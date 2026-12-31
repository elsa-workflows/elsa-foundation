import { useState, type ReactNode } from "react";
import type { StudioEndpointContext } from "@elsa-workflows/studio-sdk";
import { StudioAlert } from "@elsa-workflows/studio-ui";
import { getDialogs } from "../shared/dialogs";
import { getNotifications, notifySuccess } from "../shared/notifications";
import { deleteDefinition, deleteDefinitionPermanently, restoreDefinition } from "../workflow-model/workflowDesignApi";
import type { WorkflowDefinitionSummary } from "../workflow-model/workflowTypes";
import { warnWhenStillPublished } from "./warnWhenStillPublished";
import { setWorkflowFavorite } from "./workflowOrganizationApi";

const reason = (error: unknown) => error instanceof Error ? error.message : "Check your access and try again.";
const workflows = (count: number) => `${count} ${count === 1 ? "workflow" : "workflows"}`;

/** Deleting a published workflow also unpublishes it, and restoring it does not publish it again. */
function deletionMessage(definitions: readonly WorkflowDefinitionSummary[]) {
  const published = definitions.filter(definition => definition.publicationState === "published").length;
  if (!published) return "You can restore deleted workflows from the Recycle bin.";
  const subject = definitions.length === 1 ? "This workflow is" : `${published} of these workflows ${published === 1 ? "is" : "are"}`;
  return `${subject} published. Deleting also unpublishes: runs in progress finish, but no new ones start. After restoring from the Recycle bin, publish again to start new runs.`;
}

function notifyRestored(definition: WorkflowDefinitionSummary) {
  const wasPublished = definition.publicationState === "published" || definition.publicationState === "retracted";
  getNotifications().notify({ level: "success", title: `Restored ${definition.name}`, ...(wasPublished ? { message: "Publish it to start new runs again." } : {}), link: { label: "Open", path: `/workflows/definitions?definition=${encodeURIComponent(definition.id)}` } });
}

/** The actions of the definitions list that change workflows, and what to tell the user when one fails. */
export function useDefinitionActions(context: StudioEndpointContext, { onRemoved, onChanged }: {
  /** These workflows were deleted or restored, so they left the list that showed them. */
  onRemoved(ids: readonly string[]): void;
  /** A workflow changed. */
  onChanged(): void;
}) {
  const [failure, setFailure] = useState<ReactNode>(null);
  const [busy, setBusy] = useState(false);

  const change = async (definition: WorkflowDefinitionSummary, failed: string, act: () => Promise<unknown>, after: () => void = () => onRemoved([definition.id])) => {
    setFailure(null);
    try { await act(); }
    catch (error) { setFailure(`${definition.name} ${failed}. ${reason(error)}`); return false; }
    after();
    return true;
  };

  /** Workflows can be restored from the Recycle bin, so several can go at once. */
  const remove = async (definitions: readonly WorkflowDefinitionSummary[]) => {
    const what = definitions.length === 1 ? definitions[0].name : workflows(definitions.length);
    const confirmed = await getDialogs().confirm({ title: `Delete ${what}?`, message: deletionMessage(definitions), confirmLabel: "Delete", tone: "danger" });
    if (!confirmed) return;
    setFailure(null);
    setBusy(true);
    const deleted: WorkflowDefinitionSummary[] = [];
    const failures: { definition: WorkflowDefinitionSummary; reason: string }[] = [];
    for (const definition of definitions) {
      try { await warnWhenStillPublished(definition.name, deleteDefinition(context, definition.id)); deleted.push(definition); }
      catch (error) { failures.push({ definition, reason: reason(error) }); }
    }
    setBusy(false);
    if (failures.length) setFailure(<>
      {deleted.length ? `${workflows(deleted.length)} deleted. ` : null}{workflows(failures.length)} could not be deleted.
      <ul>{failures.map(({ definition, reason }) => <li key={definition.id}>{definition.name}: {reason}</li>)}</ul>
    </>);
    if (deleted.length) {
      onRemoved(deleted.map(definition => definition.id));
      getNotifications().notify({
        level: "success", title: `Deleted ${deleted.length === 1 ? deleted[0].name : workflows(deleted.length)}`,
        link: { label: "Open Recycle bin", path: "/workflows/definitions?state=deleted" },
        ...(deleted.length === 1 ? { action: { label: "Restore", run: () => undoRemove(deleted[0]) } } : {})
      });
    }
  };

  /** The notification outlives this page, and tells itself when its action fails. */
  const undoRemove = async (definition: WorkflowDefinitionSummary) => {
    await restoreDefinition(context, definition.id);
    notifyRestored(definition);
    onRemoved([definition.id]);
  };

  const restore = async (definition: WorkflowDefinitionSummary) => {
    if (await change(definition, "could not be restored", () => restoreDefinition(context, definition.id))) notifyRestored(definition);
  };

  const removePermanently = async (definition: WorkflowDefinitionSummary) => {
    const confirmed = await getDialogs().confirm({
      title: `Delete ${definition.name} permanently?`, message: "This deletes its drafts and every version. You can't undo this.", confirmLabel: "Delete permanently", tone: "danger"
    });
    if (confirmed && await change(definition, "could not be deleted", () => deleteDefinitionPermanently(context, definition.id))) notifySuccess(`Deleted ${definition.name} permanently`);
  };

  const setFavorite = (definition: WorkflowDefinitionSummary, favorite: boolean) =>
    change(definition, favorite ? "could not be added to your favorites" : "could not be removed from your favorites", () => setWorkflowFavorite(context, definition.id, favorite), onChanged);

  return { remove, restore, removePermanently, setFavorite, busy, clearNotice: () => setFailure(null), notice: failure ? <StudioAlert tone="danger">{failure}</StudioAlert> : undefined };
}
