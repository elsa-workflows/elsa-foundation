/** What is live of the workflow in the editor. */
export type WorkflowPublicationStatus =
  | { status: "loading" }
  | { status: "unavailable"; reason: string }
  /** `formerSlotNames` had something live before. */
  | { status: "empty"; formerSlotNames: string[] }
  | { status: "active"; slots: { slotName: string; versionId: string; version: string | null; revision: number }[] };

/** Most workflows are published in the default slot only, and that needs no name. */
export function inSlot(slotName: string, slotCount: number) {
  return slotCount === 1 && slotName === "default" ? "" : ` in ${slotName}`;
}
