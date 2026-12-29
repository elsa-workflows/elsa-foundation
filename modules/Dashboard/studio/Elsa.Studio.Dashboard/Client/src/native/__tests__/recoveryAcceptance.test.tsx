import React from "react";
import { flushSync } from "react-dom";
import { createRoot } from "react-dom/client";
import { afterEach, describe, expect, it, vi } from "vitest";
import { AnonymousAuthProvider } from "@elsa-workflows/studio-sdk";
import { DashboardApi } from "../api";
import { NamedDashboardsRoute, QuestionTile } from "../NamedDashboards";
import { ShareDialog, HistoryDialog } from "../ResourceDialogs";
import { initialDefinition, type DashboardResource, type DatasetDeclaration, type QueryResult } from "../types";
import { selectResourceAction, stubApi, waitUntil } from "../../__tests__/testSupport";

const dataset: DatasetDeclaration = { id: "acme", ownerModuleId: "Acme", schemaRevision: "1", title: "Processing", description: "Declared data", fields: [], metrics: [] };
const resource = (): DashboardResource => ({ id: "q1", kind: "question", revision: "r1", name: "Shared question", description: "", ownerId: "owner", capabilities: { canRead: true, canEdit: true, canShare: true, canDelete: true, canCopy: true }, definition: initialDefinition(dataset), definitionState: "available", createdAt: "", updatedAt: "" });
const result = (marker: string): QueryResult => ({ outcome: "succeeded", columns: [{ id: "value", label: "Count", type: "integer" }], rows: [{ key: "row", values: { value: { type: "integer", value: marker } } }] });
const cleanups: (() => void)[] = [];
function mount(children: React.ReactNode) {
  const view = document.createElement("div"); document.body.append(view); const root = createRoot(view);
  flushSync(() => root.render(children)); cleanups.push(() => { flushSync(() => root.unmount()); view.remove(); }); return document.body;
}
function click(view: HTMLElement, name: string) {
  const action = name === "Refresh results" || name === "Preview question" ? "Preview" : name;
  const findButton = () => [...document.querySelectorAll<HTMLButtonElement>("button")].find(item => item.textContent?.trim() === action || item.getAttribute("aria-label") === action);
  let button = findButton();
  if (!button && view.querySelector('[aria-label="More question actions"]')) {
    flushSync(() => view.querySelector<HTMLButtonElement>('[aria-label="More question actions"]')!.click());
    button = findButton();
  }
  expect(button, `Action ${name}`).toBeDefined(); flushSync(() => button!.click());
}
function edit(input: HTMLInputElement, value: string) {
  Object.getOwnPropertyDescriptor(HTMLInputElement.prototype, "value")!.set!.call(input, value);
  flushSync(() => input.dispatchEvent(new Event("input", { bubbles: true })));
}
function editor(saved: DashboardResource) {
  const view = saved.kind === "dashboard" ? "edit" : "detail";
  window.history.replaceState({}, "", `/${saved.kind}s/${saved.id}${view === "edit" ? "/edit" : ""}`);
  const api = stubApi();
  const dialogs = { confirm: vi.fn(async (_options: unknown) => true), prompt: vi.fn(async (_options: unknown) => null), alert: vi.fn(async (_options: unknown) => undefined) };
  const full = { ...api, dialogs };
  api.backend.http.getJson = vi.fn(async (url: string) => url.includes("dashboard-datasets") ? { items: [dataset] } : url.includes("/dashboards/") ? saved : resource()) as typeof api.backend.http.getJson;
  if (saved.kind === "question") api.backend.http.getJson = vi.fn(async (url: string) => url.includes("dashboard-datasets") ? { items: [dataset] } : saved) as typeof api.backend.http.getJson;
  api.backend.http.postJson = vi.fn(async () => result("0")) as typeof api.backend.http.postJson;
  const container = mount(<AnonymousAuthProvider><NamedDashboardsRoute api={full} kind={saved.kind} view={view} navigate={vi.fn()} /></AnonymousAuthProvider>);
  return { api, dialogs, view: container };
}
afterEach(() => { cleanups.splice(0).forEach(cleanup => cleanup()); vi.restoreAllMocks(); });

