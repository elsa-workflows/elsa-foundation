import { StudioHttpError, type StudioEndpointContext } from "@elsa-workflows/studio-sdk";
import type { OverflowMenuItem } from "@elsa-workflows/studio-ui";
import { useQuery } from "@tanstack/react-query";
import { CircleOff, Undo2 } from "lucide-react";
import { getPublicationSlotLifecycleSupport, restorePublicationSlot, unpublishReviewedSlot } from "../publishing/publishingApi";
import { getDialogs } from "../shared/dialogs";
import { notifySuccess, useNotificationGuard } from "../shared/notifications";
import type { WorkflowErrorInput } from "./editorTypes";
import { inSlot, type WorkflowPublicationStatus } from "./workflowPublicationStatus";

/** Takes the workflow offline and puts it back, for the workflow's own menu. Empty where the server can't do either. */
export function usePublicationActions({ context, definitionId, enabled, status, onChanged, setError }: {
  context: StudioEndpointContext;
  definitionId: string;
  enabled: boolean;
  status: WorkflowPublicationStatus;
  onChanged(): Promise<void>;
  setError(error: WorkflowErrorInput): void;
}): OverflowMenuItem[] {
  const captureNotificationGuard = useNotificationGuard(context);
  const support = useQuery({
    queryKey: ["publication-slot-lifecycle", context.baseUrl], enabled, retry: false,
    queryFn: () => getPublicationSlotLifecycleSupport(context)
  }).data;

  const change = async (request: () => Promise<unknown>, done: string) => {
    const canNotify = captureNotificationGuard();
    setError("");
    try {
      await request();
      if (canNotify()) notifySuccess(done);
    } catch (error) {
      setError(error instanceof StudioHttpError && error.status === 409
        ? "Someone else changed what is published. Look at the live version again before you unpublish it."
        : error instanceof Error ? error.message : String(error));
    }
    await onChanged();
  };
  const unpublish = async (slotName: string, place: string, version: string | null, revision: number) => {
    const live = `${version ? `version ${version}` : "the live version"}${place}`;
    if (!(await getDialogs().confirm({ message: `Unpublish ${live}? Runs that already started continue, but no new runs can start from it.`, confirmLabel: "Unpublish", tone: "danger" }))) return;
    await change(() => unpublishReviewedSlot(context, definitionId, slotName, revision), `Workflow unpublished${place}`);
  };

  if (!enabled) return [];
  if (status.status === "active" && support?.unpublishReviewed) return status.slots.map(({ slotName, version, revision }) => {
    const place = inSlot(slotName, status.slots.length);
    return {
      id: `unpublish-${slotName}`, group: "Publication", label: `Unpublish${place}…`, icon: <CircleOff size={15} />, destructive: true,
      onSelect: () => void unpublish(slotName, place, version, revision)
    };
  });
  if (status.status === "empty" && support?.restore) return status.formerSlotNames.map(slotName => ({
    id: `restore-${slotName}`, group: "Publication", label: `Undo unpublish${inSlot(slotName, status.formerSlotNames.length)}`, icon: <Undo2 size={15} />,
    title: "Makes the version that was live before available for new runs again",
    onSelect: () => void change(() => restorePublicationSlot(context, definitionId, slotName), "Published version restored")
  }));
  return [];
}
