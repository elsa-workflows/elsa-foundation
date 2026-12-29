import type { ReactNode } from "react";
import { StatusChip } from "@elsa-workflows/studio-ui";
import { inSlot, type WorkflowPublicationStatus } from "./workflowPublicationStatus";

/** A published workflow keeps its draft, which only counts once it differs from what is live, as in the list of definitions. */
export function WorkflowDraftStatus({ template, draftIsLive, mayEdit }: { template: boolean; draftIsLive: boolean; mayEdit: boolean }) {
  return <>
    {template ? <StatusChip tone="neutral">Template</StatusChip>
      : draftIsLive ? <StatusChip tone="success">Published</StatusChip> : <StatusChip tone="accent">Draft</StatusChip>}
    {mayEdit ? null : <StatusChip tone="neutral">Read-only</StatusChip>}
  </>;
}

/** Which version runs now, beside the name of the workflow. */
export function livePublicationLine(status: WorkflowPublicationStatus): ReactNode {
  switch (status.status) {
    case "loading": return undefined;
    case "unavailable": return <span title={status.reason}>Live version unknown</span>;
    // The draft chip already says that nothing is live.
    case "empty": return undefined;
    case "active": return status.slots.map(({ slotName, version }) => `${version ? `Version ${version} is live` : "Live"}${inSlot(slotName, status.slots.length)}`).join(", ");
  }
}
