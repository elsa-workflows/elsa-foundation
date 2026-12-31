import React from "react";
import { flushSync } from "react-dom";
import { createRoot, type Root } from "react-dom/client";
import type { StudioEndpointContext } from "@elsa-workflows/studio-sdk";
import { afterEach, beforeEach, expect, it, vi } from "vitest";
import { clearApiCapabilityCache } from "../../../shared/capabilities";
import { getDialogs, setDialogs } from "../../../shared/dialogs";
import type { WorkflowFolder, WorkflowFolderDetail } from "../../../workflow-model/workflowTypes";
import type { WorkflowFolderSelection } from "../../workflowDefinitionBrowseLocation";
import { MoveWorkflowDefinitionsDialog } from "../MoveWorkflowDefinitionsDialog";
import { WorkflowFolderPanel } from "../WorkflowFolderPanel";

const folder = (id: string, name: string, parentId: string | null = null): WorkflowFolder =>
  ({ id, name, parentId, normalizedName: name, revision: "1", createdAt: "", lastModifiedAt: "" });
// IDs are the server's: they may look like the tree's own keys or contain characters that mean something in a selector.
const finance = folder("tree:root", "Finance");
const invoices = folder('a"]/b', "Invoices", finance.id);
const hostDialogs = getDialogs();

let host: HTMLDivElement;
let root: Root;
let folders: (parentId: string | null, cursor: string | null) => Promise<{ items: WorkflowFolder[]; nextContinuationToken?: string }>;
const postJson = vi.fn<(url: string, body: unknown) => Promise<unknown>>();
const context = { baseUrl: "https://elsa.test", http: {
  postJson,
  getJson: async (path: string) => {
    const url = new URL(path, "https://elsa.test");
    if (url.pathname === "/capabilities") return { capabilities: [{ id: "elsa.api.workflow-design", contractVersion: "1", links: [
      { rel: "workflow-folders", href: "folders" }, { rel: "workflow-definition-folder-move", href: "move" }, { rel: "workflow-folder-rename", href: "folders/{folderId}/rename", templated: true }, { rel: "workflow-folder-move", href: "folders/{folderId}/move", templated: true }
    ] }] };
    return folders(url.searchParams.get("parentId"), url.searchParams.get("continuationToken"));
  }
} } as unknown as StudioEndpointContext;

beforeEach(() => {
  folders = async parentId => ({ items: parentId === null ? [finance] : parentId === finance.id ? [invoices] : [] });
  host = document.body.appendChild(document.createElement("div"));
  root = createRoot(host);
});

afterEach(() => {
  flushSync(() => root.unmount());
  host.remove();
  setDialogs(hostDialogs);
  clearApiCapabilityCache();
  vi.resetAllMocks();
});

it("loads the rest of a folder on request, also when the first try fails", async () => {
  let failures = 1;
  folders = async (parentId, cursor) => {
    if (!parentId) return { items: [finance] };
    if (!cursor) return { items: [invoices], nextContinuationToken: "more" };
    if (failures-- > 0) throw new Error("Server busy.");
    return { items: [folder("payroll", "Payroll", finance.id)] };
  };
  renderPanel();
  click(await named("Expand Finance"));
  click(await item("Load more folders"));
  click(await item("Retry loading folders"));
  await vi.waitFor(() => expect(host.textContent).toContain("Payroll"));
  expect(names()).toEqual(["Finance", "Invoices", "Payroll"]);
});

it("shows every folder once when it is loaded again after a failed refresh", async () => {
  let down = false, renamed = false;
  folders = async (_, cursor) => {
    if (down) throw new Error("Server busy.");
    return cursor ? { items: [folder("tax", "Tax")] } : { items: [renamed ? { ...finance, name: "Money" } : finance], nextContinuationToken: "more" };
  };
  postJson.mockImplementation(async () => { down = renamed = true; });
  renderPanel({ selected: { folder: finance, ancestors: [] } });
  await openRename();
  submit();
  const retry = await item("Retry loading folders");
  down = false;
  click(retry);
  await vi.waitFor(() => expect(names()).toEqual(["Money"]));
});

