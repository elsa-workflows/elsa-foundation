import type { ReactNode } from "react";
import { StatusChip } from "@elsa-workflows/studio-ui";
import type { WorkflowPublicationStatus } from "./useWorkflowEditorData";

export function WorkflowDraftStatus({ template }: { template: boolean }) {
  return <StatusChip tone="neutral">{template ? "Template" : "Draft"}</StatusChip>;
}

/** Which version runs now, beside the name of the workflow. */
export function livePublicationLine(status: WorkflowPublicationStatus): ReactNode {
  switch (status.status) {
    case "loading": return undefined;
    case "unavailable": return <span title={status.reason}>Live version unknown</span>;
    case "empty": return "Not published";
    case "active": return status.slots.map(({ slotName, version }) => {
      const live = version ? `Version ${version} is live` : "Live";
      return status.slots.length === 1 && slotName === "default" ? live : `${live} in ${slotName}`;
    }).join(", ");
  }
}
