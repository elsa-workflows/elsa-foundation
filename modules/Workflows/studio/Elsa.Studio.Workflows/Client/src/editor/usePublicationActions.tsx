import type { StudioEndpointContext } from "@elsa-workflows/studio-sdk";
import type { OverflowMenuItem } from "@elsa-workflows/studio-ui";
import { useQuery } from "@tanstack/react-query";
import { CircleOff, Undo2 } from "lucide-react";
import { getPublicationSlotLifecycleSupport, restorePublicationSlot, unpublishReviewedSlot } from "../publishing/publishingApi";
import { describeWorkflowError } from "./editorHelpers";
import { getDialogs } from "../shared/dialogs";
import { notifySuccess, useNotificationGuard } from "../shared/notifications";
import type { WorkflowErrorInput } from "./editorTypes";
import { inSlot, type WorkflowPublicationStatus } from "./workflowPublicationStatus";

/** Takes the workflow offline and puts it back, for the workflow's own menu. Empty where the server can't do either. */
export function usePublicationActions({ context, definitionId, enabled, busy, status, onChanged, setError }: {
  context: StudioEndpointContext;
  definitionId: string;
  enabled: boolean;
  busy: boolean;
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
      const problem = describeWorkflowError(error, "The server could not change what is published.");
      setError(problem.code === "slot_revision_conflict"
        ? "Someone else changed what is published. Look at what is live now, then try again."
        : problem);
    }
    await onChanged();
  };
  const unpublish = async (slotName: string, place: string, version: string | null, revision: number) => {
    const live = `${version ? `version ${version}` : "the live version"}${place}`;
    if (!(await getDialogs().confirm({ message: `Unpublish ${live}? Runs that already started continue, but no new runs can start from it.`, confirmLabel: "Unpublish", tone: "danger" }))) return;
    await change(() => unpublishReviewedSlot(context, definitionId, slotName, revision), `Workflow unpublished${place}`);
  };

  if (!enabled || status.status !== "empty" && status.status !== "active") return [];
  const live = status.status === "active" ? status.slots : [];
  const slotCount = live.length + status.formerSlotNames.length;
  return [
    ...(support?.unpublishReviewed ? live.map(({ slotName, version, revision }) => {
      const place = inSlot(slotName, slotCount);
      return {
        id: `unpublish-${slotName}`, group: "Publication", label: `Unpublish${place}…`, icon: <CircleOff size={15} />, destructive: true, disabled: busy,
        onSelect: () => void unpublish(slotName, place, version, revision)
      };
    }) : []),
    ...(support?.restore ? status.formerSlotNames.map(slotName => ({
      id: `restore-${slotName}`, group: "Publication", label: `Undo unpublish${inSlot(slotName, slotCount)}`, icon: <Undo2 size={15} />, disabled: busy,
      title: "Makes the version that was live before available for new runs again",
      onSelect: () => void change(() => restorePublicationSlot(context, definitionId, slotName), "Published version restored")
    })) : [])
  ];
}