it("keeps renaming the folder that the dialog was opened for", async () => {
  postJson.mockResolvedValue(undefined);
  renderPanel({ selected: { folder: finance, ancestors: [] } });
  await openRename();
  renderPanel({ selected: { folder: folder("payroll", "Payroll"), ancestors: [] } });
  submit();
  await vi.waitFor(() => expect(postJson).toHaveBeenCalledWith(`/folders/${encodeURIComponent(finance.id)}/rename`, { name: "Finance", revision: "1" }));
});

it("moves the keyboard focus into a folder once its folders are loaded, unless the user went on", async () => {
  const pending: (() => void)[] = [];
  folders = async parentId => { if (parentId) await new Promise<void>(resolve => pending.push(resolve)); return { items: parentId ? [invoices] : [finance] }; };
  renderPanel();
  const parent = await item("Finance");
  parent.focus();
  press(parent, "ArrowRight");
  press(parent, "ArrowRight");
  await vi.waitFor(() => expect(pending).toHaveLength(1));
  pending.pop()!();
  await vi.waitFor(() => expect((document.activeElement as HTMLElement).dataset.folderId).toBe(invoices.id));
  press(document.activeElement!, "ArrowLeft");
  expect((document.activeElement as HTMLElement).dataset.folderId).toBe(finance.id);
});

it("shows where the chosen folder is", async () => {
  renderPanel({ selected: { folder: invoices, ancestors: [finance] } });
  await vi.waitFor(() => expect(host.querySelector('[aria-selected="true"]')?.textContent).toBe("Invoices"));

  // Also when the user comes back to it after its parent was closed.
  click(await named("Collapse Finance"));
  expect(names()).toEqual(["Finance"]);
  renderPanel();
  renderPanel({ selected: { folder: invoices, ancestors: [finance] } });
  await vi.waitFor(() => expect(names()).toEqual(["Finance", "Invoices"]));
});

it("creates a folder in the chosen one, and says why when that fails", async () => {
  setDialogs({ confirm: async () => true, alert: async () => {}, prompt: async () => " Payroll " });
  postJson.mockRejectedValueOnce(new Error("The name is taken."));
  renderPanel({ selected: { folder: finance, ancestors: [] } });
  await item("Finance");
  click(await named("New folder"));
  await vi.waitFor(() => expect(host.textContent).toContain("The folder Payroll could not be created. The name is taken."));

  folders = async parentId => ({ items: parentId ? [invoices, folder("payroll", "Payroll", finance.id)] : [finance] });
  postJson.mockResolvedValueOnce(folder("payroll", "Payroll", finance.id));
  click(await named("New folder"));
  await vi.waitFor(() => expect(names()).toEqual(["Finance", "Invoices", "Payroll"]));
  expect(postJson).toHaveBeenLastCalledWith("/folders", { name: "Payroll", parentId: finance.id });
});

it("creates nothing while the chosen folder isn't known", async () => {
  renderPanel({ selection: { id: finance.id } });
  expect((await named("New folder") as HTMLButtonElement).disabled).toBe(true);
});

it("shows a folder where it moved to, and stays reachable with the keyboard", async () => {
  const payroll = folder("payroll", "Payroll");
  let moved = false;
  folders = async parentId => ({ items: parentId === null ? moved ? [finance] : [finance, payroll] : parentId === finance.id && moved ? [{ ...payroll, parentId }] : [] });
  postJson.mockImplementation(async () => { moved = true; });
  const onChanged = vi.fn();
  renderPanel({ selected: { folder: payroll, ancestors: [] }, onChanged });
  (await item("Payroll")).focus();
  click(await named("Actions for folder Payroll"));
  click(await vi.waitFor(() => [...document.querySelectorAll<HTMLElement>("[role=menuitem]")].find(entry => entry.textContent === "Move")!));
  click(await vi.waitFor(() => { const found = [...document.querySelectorAll<HTMLInputElement>("input[type=radio]")].find(input => input.closest("label")?.textContent?.includes("Finance")); expect(found).toBeDefined(); return found!; }));
  submit();
  await vi.waitFor(() => expect(onChanged).toHaveBeenCalled());
  await vi.waitFor(() => expect(names()).toEqual(["Finance"]));
  expect(host.querySelectorAll('[role="treeitem"][tabindex="0"]')).toHaveLength(1);

  renderPanel({ selected: { folder: { ...payroll, parentId: finance.id }, ancestors: [finance] }, onChanged });
  await vi.waitFor(() => expect(host.querySelector('[aria-selected="true"]')?.textContent).toBe("Payroll"));
});

