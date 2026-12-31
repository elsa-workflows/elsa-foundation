/** What is live of the workflow in the editor. */
export interface LiveWorkflowPublication {
  slotName: string;
  versionId: string;
  version: string | null;
  revision: number;
  artifactId: string;
  sourceReferenceId: string | null;
}

export type WorkflowPublicationStatus =
  | { status: "loading" }
  | { status: "unavailable"; reason: string }
  /** `formerSlotNames` have nothing live now. */
  | { status: "empty"; formerSlotNames: string[] }
  | { status: "active"; slots: LiveWorkflowPublication[]; formerSlotNames: string[] };

/** Most workflows are published in the default slot only, and that needs no name. */
export function inSlot(slotName: string, slotCount: number) {
  return slotCount === 1 && slotName === "default" ? "" : ` in ${slotName}`;
}
