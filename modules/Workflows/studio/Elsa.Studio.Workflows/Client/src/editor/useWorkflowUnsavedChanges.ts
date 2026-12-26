import { useStudioUnsavedChanges } from "@elsa-workflows/studio-sdk";
import { getDialogs } from "../shared/dialogs";
import type { useDefinitionMetadata } from "./useDefinitionMetadata";
import type { useWorkflowPersistence } from "./useWorkflowPersistence";

/**
 * Leaving the editor saves the draft and the name and description. It asks when that fails, or when the author saves the
 * draft by hand. One guard covers both saves, so that the author gets the question once.
 */
export function useWorkflowUnsavedChanges({ draft, metadata, subject }: {
  draft: Pick<ReturnType<typeof useWorkflowPersistence>, "saveState" | "saving" | "settleSaves">;
  metadata: Pick<ReturnType<typeof useDefinitionMetadata>, "metadataUnsaved" | "hasPendingDefinitionMeta" | "flushDefinitionMeta">;
  subject: "template" | "workflow";
}) {
  useStudioUnsavedChanges({
    dirty: draft.saveState.state !== "saved" || metadata.metadataUnsaved,
    saving: draft.saving,
    save: async () => {
      // The name can change while the draft is being saved.
      do {
        const metadataSaved = await metadata.flushDefinitionMeta();
        if (!await draft.settleSaves() || !metadataSaved) return false;
      } while (metadata.hasPendingDefinitionMeta());
      return true;
    },
    dialogs: getDialogs(),
    subject
  });
}