describe("native product recovery", () => {
  it("removes a loaded preview and definition when validation loses resource access", async () => {
    const { api, view } = editor(resource());
    api.backend.http.postJson = vi.fn(async (url: string) => {
      if (url.endsWith("/validate")) throw Object.assign(new Error("Current access denied"), { status: 403 });
      return result("731987");
    }) as typeof api.backend.http.postJson;
    await waitUntil(() => view.querySelector(".named-query-controls") !== null);
    click(view, "Refresh results"); await waitUntil(() => view.textContent?.includes("731987") === true);
    click(view, "Validate question"); await waitUntil(() => view.textContent?.includes("Current access denied") === true);
    expect(view.textContent).not.toContain("731987");
    expect(view.querySelector(".named-query-controls")).toBeNull();
  });

  it("never reveals the parent preview again after history inspection loses read access", async () => {
    const { api, view } = editor(resource());
    api.backend.http.postJson = vi.fn(async () => result("891357")) as typeof api.backend.http.postJson;
    vi.spyOn(DashboardApi.prototype, "history").mockResolvedValue({ items: [{ revision: "r0", name: "PRIVATE-REVISION", description: "", actorId: "owner", updatedAt: "2026-11-01T00:00:00Z" }] });
    vi.spyOn(DashboardApi.prototype, "revision").mockRejectedValue(Object.assign(new Error("History read revoked"), { status: 403 }));
    await waitUntil(() => view.querySelector(".named-query-controls") !== null);
    click(view, "Refresh results"); await waitUntil(() => view.textContent?.includes("891357") === true);
    selectResourceAction(view, "More question actions", "History"); await waitUntil(() => view.querySelector('[aria-label="Inspect revision r0"]') !== null);
    expect(view.textContent).not.toContain("PRIVATE-REVISION");
    click(view, "Inspect revision r0"); await waitUntil(() => view.textContent?.includes("History read revoked") === true);
    if (view.querySelector('[role="dialog"]')) click(view, "Close");
    expect(view.textContent).not.toContain("891357");
    expect(view.querySelector(".named-query-controls")).toBeNull();
  });

  it.each([403, 404])("removes loaded history identities after revision inspection loses access (%s)", async status => {
    const api = new DashboardApi(stubApi().backend);
    vi.spyOn(api, "history").mockResolvedValue({ items: [{ revision: "r0", name: "PROTECTED-HISTORICAL-NAME", updatedAt: "2026-11-01T00:00:00Z", description: "", actorId: "owner" }] });
    vi.spyOn(api, "revision").mockRejectedValue(Object.assign(new Error("Revision unavailable"), { status }));
    const view = mount(<HistoryDialog api={api} resource={resource()} onAccessLost={vi.fn()} onClose={vi.fn()} onRestored={vi.fn()} />);
    await waitUntil(() => view.querySelector('[aria-label="Inspect revision r0"]') !== null);
    expect(view.textContent).not.toContain("PROTECTED-HISTORICAL-NAME");
    click(view, "Inspect revision r0"); await waitUntil(() => view.textContent?.includes("Revision unavailable") === true);
    expect(view.textContent).not.toContain("PROTECTED-HISTORICAL-NAME");
    expect(view.textContent).not.toContain("Inspect revision r0");
    expect(view.textContent).not.toContain("Restore revision r0");
  });

  it("keeps an unavailable audience unknown until a successful retry, then preserves existing grants", async () => {
    const api = new DashboardApi(stubApi().backend);
    const audience = vi.spyOn(api, "audience").mockRejectedValueOnce(new Error("Audience temporarily unavailable")).mockResolvedValueOnce({ items: [{ kind: "user", id: "existing-viewer", access: "viewer" }] });
    const share = vi.spyOn(api, "share").mockResolvedValue(resource());
    const view = mount(<ShareDialog api={api} resource={resource()} onClose={vi.fn()} onSaved={vi.fn()} />);
    await waitUntil(() => view.textContent?.includes("Audience temporarily unavailable") === true);
    expect(view.textContent).not.toContain("Personal. No audience grants.");
    click(view, "Retry current audience"); await waitUntil(() => view.textContent?.includes("existing-viewer") === true);
    click(view, "Save audience"); await waitUntil(() => share.mock.calls.length === 1);
    expect(audience).toHaveBeenCalledTimes(2); expect(share.mock.calls[0][1]).toEqual([{ kind: "user", id: "existing-viewer", access: "viewer" }]);
  });

  it("preserves usable focus on a tile moved to the last and first positions", async () => {
    const saved = { ...resource(), kind: "dashboard" as const, id: "d1", tiles: [{ id: "one", questionId: "q1", size: "wide" as const }, { id: "two", questionId: "q1", size: "medium" as const }] };
    const { view } = editor(saved);
    await waitUntil(() => view.querySelectorAll("[data-tile-id]").length === 2);
    const later = view.querySelector<HTMLButtonElement>('[data-tile-id="one"] button[data-move="1"]')!; later.focus(); flushSync(() => later.click());
    await waitUntil(() => document.activeElement === view.querySelector('[data-tile-id="one"] button[data-move="-1"]'));
    expect((document.activeElement as HTMLButtonElement).disabled).toBe(false);
    flushSync(() => view.querySelector<HTMLButtonElement>('[data-tile-id="one"] button[data-move="-1"]')!.click());
    await waitUntil(() => document.activeElement === view.querySelector('[data-tile-id="one"] button[data-move="1"]'));
  });

  it("requires confirmation to replace a withheld query with a blank local draft without disclosing or saving old fields", async () => {
    const { api, dialogs, view } = editor({ ...resource(), definition: undefined, definitionState: "withheld", capabilities: { ...resource().capabilities, canCopy: false } });
    const put = vi.spyOn(api.backend.http, "putJson").mockResolvedValue({ ...resource(), revision: "repaired-r2" });
    await waitUntil(() => view.textContent?.includes("Parts of this definition are withheld") === true);
    dialogs.confirm.mockResolvedValueOnce(false); click(view, "Replace unavailable query");
    await waitUntil(() => dialogs.confirm.mock.calls.length === 1); expect(view.querySelector(".named-query-controls")).toBeNull();
    click(view, "Replace unavailable query"); await waitUntil(() => view.querySelector(".named-query-controls") !== null);
    expect(view.querySelector<HTMLSelectElement>('[data-query-path="query.dataset"] select')?.value).toBe("");
    expect(view.textContent).toContain("Nothing has been saved"); expect(put).not.toHaveBeenCalled();
    expect(dialogs.confirm.mock.calls[1][0]).toMatchObject({ message: expect.stringContaining("blank") });
    const source = view.querySelector<HTMLSelectElement>('[data-query-path="query.dataset"] select')!;
    flushSync(() => { source.value = dataset.id; source.dispatchEvent(new Event("change", { bubbles: true })); });
    click(view, "Save question"); await waitUntil(() => put.mock.calls.length === 1);
    expect(view.querySelector(".named-query-controls")).not.toBeNull(); expect(view.textContent).not.toContain("Parts of this definition are withheld");
    expect(put.mock.calls[0][1]).toMatchObject({ definition: { query: { dataset: { id: "acme" } } } });
    expect(put.mock.calls[0][1]).not.toHaveProperty("preserveDefinition");
  });

  it("does not offer replacement of withheld content to a read-only viewer", async () => {
    const { view } = editor({ ...resource(), definition: undefined, definitionState: "withheld", capabilities: { ...resource().capabilities, canEdit: false, canCopy: false } });
    await waitUntil(() => view.textContent?.includes("Parts of this definition are withheld") === true);
    expect(view.textContent).not.toContain("Replace unavailable query");
  });

  it.each(["manual", "save", "preview"] as const)("uses structured native validation after %s to associate corrections and focus the affected input", async mode => {
    const saved = resource(); saved.definition!.query.time = { field: "startedAt", from: "invalid", to: "2026-11-06T00:00:00Z", timeZone: "UTC", weekStart: "monday" };
    const { api, view } = editor(saved);
    const post = vi.fn(async (url: string) => {
      if (!url.endsWith("/validate")) throw Object.assign(new Error("Invalid question settings."), { status: 422 });
      return { isValid: false, problems: [{ code: "INVALID_TIME", path: "query.time.from", message: "Supply an ISO UTC start instant." }, { code: "INVALID_VISUALIZATION", path: "visualization.y", message: "Choose a numeric value column." }] };
    });
    api.backend.http.postJson = post as typeof api.backend.http.postJson;
    vi.spyOn(api.backend.http, "putJson").mockRejectedValue(Object.assign(new Error("Invalid question settings."), { status: 422 }));
    await waitUntil(() => view.querySelector(".named-query-controls") !== null); click(view, mode === "manual" ? "Validate question" : mode === "save" ? "Save question" : "Refresh results");
    await waitUntil(() => view.textContent?.includes("Supply an ISO UTC start instant.") === true);
    const time = view.querySelector<HTMLElement>('[data-query-path="query.time"]')!;
    expect(time.getAttribute("aria-invalid")).toBe("true"); expect(time.textContent).toContain("Supply an ISO UTC start instant.");
    const input = view.querySelector<HTMLInputElement>('[data-query-path="query.time.from"]')!;
    await waitUntil(() => document.activeElement === input); expect(input.value).toBe("invalid");
    click(view, "Properties");
    expect(view.querySelector('[data-query-path="visualization"]')?.getAttribute("aria-invalid")).toBe("true");
    expect(post.mock.calls.at(-1)![0]).toMatch(/dashboard-queries\/validate$/);
  });

  it("shows only disclosed dashboard reuse and confirms before updating the referenced query", async () => {
    const saved = { ...resource(), uses: [{ id: "visible-dashboard", name: "Operations", tileCount: 2 }] };
    const { api, dialogs, view } = editor(saved);
    const put = vi.spyOn(api.backend.http, "putJson").mockResolvedValue({ ...saved, revision: "r2" });
    await waitUntil(() => view.querySelector(".named-query-section-nav") !== null);
    const sort = [...view.querySelectorAll<HTMLAnchorElement>(".named-query-section-nav a")].find(button => button.textContent?.startsWith("Sort"))!;
    flushSync(() => sort.click());
    edit(view.querySelector<HTMLInputElement>('input[type="number"]')!, "7");
    expect(view.textContent).toContain("Dashboards using this question"); expect(view.textContent).toContain("Operations");
    expect(view.textContent).not.toContain("No other dashboards");
    dialogs.confirm.mockResolvedValueOnce(false); click(view, "Save question");
    await waitUntil(() => dialogs.confirm.mock.calls.length === 1); expect(put).not.toHaveBeenCalled();
    expect(dialogs.confirm.mock.calls[0][0]).toMatchObject({ message: expect.stringContaining("Save draft as new question") });
  });

  it("marks the current revision, previews older definitions, and confirms before replacing unsaved edits", async () => {
    const api = new DashboardApi(stubApi().backend);
    const saved = resource();
    const older = { ...saved, revision: "r0", name: "Earlier title", description: "Earlier description" };
    vi.spyOn(api, "history").mockResolvedValue({ items: [
      { revision: "r1", name: saved.name, description: saved.description, actorId: "owner", updatedAt: "2026-11-02T00:00:00Z" },
      { revision: "r0", name: older.name, description: older.description, actorId: "owner", updatedAt: "2026-11-01T00:00:00Z" }
    ] });
    const readRevision = vi.spyOn(api, "revision").mockResolvedValue(older);
    const restore = vi.spyOn(api, "restore").mockResolvedValue({ ...saved, revision: "r2" });
    const onRestored = vi.fn();
    const view = mount(<HistoryDialog api={api} resource={saved} hasUnsavedChanges onAccessLost={vi.fn()} onClose={vi.fn()} onRestored={onRestored} />);

    await waitUntil(() => view.textContent?.includes("Current") === true);
    expect(view.querySelector('[aria-label="Inspect revision r1"]')?.getAttribute("aria-pressed")).toBe("true");
    expect(view.querySelector('[aria-label="Restore revision r1"]')).toBeNull();
    expect(readRevision).not.toHaveBeenCalled();

    click(view, "Inspect revision r0");
    await waitUntil(() => view.textContent?.includes("Earlier description") === true);
    expect(view.querySelector('.named-history-technical button')?.getAttribute("aria-expanded")).toBe("false");
    click(view, "Restore revision r0");
    await waitUntil(() => view.textContent?.includes("Unsaved changes will be replaced") === true);
    expect(restore).not.toHaveBeenCalled();
    click(view, "Cancel restore");
    expect(restore).not.toHaveBeenCalled();

    click(view, "Restore revision r0");
    click(view, "Confirm restore r0");
    await waitUntil(() => restore.mock.calls.length === 1);
    expect(restore.mock.calls[0][1]).toBe("r0");
    expect(onRestored).toHaveBeenCalledWith(expect.objectContaining({ revision: "r2" }));
  });

  it("allows read-only revision inspection without offering restore", async () => {
    const api = new DashboardApi(stubApi().backend);
    const saved = { ...resource(), capabilities: { ...resource().capabilities, canEdit: false } };
    const older = { ...saved, revision: "r0", name: "Read-only historical title", description: "Read-only historical description" };
    vi.spyOn(api, "history").mockResolvedValue({ items: [
      { revision: saved.revision, name: saved.name, description: saved.description, actorId: "owner", updatedAt: "2026-11-02T00:00:00Z" },
      { revision: older.revision, name: older.name, description: older.description, actorId: "owner", updatedAt: "2026-11-01T00:00:00Z" }
    ] });
    vi.spyOn(api, "revision").mockResolvedValue(older);
    const view = mount(<HistoryDialog api={api} resource={saved} onAccessLost={vi.fn()} onClose={vi.fn()} onRestored={vi.fn()} />);

    await waitUntil(() => view.querySelector('[aria-label="Inspect revision r0"]') !== null);
    click(view, "Inspect revision r0");
    await waitUntil(() => view.textContent?.includes("Read-only historical description") === true);
    expect(view.querySelector('[aria-label="Restore revision r0"]')).toBeNull();
    expect(view.textContent).not.toContain("Restore this revision");
  });

  it("does not render a withheld historical definition", async () => {
    const api = new DashboardApi(stubApi().backend);
    const saved = { ...resource(), revision: "r2" };
    vi.spyOn(api, "history").mockResolvedValue({ items: [
      { revision: "r0", name: "PROTECTED-SUMMARY-NAME", description: "", actorId: "owner", updatedAt: "2026-11-01T00:00:00Z" }
    ] });
    vi.spyOn(api, "revision").mockResolvedValue({ ...saved, revision: "r0", name: "PROTECTED-DETAIL-NAME", description: "PROTECTED-DESCRIPTION", definition: undefined, definitionState: "withheld" });
    const view = mount(<HistoryDialog api={api} resource={saved} onAccessLost={vi.fn()} onClose={vi.fn()} onRestored={vi.fn()} />);

    await waitUntil(() => view.querySelector('[aria-label="Inspect revision r0"]') !== null);
    expect(view.textContent).not.toContain("PROTECTED-SUMMARY-NAME");
    click(view, "Inspect revision r0");
    await waitUntil(() => view.textContent?.includes("withheld") === true);
    expect(view.textContent).not.toContain("PROTECTED-DETAIL-NAME");
    expect(view.textContent).not.toContain("PROTECTED-DESCRIPTION");
    expect(view.querySelector("pre")).toBeNull();
  });

  it("shows an empty state after a successful history load and retries a failed load", async () => {
    const api = new DashboardApi(stubApi().backend);
    const history = vi.spyOn(api, "history").mockRejectedValueOnce(new Error("History temporarily unavailable")).mockResolvedValueOnce({ items: [] });
    const view = mount(<HistoryDialog api={api} resource={resource()} onAccessLost={vi.fn()} onClose={vi.fn()} onRestored={vi.fn()} />);

    await waitUntil(() => view.textContent?.includes("History temporarily unavailable") === true);
    click(view, "Retry history");
    await waitUntil(() => view.textContent?.includes("No saved revisions yet") === true);
    expect(history).toHaveBeenCalledTimes(2);
  });

  it("ignores a late revision snapshot after another version has been selected", async () => {
    const api = new DashboardApi(stubApi().backend);
    const saved = { ...resource(), revision: "r2" };
    const requests = new Map<string, (value: DashboardResource) => void>();
    vi.spyOn(api, "history").mockResolvedValue({ items: [
      { revision: "r2", name: "", description: "", actorId: "owner", updatedAt: "2026-11-02T00:00:00Z" },
      { revision: "r1", name: "", description: "", actorId: "owner", updatedAt: "2026-11-01T00:00:00Z" },
      { revision: "r0", name: "", description: "", actorId: "owner", updatedAt: "2026-10-31T00:00:00Z" }
    ] });
    vi.spyOn(api, "revision").mockImplementation((_resource, revision) => new Promise(resolve => requests.set(revision, resolve)));
    const view = mount(<HistoryDialog api={api} resource={saved} onAccessLost={vi.fn()} onClose={vi.fn()} onRestored={vi.fn()} />);

    await waitUntil(() => view.querySelector('[aria-label="Inspect revision r0"]') !== null);
    click(view, "Inspect revision r0");
    click(view, "Inspect revision r1");
    await waitUntil(() => requests.size === 2);
    flushSync(() => requests.get("r1")!({ ...saved, revision: "r1", name: "Selected newer snapshot" }));
    await waitUntil(() => view.textContent?.includes("Selected newer snapshot") === true);
    flushSync(() => requests.get("r0")!({ ...saved, revision: "r0", name: "Stale older snapshot" }));
    await new Promise(resolve => setTimeout(resolve, 0));
    expect(view.textContent).toContain("Selected newer snapshot");
    expect(view.textContent).not.toContain("Stale older snapshot");
  });

  it("cancels a tile refresh, withholds values and ignores a late success from transport", async () => {
    const module = stubApi(); const api = new DashboardApi(module.backend); const saved = { ...resource(), id: "d1", kind: "dashboard" as const };
    const tile = { id: "t1", questionId: "q1", size: "medium" as const };
    module.backend.http.getJson = vi.fn(async () => resource()) as typeof module.backend.http.getJson;
    let complete!: (value: QueryResult) => void; let signal!: AbortSignal;
    module.backend.http.postJson = vi.fn((_url: string, _body: unknown, init?: unknown) => { signal = (init as { signal: AbortSignal }).signal; return new Promise<QueryResult>(resolve => { complete = resolve; }); }) as typeof module.backend.http.postJson;
    const view = mount(<QuestionTile api={api} dashboard={saved} tile={tile} refresh={0} trackLoading={() => () => {}} draftLayout={false} navigate={vi.fn()} />);
    await waitUntil(() => typeof complete === "function"); click(view, "Cancel refresh");
    expect(signal.aborted).toBe(true); expect(view.textContent).toContain("Refresh cancelled"); expect(view.querySelector(".named-result")).toBeNull();
    complete(result("PRIVATE-LATE-RESULT")); await new Promise(resolve => setTimeout(resolve, 0));
    expect(view.textContent).not.toContain("PRIVATE-LATE-RESULT");
  });
});

