import { selectResourceAction } from "../../__tests__/testSupport";
import React from "react";
import { flushSync } from "react-dom";
import { createRoot } from "react-dom/client";
import { afterEach, describe, expect, it, vi } from "vitest";
import { AnonymousAuthProvider } from "@elsa-workflows/studio-sdk";
import { DashboardApi } from "../api";
import { TileOptionsDialog } from "../ResourceDialogs";
import { NamedDashboardsRoute } from "../NamedDashboards";
import { initialDefinition, type DashboardResource, type DatasetDeclaration, type Page, type QueryResult } from "../types";
import { stubApi, waitUntil } from "../../__tests__/testSupport";

const dataset: DatasetDeclaration = { id: "processing", ownerModuleId: "Acme", schemaRevision: "1", title: "Processing", description: "Declared records", fields: [], metrics: [] };
const question = (): DashboardResource => ({ id: "q1", kind: "question", revision: "r1", name: "Finance", description: "", ownerId: "owner", capabilities: { canRead: true, canEdit: true, canShare: true, canDelete: true, canCopy: true }, definition: initialDefinition(dataset), definitionState: "available", createdAt: "", updatedAt: "" });
const dashboard = (id = "d1", canDelete = true, name = "My Cockpit"): DashboardResource => ({ ...question(), id, kind: "dashboard", revision: "dashboard-r7", name, capabilities: { ...question().capabilities, canDelete }, tiles: [] });
const result = (marker = "42"): QueryResult => ({ outcome: "succeeded", columns: [{ id: "count", label: "Count", type: "integer" }], rows: [{ key: "one", values: { count: { type: "integer", value: marker } }, drill: { proof: "authorized-group" } }] });
const cleanups: (() => void)[] = [];
function mount(content: React.ReactNode) {
  const view = document.createElement("div"); document.body.append(view); const root = createRoot(view);
  flushSync(() => root.render(content)); cleanups.push(() => { flushSync(() => root.unmount()); view.remove(); }); return document.body;
}
function action(view: HTMLElement, text: string) {
  const actionName = text === "Refresh results" || text === "Preview question" ? "Preview" : text;
  const findButton = () => [...document.querySelectorAll<HTMLButtonElement>("button")].find(item => item.textContent?.trim() === actionName);
  let button = findButton();
  if (!button && view.querySelector('[aria-label="More question actions"]')) {
    flushSync(() => view.querySelector<HTMLButtonElement>('[aria-label="More question actions"]')!.click());
    button = findButton();
  }
  expect(button, `Action ${text}`).toBeDefined(); return button!;
}
function click(view: HTMLElement, text: string) { flushSync(() => action(view, text).click()); }
function editLimit(view: HTMLElement, value: string) {
  const build = view.querySelector<HTMLButtonElement>('.named-question-view-toolbar [data-tab-id="build"]');
  if (build?.getAttribute("aria-selected") !== "true") flushSync(() => build?.click());
  const sort = [...view.querySelectorAll<HTMLAnchorElement>(".named-query-section-nav a")].find(button => button.textContent?.startsWith("Sort"));
  if (sort?.getAttribute("aria-current") !== "page") flushSync(() => sort?.click());
  edit(view.querySelector<HTMLInputElement>('input[type="number"]')!, value);
}
function openProperties(view: HTMLElement) {
  const button = [...view.querySelectorAll<HTMLButtonElement>("button")].find(item => item.textContent?.trim() === "Properties");
  if (button?.getAttribute("aria-expanded") !== "true") flushSync(() => button?.click());
}
function edit(input: HTMLInputElement | HTMLTextAreaElement, value: string) {
  Object.getOwnPropertyDescriptor(input instanceof HTMLTextAreaElement ? HTMLTextAreaElement.prototype : HTMLInputElement.prototype, "value")!.set!.call(input, value);
  flushSync(() => input.dispatchEvent(new Event("input", { bubbles: true })));
}
function submitSearch(view: HTMLElement, value: string) {
  edit(view.querySelector<HTMLInputElement>('[aria-label="Search dashboards"]')!, value);
}
afterEach(() => { cleanups.splice(0).forEach(cleanup => cleanup()); vi.restoreAllMocks(); });

