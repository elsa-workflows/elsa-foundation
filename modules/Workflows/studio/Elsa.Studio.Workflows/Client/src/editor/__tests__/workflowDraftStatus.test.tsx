import { renderToStaticMarkup } from "react-dom/server";
import { expect, it } from "vitest";
import { livePublicationLine } from "../WorkflowDraftStatus";
import type { WorkflowPublicationStatus } from "../useWorkflowEditorData";

it.each<[string, WorkflowPublicationStatus, string]>([
  ["the only slot", { status: "active", slots: [{ slotName: "default", version: "3" }] }, "Version 3 is live"],
  ["a slot of another name", { status: "active", slots: [{ slotName: "staging", version: "3" }] }, "Version 3 is live in staging"],
  ["several slots", { status: "active", slots: [{ slotName: "default", version: "2" }, { slotName: "staging", version: null }] }, "Version 2 is live in default, Live in staging"],
  ["nothing published", { status: "empty" }, "Not published"],
  ["a server that can't tell", { status: "unavailable", reason: "Access denied." }, '<span title="Access denied.">Live version unknown</span>']
])("says what is live for %s", (_, status, line) => {
  expect(renderToStaticMarkup(<>{livePublicationLine(status)}</>)).toBe(line);
});