describe("bounded actor-scoped native request admission", () => {
  it("refreshes four real tile transports without exceeding the native two-read allowance", async () => {
    const module = stubApi(); const api = new DashboardApi(module.backend, "tenant:tile-viewer");
    const saved = { ...resource(), id: "d1", kind: "dashboard" as const };
    module.backend.http.getJson = vi.fn(async () => resource()) as typeof module.backend.http.getJson;
    let active = 0; let maximum = 0; const releases: (() => void)[] = [];
    const post = vi.fn((_url: string) => { active++; maximum = Math.max(maximum, active); return new Promise<QueryResult>(resolve => { releases.push(() => { active--; resolve(result("CURRENT-VIEWER")); }); }); });
    module.backend.http.postJson = post as typeof module.backend.http.postJson;
    const view = mount(<>{[1, 2, 3, 4].map(index => <QuestionTile key={index} api={api} dashboard={saved} tile={{ id: `t${index}`, questionId: "q1", size: "medium" }} refresh={0} trackLoading={() => () => {}} draftLayout={false} navigate={vi.fn()} />)}</>);
    await waitUntil(() => post.mock.calls.length >= 2); expect(post).toHaveBeenCalledTimes(2);
    releases.shift()!(); await waitUntil(() => post.mock.calls.length === 3);
    releases.shift()!(); await waitUntil(() => post.mock.calls.length === 4);
    while (releases.length) releases.shift()!();
    await waitUntil(() => view.querySelectorAll(".named-result").length === 4);
    expect(maximum).toBe(2); expect(post.mock.calls.every(call => /\/dashboards\/d1\/tiles\/t[1-4]\/execute$/.test(call[0]))).toBe(true);
  });

  it("limits actual deferred requests across API instances and removes a cancelled queued request", async () => {
    const module = stubApi(); const first = new DashboardApi(module.backend, "tenant:user"); const second = new DashboardApi(module.backend, "tenant:user");
    let active = 0; let maximum = 0; const releases: (() => void)[] = [];
    const get = vi.fn((_url: string) => { active++; maximum = Math.max(maximum, active); return new Promise<DashboardResource>(resolve => { releases.push(() => { active--; resolve(resource()); }); }); });
    module.backend.http.getJson = get as typeof module.backend.http.getJson;
    const cancelled = new AbortController();
    const requests = [first.get("question", "one"), second.get("question", "two"), first.get("question", "cancelled", cancelled.signal).catch(cause => cause), second.get("question", "four")];
    await waitUntil(() => get.mock.calls.length >= 2); expect(get).toHaveBeenCalledTimes(2);
    cancelled.abort(); releases.shift()!(); await waitUntil(() => get.mock.calls.length === 3);
    expect(get.mock.calls.map(call => call[0])).not.toContainEqual(expect.stringContaining("/cancelled"));
    while (releases.length) releases.shift()!(); await Promise.all(requests);
    expect(maximum).toBe(2); expect(get.mock.calls.every(call => call[0].includes("/_elsa/studio/questions/"))).toBe(true);
  });
});
