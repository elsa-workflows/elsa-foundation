import React from "react";
import { flushSync } from "react-dom";
import { createRoot, type Root } from "react-dom/client";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import type { StudioEndpointContext } from "@elsa-workflows/studio-sdk";
import { afterEach, beforeEach, expect, it, vi } from "vitest";
import { clearApiCapabilityCache } from "../../shared/capabilities";
import { setDialogs } from "../../shared/dialogs";
import { WorkflowViewsPage } from "../WorkflowViewsPage";

const views = [
  { id: "mine", name: "My drafts", shared: false, revision: "3", columns: ["tags"], canEdit: true, canDelete: true, query: { searchTerm: "invoice", sort: "modified" } },
  { id: "team", name: "Team", shared: true, revision: "1", columns: [], canEdit: false, canDelete: false, query: { state: "active" } }
];
const links = [{ rel: "workflow-views", href: "views" }, { rel: "workflow-view", href: "views/{viewId}", templated: true }];
const getJson = async (url: string) => url === "/capabilities"
  ? { capabilities: [{ id: "elsa.api.workflow-design", contractVersion: "1", links }] }
  : { items: views, permissions: { canShareViews: false } };
const navigate = vi.fn();
const putJson = vi.fn<(url: string, body: unknown) => Promise<unknown>>();
const deleteJson = vi.fn<(url: string) => Promise<unknown>>();
let host: HTMLDivElement;
let root: Root;

beforeEach(async () => {
  setDialogs({ confirm: async () => true, prompt: async () => null, alert: async () => {} });
  Element.prototype.scrollIntoView = vi.fn();
  host = document.body.appendChild(document.createElement("div"));
  root = createRoot(host);
  flushSync(() => root.render(<QueryClientProvider client={new QueryClient()}>
    <WorkflowViewsPage context={{ baseUrl: "https://elsa.test", http: { getJson, putJson, deleteJson } } as unknown as StudioEndpointContext} navigate={navigate} />
  </QueryClientProvider>));
  await vi.waitFor(() => expect(host.textContent).toContain("My drafts"));
});

afterEach(() => {
  flushSync(() => root.unmount());
  host.remove();
  clearApiCapabilityCache();
  vi.resetAllMocks();
});

it("opens the definitions list with the view's filters, sorting and columns", () => {
  host.querySelector<HTMLElement>("tbody a")!.click();
  expect(navigate).toHaveBeenCalledWith("/workflows/definitions?search=invoice&sort=modified&view=mine&columns=tags");
});

it("offers only the changes that the server allows for the view", async () => {
  expect((await openMenu("Team")).map(item => item.textContent)).toEqual(["Open"]);
});

it("keeps the query of a view that is renamed", async () => {
  await choose("My drafts", "Edit");
  const name = await vi.waitFor(() => document.querySelector<HTMLInputElement>("[role=dialog] input[maxlength]")!);
  expect(document.querySelector<HTMLInputElement>("[role=dialog] input[type=checkbox]")!.disabled).toBe(true);
  flushSync(() => {
    Object.getOwnPropertyDescriptor(HTMLInputElement.prototype, "value")!.set!.call(name, " Invoices ");
    name.dispatchEvent(new Event("input", { bubbles: true }));
  });
  name.form!.requestSubmit();
  await vi.waitFor(() => expect(putJson).toHaveBeenCalledWith("/views/mine", { name: "Invoices", query: views[0].query, shared: false, columns: ["tags"], revision: "3" }));
  await vi.waitFor(() => expect(document.querySelector("[role=dialog]")).toBeNull());
});

it("removes a deleted view, and keeps it with the reason when the server refuses", async () => {
  deleteJson.mockRejectedValueOnce(new Error("Someone changed it."));
  await choose("My drafts", "Delete");
  await vi.waitFor(() => expect(host.textContent).toContain("My drafts could not be deleted. Someone changed it."));

  await choose("My drafts", "Delete");
  await vi.waitFor(() => expect(host.textContent).not.toContain("My drafts"));
  expect(host.textContent).toContain("Team");
});

async function openMenu(view: string) {
  flushSync(() => host.querySelector<HTMLElement>(`[aria-label="Actions for ${view}"]`)!.click());
  return await vi.waitFor(() => {
    const items = [...document.querySelectorAll<HTMLElement>("[role=menuitem]")];
    expect(items.length).toBeGreaterThan(0);
    return items;
  });
}

async function choose(view: string, action: string) {
  (await openMenu(view)).find(item => item.textContent === action)!.click();
}