function dashboardCollection(items: DashboardResource[]) {
  window.history.replaceState({}, "", "/dashboards");
  const module = { ...stubApi(), dialogs: { prompt: vi.fn(async () => null), confirm: vi.fn(async () => false), alert: vi.fn(async () => undefined) } };
  const results = { items };
  const list = vi.spyOn(DashboardApi.prototype, "list").mockImplementation(async () => ({ items: results.items }));
  const navigate = vi.fn();
  const view = mount(<AnonymousAuthProvider><NamedDashboardsRoute api={module} kind="dashboard" view="list" navigate={navigate} /></AnonymousAuthProvider>);
  return { view, module, results, list, navigate };
}

describe("submitted collection scope", () => {
  it("searches once when the user pauses typing, without a Search button", async () => {
    window.history.replaceState({}, "", "/dashboards");
    const module = stubApi();
    const list = vi.spyOn(DashboardApi.prototype, "list").mockImplementation(async (_kind, ownership, query) => ({
      items: [{ ...question(), kind: "dashboard", name: `${ownership}:${query}` }]
    }));
    const view = mount(<AnonymousAuthProvider><NamedDashboardsRoute api={module} kind="dashboard" view="list" navigate={vi.fn()} /></AnonymousAuthProvider>);
    await waitUntil(() => view.textContent?.includes("mine:") === true);

    expect([...view.querySelectorAll<HTMLButtonElement>("button")].some(item => item.textContent?.trim() === "Search")).toBe(false);
    const input = view.querySelector<HTMLInputElement>('[aria-label="Search dashboards"]')!;
    edit(input, "o"); edit(input, "op"); edit(input, "ops");
    await vi.waitFor(() => expect(view.textContent).toContain("mine:ops"));
    expect(list.mock.calls.map(call => call[2])).toEqual(["", "ops"]);
  });

  it("does not call the collection empty while a cleared search is about to load", async () => {
    window.history.replaceState({}, "", "/dashboards");
    vi.spyOn(DashboardApi.prototype, "list").mockImplementation(async (_kind, _ownership, query) => ({ items: query ? [] : [dashboard()] }));
    const view = mount(<AnonymousAuthProvider><NamedDashboardsRoute api={stubApi()} kind="dashboard" view="list" navigate={vi.fn()} /></AnonymousAuthProvider>);
    await waitUntil(() => view.textContent?.includes("My Cockpit") === true);
    submitSearch(view, "zzz");
    await vi.waitFor(() => expect(view.textContent).toContain("No dashboards match your search"));
    submitSearch(view, "");
    expect(view.textContent).not.toContain("No dashboards yet");
    await vi.waitFor(() => expect(view.textContent).toContain("My Cockpit"));
  });

  it("preserves the submitted search when switching Mine to Shared with me", async () => {
    window.history.replaceState({}, "", "/dashboards"); const module = stubApi();
    const list = vi.spyOn(DashboardApi.prototype, "list").mockImplementation(async (_kind, ownership, query) => ({ items: [{ ...question(), kind: "dashboard", name: `${ownership}:${query}` }] }));
    const view = mount(<AnonymousAuthProvider><NamedDashboardsRoute api={module} kind="dashboard" view="list" navigate={vi.fn()} /></AnonymousAuthProvider>);
    await waitUntil(() => view.textContent?.includes("mine:") === true);
    submitSearch(view, "finance"); await vi.waitFor(() => expect(view.textContent).toContain("mine:finance"));
    click(view, "Shared with me"); await waitUntil(() => list.mock.calls.some(call => call[1] === "shared"));
    expect(list.mock.calls.at(-1)?.slice(0, 3)).toEqual(["dashboard", "shared", "finance"]);
    await waitUntil(() => view.textContent?.includes("shared:finance") === true);
    expect(view.querySelector<HTMLInputElement>('[aria-label="Search dashboards"]')?.value).toBe("finance");
  });

  it("carries the latest submitted search across ownership while that search is pending and ignores its old completion", async () => {
    window.history.replaceState({}, "", "/dashboards"); const module = stubApi();
    let finish!: (page: Page<DashboardResource>) => void; let pendingSignal!: AbortSignal;
    const list = vi.spyOn(DashboardApi.prototype, "list").mockImplementation(async (_kind, ownership, query, _cursor, signal) => {
      if (ownership === "mine" && query === "finance") { pendingSignal = signal!; return new Promise(resolve => { finish = resolve; }); }
      return { items: [{ ...question(), kind: "dashboard", name: `${ownership}:${query}` }] };
    });
    const view = mount(<AnonymousAuthProvider><NamedDashboardsRoute api={module} kind="dashboard" view="list" navigate={vi.fn()} /></AnonymousAuthProvider>);
    await waitUntil(() => view.textContent?.includes("mine:") === true);
    submitSearch(view, "operations"); await vi.waitFor(() => expect(view.textContent).toContain("mine:operations"));
    submitSearch(view, "finance"); await vi.waitFor(() => expect(finish).toBeDefined()); click(view, "Shared with me");
    await waitUntil(() => list.mock.calls.some(call => call[1] === "shared"));
    expect(list.mock.calls.at(-1)?.slice(0, 3)).toEqual(["dashboard", "shared", "finance"]); expect(pendingSignal.aborted).toBe(true);
    finish({ items: [{ ...question(), kind: "dashboard", name: "LATE-MINE-RESULT" }] });
    await waitUntil(() => view.textContent?.includes("shared:finance") === true);
    expect(view.textContent).not.toContain("LATE-MINE-RESULT");
    flushSync(() => view.querySelector<HTMLButtonElement>('button[aria-label="Refresh dashboards"]')!.click()); await waitUntil(() => list.mock.calls.filter(call => call[1] === "shared").length === 2);
    expect(list.mock.calls.at(-1)?.[2]).toBe("finance");
  });
});

