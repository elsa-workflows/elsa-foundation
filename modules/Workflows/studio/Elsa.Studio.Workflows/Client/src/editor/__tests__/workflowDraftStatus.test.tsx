import { renderToStaticMarkup } from "react-dom/server";
import { expect, it } from "vitest";
import { livePublicationLine } from "../WorkflowDraftStatus";
import type { WorkflowPublicationStatus } from "../workflowPublicationStatus";

it.each<[string, WorkflowPublicationStatus, string]>([
  ["the only slot", { status: "active", slots: [{ slotName: "default", versionId: "version-id", artifactId: "artifact-id", sourceReferenceId: "reference-id", version: "3", revision: 1 }], formerSlotNames: [] }, "Version 3 is live"],
  ["a slot of another name", { status: "active", slots: [{ slotName: "staging", versionId: "version-id", artifactId: "artifact-id", sourceReferenceId: "reference-id", version: "3", revision: 1 }], formerSlotNames: [] }, "Version 3 is live in staging"],
  ["several slots", { status: "active", slots: [{ slotName: "default", versionId: "version-id", artifactId: "artifact-id", sourceReferenceId: "reference-id", version: "2", revision: 1 }, { slotName: "staging", versionId: "version-id", artifactId: "artifact-id", sourceReferenceId: "reference-id", version: null, revision: 1 }], formerSlotNames: [] }, "Version 2 is live in default, Live in staging"],
  ["nothing published", { status: "empty", formerSlotNames: [] }, "Not published"],
  ["a server that can't tell", { status: "unavailable", reason: "Access denied." }, '<span title="Access denied.">Live version unknown</span>']
])("says what is live for %s", (_, status, line) => {
  expect(renderToStaticMarkup(<>{livePublicationLine(status)}</>)).toBe(line);
});
