import React from "react";
import { flushSync } from "react-dom";
import { createRoot, type Root } from "react-dom/client";
import { afterEach, beforeEach, expect, it, vi } from "vitest";
import type { StudioEndpointContext } from "@elsa-workflows/studio-sdk";
import { hasCapabilityLink } from "../../shared/capabilities";
import { WorkflowOrganizationFields } from "../WorkflowOrganizationFields";

const pending = vi.hoisted(() => [] as Array<() => void>);
vi.mock("../../shared/capabilities", () => ({ capabilityIds: { workflowDesign: "design" }, hasCapabilityLink: vi.fn() }));
const api = vi.hoisted(() => ({ getWorkflowOrganization: vi.fn(), getWorkflowTag: vi.fn() }));
vi.mock("../workflowOrganizationApi", async original => ({ ...await original<typeof import("../workflowOrganizationApi")>(), ...api }));
// Only the delayed child-completion boundary is controlled here; real move HTTP success/error is exercised by bpmnEditor tests.
vi.mock("../../tags/WorkflowTagsDialog", () => ({ WorkflowTagsDialog: ({ onSaved, onClose }: { onSaved(): void; onClose(): void }) =>
  <div role="dialog"><button onClick={() => pending.push(() => { onSaved(); onClose(); })}>Start delayed save</button></div> }));
let root: Root, container: HTMLDivElement;
const saved = vi.fn();
const first = { baseUrl: "https://first.example", http: {} } as StudioEndpointContext;
const organization = (change = {}) => ({ definitionId: "first", folderId: null, folderBreadcrumb: [], tags: [], revision: "1", permissions: { canManageFolders: true, canAssignTags: true }, ...change });
const rows = () => [...container.querySelectorAll("dd")].map(row => row.textContent);
beforeEach(() => { pending.length = 0; saved.mockReset(); vi.mocked(hasCapabilityLink).mockReset().mockResolvedValue(true);
  api.getWorkflowOrganization.mockReset().mockResolvedValue(organization()); api.getWorkflowTag.mockReset().mockImplementation(async (_, tagId) => { if (tagId === "gone") throw new Error("Not found"); return { id: tagId, name: "Critical", values: [] }; });
  container = document.createElement("div"); document.body.appendChild(container); root = createRoot(container); });
afterEach(() => { flushSync(() => root.unmount()); container.remove(); });
function render(context = first, definitionId = "first", mode: "visible" | "hidden" = "visible") {
  flushSync(() => root.render(<React.StrictMode><React.Activity mode={mode}><WorkflowOrganizationFields context={context} definitionId={definitionId} name={definitionId} onSaved={saved} /></React.Activity></React.StrictMode>));
}
async function start() {
  const open = await vi.waitFor(() => { const button = [...container.querySelectorAll("button")].find(node => node.getAttribute("aria-label") === "Change tags"); expect(button).toBeDefined(); return button!; });
  flushSync(() => open.click());
  const begin = await vi.waitFor(() => { const button = [...container.querySelectorAll("button")].find(node => node.textContent === "Start delayed save"); expect(button).toBeDefined(); return button!; });
  flushSync(() => begin.click());
}
it.each(["backend", "definition", "retained visit"] as const)("ignores a retired organization completion after %s without closing its replacement", async change => {
  render(); await start(); const old = pending.shift()!;
  if (change === "backend") render({ ...first, baseUrl: "https://second.example" });
  else if (change === "definition") render(first, "second");
  else { render(first, "first", "hidden"); render(); }
  await start(); const current = pending.shift()!;
  flushSync(old);
  expect(saved).not.toHaveBeenCalled();
  expect(container.querySelector('[role="dialog"]')).not.toBeNull();
  flushSync(current);
  expect(saved).toHaveBeenCalledTimes(1);
  expect(container.querySelector('[role="dialog"]')).toBeNull();
});
it("shows the folder path and the tags, also a tag that can't be read", async () => {
  api.getWorkflowOrganization.mockResolvedValue(organization({
    folderBreadcrumb: [{ id: "1", name: "Finance" }, { id: "2", name: "Invoices" }], tags: [{ tagId: "critical" }, { tagId: "gone" }]
  }));
  render();
  await vi.waitFor(() => expect(rows()).toEqual(["Finance / InvoicesChange", "CriticalUnavailable tag: goneChange"]));
});
it("shows nothing when the server has no folders and tags", async () => {
  vi.mocked(hasCapabilityLink).mockResolvedValue(false);
  render();
  await new Promise(resolve => setTimeout(resolve, 0));
  expect(container.childElementCount).toBe(0);
});
it("offers no change without the permission", async () => {
  api.getWorkflowOrganization.mockResolvedValue(organization({ permissions: {} }));
  render();
  await vi.waitFor(() => expect(rows()).toEqual(["Unfiled", "No tags"]));
});
it("reads the saved tags again", async () => {
  render(); await start();
  api.getWorkflowOrganization.mockResolvedValue(organization({ tags: [{ tagId: "critical" }] }));
  flushSync(pending.shift()!);
  await vi.waitFor(() => expect(rows()[1]).toBe("CriticalChange"));
});
it("keeps the last known values when reading them again fails", async () => {
  render(); await start();
  api.getWorkflowOrganization.mockRejectedValue(new Error("offline"));
  flushSync(pending.shift()!);
  const alert = await vi.waitFor(() => { const node = container.querySelector("[role='alert']"); expect(node).not.toBeNull(); return node!; });
  flushSync(() => alert.querySelector("button")!.click());
  expect(rows()).toEqual(["UnfiledChange", "No tagsChange"]);
  await vi.waitFor(() => expect(container.querySelector("[role='alert']")).not.toBeNull());
  expect(rows()).toEqual(["UnfiledChange", "No tagsChange"]);
});
it("says that loading failed, and tries again", async () => {
  api.getWorkflowOrganization.mockRejectedValue(new Error("offline"));
  render();
  const alert = await vi.waitFor(() => { const node = container.querySelector("[role='alert']"); expect(node).not.toBeNull(); return node!; });
  let answer!: (value: ReturnType<typeof organization>) => void;
  api.getWorkflowOrganization.mockReturnValue(new Promise(resolve => { answer = resolve; }));
  flushSync(() => alert.querySelector("button")!.click());
  await vi.waitFor(() => expect(rows()).toEqual(["Loading…", "Loading…"]));
  answer(organization());
  await vi.waitFor(() => expect(rows()).toEqual(["UnfiledChange", "No tagsChange"]));
});