describe("dashboard collection deletion", () => {
  it("shows Delete only when the resource capability allows it", async () => {
    const { view } = dashboardCollection([dashboard(), dashboard("d2", false, "Read-only dashboard")]);
    await waitUntil(() => view.textContent?.includes("Read-only dashboard") === true);
    expect(view.querySelector('button[aria-label="Actions for My Cockpit"]')).not.toBeNull();
    expect(view.querySelector('button[aria-label="Actions for Read-only dashboard"]')).toBeNull();
  });

  it("leaves the collection unchanged when deletion is canceled", async () => {
    const { view, module, list } = dashboardCollection([dashboard()]);
    await waitUntil(() => view.textContent?.includes("My Cockpit") === true);
    selectResourceAction(view, "Actions for My Cockpit", "Delete"); await waitUntil(() => module.dialogs.confirm.mock.calls.length === 1);
    expect(module.dialogs.confirm).toHaveBeenCalledWith(expect.objectContaining({ title: "Delete dashboard", message: expect.stringContaining("My Cockpit"), tone: "danger" }));
    expect(module.backend.http.deleteJson).not.toHaveBeenCalled();
    expect(list).toHaveBeenCalledOnce(); expect(view.textContent).toContain("My Cockpit");
  });

  it("deletes with the listed revision, refreshes the current collection, and does not navigate", async () => {
    const { view, module, results, list, navigate } = dashboardCollection([dashboard()]);
    const deleteJson = vi.spyOn(module.backend.http, "deleteJson").mockImplementation(async () => { results.items = []; return {}; });
    module.dialogs.confirm.mockResolvedValue(true);
    await waitUntil(() => view.textContent?.includes("My Cockpit") === true);
    selectResourceAction(view, "Actions for My Cockpit", "Delete"); await waitUntil(() => list.mock.calls.length === 2);
    expect(deleteJson).toHaveBeenCalledWith(expect.stringContaining("/dashboards/d1"), expect.objectContaining({ headers: { "If-Match": '"dashboard-r7"' } }));
    expect(list.mock.calls.at(-1)?.slice(0, 3)).toEqual(["dashboard", "mine", ""]);
    expect(view.textContent).not.toContain("My Cockpit"); expect(navigate).not.toHaveBeenCalled();
    expect(document.activeElement).toBe(view.querySelector('[aria-label="Search dashboards"]'));
  });

  it("keeps the row and reports a deletion failure", async () => {
    const { view, module, list } = dashboardCollection([dashboard()]);
    vi.spyOn(module.backend.http, "deleteJson").mockRejectedValue(new Error("Delete was rejected"));
    module.dialogs.confirm.mockResolvedValue(true);
    await waitUntil(() => view.textContent?.includes("My Cockpit") === true);
    selectResourceAction(view, "Actions for My Cockpit", "Delete"); await waitUntil(() => view.querySelector('[role="alert"]')?.textContent?.includes("Delete was rejected") === true);
    expect(view.textContent).toContain("My Cockpit"); expect(list).toHaveBeenCalledOnce();
  });
});