it("offers no changes to a user who may not manage folders", async () => {
  renderPanel({ canManage: false, selected: { folder: finance, ancestors: [] } });
  await item("Finance");
  expect(host.querySelector('[aria-label="New folder"], [aria-label^="Actions for folder"]')).toBeNull();
});

it("moves workflows once, and keeps the choice when the server refuses", async () => {
  const onMoved = vi.fn();
  flushSync(() => root.render(<MoveWorkflowDefinitionsDialog context={context} definitionIds={["one", "two"]} onMoved={onMoved} onClose={() => {}} />));
  click(await named("Expand Finance"));
  const destination = await vi.waitFor(() => {
    const found = [...document.querySelectorAll<HTMLInputElement>("input[data-folder-id]")].find(input => input.dataset.folderId === invoices.id);
    expect(found).toBeDefined();
    return found!;
  });
  click(destination);
  postJson.mockRejectedValueOnce(new Error("Someone deleted it."));
  submit();
  submit();
  await vi.waitFor(() => expect(document.body.textContent).toContain("Someone deleted it."));
  expect(destination.checked).toBe(true);
  expect(postJson).toHaveBeenCalledTimes(1);

  submit();
  await vi.waitFor(() => expect(onMoved).toHaveBeenCalledWith(invoices.id));
  expect(postJson).toHaveBeenLastCalledWith("/move", { definitionIds: ["one", "two"], folderId: invoices.id });
});

function renderPanel({ selected = null, selection = selected ? { id: selected.folder.id } : "all", canManage = true, onChanged = () => {} }: {
  selected?: WorkflowFolderDetail | null; selection?: WorkflowFolderSelection; canManage?: boolean; onChanged?(): void;
} = {}) {
  flushSync(() => root.render(<WorkflowFolderPanel context={context} selection={selection} selected={selected}
    canManage={canManage} includeDescendants={false} onSelect={() => {}} onIncludeDescendants={() => {}} onChanged={onChanged} />));
}

async function openRename() {
  click(await named("Actions for folder Finance"));
  click(await vi.waitFor(() => { const found = [...document.querySelectorAll<HTMLElement>("[role=menuitem]")].find(entry => entry.textContent === "Rename"); expect(found).toBeDefined(); return found!; }));
  await vi.waitFor(() => expect(document.querySelector("form input")).not.toBeNull());
}

const names = () => [...host.querySelectorAll(".wf-folder-tree-label")].map(label => label.textContent);
const named = (label: string) => vi.waitFor(() => { const found = document.querySelector<HTMLElement>(`[aria-label="${label}"]`); expect(found).not.toBeNull(); return found!; });
const item = (text: string) => vi.waitFor(() => {
  const found = [...host.querySelectorAll<HTMLElement>("[role=treeitem]")].find(candidate => candidate.textContent!.includes(text) && !candidate.querySelector("[role=treeitem]"));
  expect(found).toBeDefined();
  return found!;
});
function click(element: HTMLElement) { flushSync(() => element.click()); }
function press(element: Element, key: string) { flushSync(() => element.dispatchEvent(new KeyboardEvent("keydown", { key, bubbles: true }))); }
function submit() { flushSync(() => document.querySelector("form")!.dispatchEvent(new Event("submit", { bubbles: true, cancelable: true }))); }