describe("questions and dashboards collection guidance", () => {
  it("explains standalone querying and dashboard reuse on the Questions collection and empty states", async () => {
    window.history.replaceState({}, "", "/questions");
    const module = stubApi();
    vi.spyOn(DashboardApi.prototype, "list").mockResolvedValue({ items: [] });
    const view = mount(<AnonymousAuthProvider><NamedDashboardsRoute api={module} kind="question" view="list" navigate={vi.fn()} /></AnonymousAuthProvider>);

    await waitUntil(() => view.textContent?.includes("No questions yet") === true);
    expect(view.textContent).toContain("Save reusable queries and visualizations over your data. Run them standalone or place them on dashboards.");
    expect(view.textContent).toContain("Build a query and visualization using controls or the assistant. Run it directly, share it, or reuse it across dashboards.");

    click(view, "Shared with me");
    await waitUntil(() => view.textContent?.includes("Nothing has been shared with you") === true);
    expect(view.textContent).toContain("Questions shared with you appear here and always run with your current data access.");
  });
});

function savedQuestionEditor() {
  window.history.replaceState({}, "", "/questions/q1"); const module = stubApi(); let current = question();
  module.backend.http.getJson = vi.fn(async (url: string) => url.endsWith("dashboard-datasets") ? { items: [dataset] } : current) as typeof module.backend.http.getJson;
  const post = vi.fn(async (url: string, _body: unknown, init?: { headers?: Record<string, string>; signal?: AbortSignal }) => {
    if (url.endsWith("/drill") && init?.headers?.["If-Match"] !== `"${current.revision}"`) throw Object.assign(new Error("The definition changed. Reload before drilling."), { status: 412 });
    return result();
  });
  module.backend.http.postJson = post as typeof module.backend.http.postJson;
  const put = vi.fn(async (_url: string, body: { description: string; definition?: DashboardResource["definition"] }) => {
    current = { ...current, revision: "r2", description: body.description, definition: body.definition }; return current;
  });
  module.backend.http.putJson = put as typeof module.backend.http.putJson;
  const view = mount(<AnonymousAuthProvider><NamedDashboardsRoute api={module} kind="question" view="detail" navigate={vi.fn()} /></AnonymousAuthProvider>);
  async function saveQuestion() {
    expect(view.textContent).toContain("Unsaved changes");
    click(view, "Save question");
    await vi.waitFor(() => expect(view.textContent).toContain("Saved question"));
    expect(put).toHaveBeenCalledOnce();
  }
  return { view, post, saveQuestion, module };
}

describe("accepted definition result binding", () => {
  it.each(["metadata", "definition"] as const)("clears the old %s preview on save and enables current-revision refresh and drill", async change => {
    const { view, post, saveQuestion } = savedQuestionEditor();
    await waitUntil(() => view.querySelector(".named-query-section-nav") !== null);
    if (change === "definition") editLimit(view, "7");
    click(view, change === "definition" ? "Preview question" : "Refresh results"); await waitUntil(() => view.querySelector(".named-result") !== null);
    if (change === "metadata") { openProperties(view); edit(view.querySelector("textarea")!, "Updated description"); }
    await saveQuestion();
    expect(view.querySelector(".named-result")).toBeNull();
    expect(view.textContent).not.toContain("Save this question before investigating its changed definition.");
    expect(view.textContent).not.toContain("current data access could not be established");
    expect(action(view, "Refresh results").disabled).toBe(false);
    click(view, "Refresh results"); await waitUntil(() => view.querySelector(".named-result") !== null);
    const execute = post.mock.calls.filter(call => call[0].endsWith("/execute")).at(-1)!; expect(execute[2]?.headers).toEqual({ "If-Match": '"r2"' });
    click(view, "View matching records"); await waitUntil(() => post.mock.calls.some(call => call[0].endsWith("/drill")));
    const drill = post.mock.calls.find(call => call[0].endsWith("/drill"))!; expect(drill[2]?.headers).toEqual({ "If-Match": '"r2"' });
    await waitUntil(() => view.querySelector('[role="dialog"] .named-result') !== null); expect(view.textContent).not.toContain("Reload before drilling");
  });

  it("aborts an old in-flight refresh when save accepts a new revision and rejects its late result", async () => {
    const { view, module, saveQuestion } = savedQuestionEditor();
    let finish!: (value: QueryResult) => void;
    let signal!: AbortSignal;
    module.backend.http.postJson = vi.fn((_url: string, _body: unknown, init?: { signal?: AbortSignal }) => { signal = init!.signal!; return new Promise(resolve => { finish = resolve; }); }) as typeof module.backend.http.postJson;
    await waitUntil(() => view.querySelector(".named-question-view-toolbar") !== null); click(view, "Refresh results"); await waitUntil(() => typeof finish === "function");
    openProperties(view);
    edit(view.querySelector("textarea")!, "Saved while refresh is pending");
    await saveQuestion();
    expect(signal.aborted).toBe(true); finish(result("STALE-R1-COMPLETION"));
    await new Promise(resolve => setTimeout(resolve, 0)); expect(view.textContent).not.toContain("STALE-R1-COMPLETION"); expect(view.querySelector(".named-result")).toBeNull();
    expect(action(view, "Refresh results").disabled).toBe(false);
  });
});

describe("saved comparison aliases", () => {
  it.each([[true, "rate"], [true, "current.rate"], [false, "rate"], [false, "current.rate"]] as const)("retains metric binding %s/%s in question and tile controls", async (comparison, binding) => {
    window.history.replaceState({}, "", "/questions/q1");
    const saved = question();
    saved.definition!.query.metrics = [{ alias: "rate", metric: "workflow.failure-rate", revision: "1" }];
    saved.definition!.query.comparison = comparison ? { mode: "absolute", from: "2026-10-01T00:00:00Z", to: "2026-10-08T00:00:00Z" } : undefined;
    saved.definition!.query.sort = [{ reference: binding, direction: "ascending", nulls: "last" }];
    saved.definition!.visualization = { kind: "metric", y: [binding] };
    const api = stubApi();
    api.backend.http.getJson = vi.fn(async (url: string) => url.includes("dashboard-datasets") ? { items: [dataset] } : saved) as typeof api.backend.http.getJson;
    const view = mount(<AnonymousAuthProvider><NamedDashboardsRoute api={api} kind="question" view="detail" navigate={vi.fn()} /></AnonymousAuthProvider>);
    await waitUntil(() => view.querySelector('[aria-label="Question workspace views"]') !== null);
    click(view, "Properties");
    const values = view.querySelector<HTMLSelectElement>('select[multiple]')!;
    expect([...values.selectedOptions].map(option => option.value)).toEqual([binding]);
    expect([...view.querySelectorAll<HTMLSelectElement>("select")].some(select => select.value === binding && !select.multiple)).toBe(true);
    const client = new DashboardApi(stubApi().backend); vi.spyOn(client, "get").mockResolvedValue(saved);
    const tile = mount(<TileOptionsDialog api={client} tile={{ id: "tile", questionId: "q1", size: "medium" }} onClose={vi.fn()} onApply={vi.fn()} />);
    await waitUntil(() => tile.querySelector('select[multiple]') !== null);
    expect([...tile.querySelector<HTMLSelectElement>('select[multiple]')!.selectedOptions].map(option => option.value)).toEqual([binding]);
  });
});
