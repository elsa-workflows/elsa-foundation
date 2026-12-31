import React, { Activity } from "react";
import { flushSync } from "react-dom";
import { createRoot } from "react-dom/client";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { afterEach, describe, expect, it, vi } from "vitest";
import { StudioWorkspaceTabProvider, requestStudioNavigation, reviewStudioNavigation, settleStudioNavigationReview, type ElsaStudioModuleApi, type StudioEndpointContext, type StudioWorkspaceTabHandle } from "@elsa-workflows/studio-sdk";
import { SecretEditorPage } from "../SecretEditorPage";
import { encryptedStore } from "./storeDescriptors.json";

const auth = vi.hoisted(() => ({ permissions: undefined as string[] | undefined }));
vi.mock("@elsa-workflows/studio-sdk", async original => {
  const sdk = await original<typeof import("@elsa-workflows/studio-sdk")>();
  return { ...sdk, useMay: () => (permission: string) => sdk.sessionMay(auth.permissions && { ...sdk.anonymousAuthSession, status: "authenticated", permissions: auth.permissions }, permission) };
});

const disposers = new Set<() => void>();
afterEach(() => { auth.permissions = undefined; for (const dispose of disposers) dispose(); window.history.replaceState(null, "", "/"); });
const descriptors = {
  types: [{ name: "text", displayName: "Text", supportedStoreNames: ["encrypted"] }],
  stores: [encryptedStore], scopes: []
};
function deferred<T>() { let resolve!: (value: T) => void; let reject!: (error: unknown) => void; const promise = new Promise<T>((yes, no) => { resolve = yes; reject = no; }); return { promise, resolve, reject }; }
function endpoint(post = vi.fn(async () => ({ name: "DbConnectionString" }))) {
  return { baseUrl: "https://fixture.example", http: { getJson: vi.fn(async () => descriptors), postJson: post } } as unknown as StudioEndpointContext;
}
function change(input: HTMLInputElement, value: string) {
  flushSync(() => { Object.getOwnPropertyDescriptor(HTMLInputElement.prototype, "value")!.set!.call(input, value); input.dispatchEvent(new Event("input", { bubbles: true })); });
}
function control(host: HTMLElement, field: string) { return host.querySelector<HTMLInputElement>(`[data-secret-field="${field}"]`)!; }
function button(host: HTMLElement, text: string) { return [...host.querySelectorAll<HTMLButtonElement>("button")].find(item => item.textContent?.trim() === text)!; }
function click(host: HTMLElement, text: string) { flushSync(() => button(host, text).click()); }
function blocked() { return !requestStudioNavigation("/security/secrets/new", "/"); }
function renderEditor(options: { context?: StudioEndpointContext; confirm?: ReturnType<typeof vi.fn>; name?: string } = {}) {
  window.history.replaceState(null, "", "/security/secrets/new?search=accepted&scope=Team&backend=original");
  const host = document.createElement("div"); document.body.append(host); const root = createRoot(host);
  const navigate = vi.fn(); const confirm = options.confirm ?? vi.fn(async () => true);
  let context = options.context ?? endpoint(); let active = true;
  let held = 0; const holdWork = () => { held++; return () => { held--; }; }; const setTitle = vi.fn();
  const notifications = { notify: vi.fn() };
  const client = new QueryClient();
  const draw = () => {
    const tab: StudioWorkspaceTabHandle = { id: "secret-editor", active, location: "/security/secrets/new?search=accepted&scope=Team&backend=original", isActive: () => active, holdWork, setTitle };
    const api = { backend: context, backendSession: context, dialogs: { confirm }, notifications } as unknown as ElsaStudioModuleApi;
    flushSync(() => root.render(<QueryClientProvider client={client}><StudioWorkspaceTabProvider value={tab}><Activity mode={active ? "visible" : "hidden"}><SecretEditorPage api={api} name={options.name} navigate={path => settleStudioNavigationReview(reviewStudioNavigation("/security/secrets/new", path), allowed => { if (allowed) navigate(path); })} /></Activity></StudioWorkspaceTabProvider></QueryClientProvider>));
  };
  draw();
  const unmount = () => { flushSync(() => root.unmount()); host.remove(); disposers.delete(unmount); }; disposers.add(unmount);
  return { host: document.body, navigate, confirm, holdsWork: () => held > 0, notifications, unmount,
    switchEndpoint(next: StudioEndpointContext) { context = next; draw(); },
    setActive(next: boolean) { active = next; draw(); }
  };
}
async function ready(host: HTMLElement) { await vi.waitFor(() => expect(control(host, "name")).not.toBeNull()); }
function fill(host: HTMLElement) { change(control(host, "name"), "DbConnectionString"); change(host.querySelector<HTMLInputElement>('input[data-secret-field="value"]')!, "private-test-material"); }
function submit(host: HTMLElement) { flushSync(() => host.querySelector("form")!.dispatchEvent(new Event("submit", { bubbles: true, cancelable: true }))); }

describe("standalone secret editor lifetime and navigation", () => {
  it.each([
    { may: "read", permissions: ["secrets:read"], save: false, rotate: false },
    { may: "rotate", permissions: ["secrets:read", "secrets:update-value"], save: false, rotate: true },
    { may: "do everything", permissions: ["secrets:*"], save: true, rotate: true }
  ])("offers a user who may $may only what the permissions allow", async ({ permissions, save, rotate }) => {
    auth.permissions = permissions;
    const saved = { id: "db", name: "Db", displayName: "Database", description: "", typeName: "text", storeName: "encrypted", status: "active", tags: [] };
    const context = endpoint();
    vi.mocked(context.http.getJson).mockImplementation(async (url: string) => url.includes("descriptors") ? descriptors : saved as never);
    const { host } = renderEditor({ context, name: "Db" });
    await vi.waitFor(() => expect(host.querySelector("textarea")).not.toBeNull());
    expect(host.querySelector("textarea")!.readOnly).toBe(!save);
    expect(Boolean(button(host, "Save"))).toBe(save);
    expect(host.textContent).toContain("The existing value stays hidden.");
    expect(host.textContent!.includes("Rotate the secret to replace it.")).toBe(rotate);
  });
  it("confirms one accepted create without carrying a replayable confirmation in the return URL", async () => {
    const { host, navigate, notifications } = renderEditor(); await ready(host); fill(host); submit(host);
    await vi.waitFor(() => expect(navigate).toHaveBeenCalledOnce());
    expect(notifications.notify).toHaveBeenCalledOnce();
    expect(notifications.notify).toHaveBeenCalledWith({ level: "success", title: "Secret created." });
    expect(new URL(navigate.mock.calls[0][0], window.location.origin).searchParams.has("notice")).toBe(false);
  });
  it("does not confirm a write that settles after the editor has unmounted", async () => {
    const request = deferred<unknown>();
    const { host, navigate, notifications, unmount } = renderEditor({ context: endpoint(vi.fn(() => request.promise)) });
    await ready(host); fill(host); submit(host); unmount(); request.resolve({ name: "DbConnectionString" });
    await request.promise; await new Promise(resolve => setTimeout(resolve, 0));
    expect(navigate).not.toHaveBeenCalled(); expect(notifications.notify).not.toHaveBeenCalled();
  });
  it("keeps a dirty draft on rejected discard and returns with browse/backend context when confirmed", async () => {
    const confirm = vi.fn().mockResolvedValueOnce(false).mockResolvedValueOnce(true);
    const { host, navigate } = renderEditor({ confirm }); await ready(host); fill(host);
    expect(blocked()).toBe(true);
    click(host, "Cancel"); await vi.waitFor(() => expect(confirm).toHaveBeenCalledTimes(1));
    expect(navigate).not.toHaveBeenCalled(); expect(control(host, "name").value).toBe("DbConnectionString");
    flushSync(() => host.querySelector<HTMLButtonElement>('[aria-label="Close dialog"]')!.click()); await vi.waitFor(() => expect(navigate).toHaveBeenCalledTimes(1));
    const route = new URL(navigate.mock.calls[0][0], window.location.origin);
    expect(route.pathname).toBe("/security/secrets");
    expect(Object.fromEntries(route.searchParams)).toEqual({ search: "accepted", scope: "Team", focusCreate: "1", backend: "original" });
  });

  it("blocks dismissal and duplicate submission during a write, then preserves the failed draft for retry", async () => {
    const request = deferred<unknown>(); const post = vi.fn(() => request.promise);
    const { host, navigate, confirm } = renderEditor({ context: endpoint(post) }); await ready(host); fill(host); submit(host); submit(host);
    expect(post).toHaveBeenCalledTimes(1); expect(blocked()).toBe(true);
    await vi.waitFor(() => expect(host.querySelector<HTMLButtonElement>('[aria-label="Close dialog"]')!.disabled).toBe(true));
    flushSync(() => host.querySelector<HTMLButtonElement>('[aria-label="Close dialog"]')!.click());
    expect(button(host, "Cancel").disabled).toBe(true);
    expect(confirm).not.toHaveBeenCalled(); expect(navigate).not.toHaveBeenCalled();
    request.reject(new Error("Write unavailable."));
    await vi.waitFor(() => expect(host.querySelector("[role=alert]")?.textContent).toBe("Write unavailable."));
    expect(document.activeElement).toBe(host.querySelector("[role=alert]"));
    expect(control(host, "name").value).toBe("DbConnectionString");
    expect(host.querySelector<HTMLInputElement>('input[data-secret-field="value"]')?.type).toBe("password");
    expect(blocked()).toBe(true); expect(button(host, "Cancel").disabled).toBe(false);
  });

  it("does not navigate a replacement backend when an old write completes", async () => {
    const request = deferred<unknown>(); const post = vi.fn(() => request.promise);
    const { host, navigate, switchEndpoint, notifications } = renderEditor({ context: endpoint(post) }); await ready(host); fill(host); submit(host);
    const replacement = endpoint(); switchEndpoint(replacement); await ready(host);
    expect(control(host, "name").value).toBe("");
    expect(host.querySelector<HTMLInputElement>('input[data-secret-field="value"]')?.value).toBe("");
    fill(host); expect(blocked()).toBe(true);
    request.resolve({ name: "DbConnectionString" }); await request.promise; await new Promise(resolve => setTimeout(resolve, 0));
    expect(navigate).not.toHaveBeenCalled(); expect(replacement.http.postJson).not.toHaveBeenCalled(); expect(notifications.notify).not.toHaveBeenCalled();
    expect(control(host, "name").value).toBe("DbConnectionString"); expect(blocked()).toBe(true);
  });

  it("suppresses stale descriptor responses and keeps denied editors unavailable", async () => {
    const request = deferred<unknown>(); const old = endpoint(); old.http.getJson = vi.fn(() => request.promise) as typeof old.http.getJson;
    const { host, switchEndpoint } = renderEditor({ context: old });
    const denied = endpoint(); denied.http.getJson = vi.fn().mockRejectedValue(Object.assign(new Error("private authorization detail"), { status: 403 }));
    switchEndpoint(denied);
    await vi.waitFor(() => expect(host.textContent).toContain("You do not have permission"));
    request.resolve(descriptors); await request.promise; await new Promise(resolve => setTimeout(resolve, 0));
    expect(host.querySelector("form")).toBeNull(); expect(host.textContent).not.toContain("private authorization detail");
  });

  it("holds a successful background write until its workspace returns and keeps the original backend qualifier", async () => {
    const request = deferred<unknown>(); const post = vi.fn(() => request.promise);
    const { host, navigate, setActive, holdsWork, notifications } = renderEditor({ context: endpoint(post) }); await ready(host); fill(host); submit(host);
    setActive(false); window.history.replaceState(null, "", "/agents?backend=another");
    request.resolve({ name: "DbConnectionString" });
    await request.promise; await new Promise(resolve => setTimeout(resolve, 0));
    expect(holdsWork()).toBe(true);
    expect(navigate).not.toHaveBeenCalled(); expect(window.location.pathname).toBe("/agents");
    window.history.replaceState(null, "", "/security/secrets/new?search=accepted&scope=Team&backend=original");
    setActive(true); await vi.waitFor(() => expect(navigate).toHaveBeenCalledTimes(1));
    const route = new URL(navigate.mock.calls[0][0], window.location.origin);
    expect(route.searchParams.get("backend")).toBe("original"); expect(route.searchParams.get("focusSecret")).toBe("DbConnectionString");
    expect(route.searchParams.get("search")).toBe("accepted");
    expect(holdsWork()).toBe(false); expect(blocked()).toBe(false); expect(post).toHaveBeenCalledTimes(1); expect(notifications.notify).not.toHaveBeenCalled();
  });

  it("holds its tab until a save of an existing secret ends in the background", async () => {
    const secret = { id: "1", name: "DbConnectionString", displayName: "Database", typeName: "text", storeName: "encrypted", status: "Active", tags: [], createdAt: "2026-01-01T00:00:00Z" };
    const request = deferred<unknown>();
    const context = { baseUrl: "https://fixture.example", http: { getJson: vi.fn(async (url: string) => url.includes("descriptors") ? descriptors : secret), putJson: () => request.promise } } as unknown as StudioEndpointContext;
    const { host, setActive, holdsWork } = renderEditor({ context, name: secret.name });
    const input = await vi.waitFor(() => { const field = host.querySelector<HTMLInputElement>(".studio-detail-page form input"); expect(field).not.toBeNull(); return field!; });
    change(input, "Orders database"); submit(host); setActive(false);
    expect(holdsWork()).toBe(true);
    request.resolve({ ...secret, displayName: "Orders database" });
    await vi.waitFor(() => expect(holdsWork()).toBe(false));
  });

  it("opens a secret without edits when its saved text has spaces around it", async () => {
    const secret = { id: "1", name: "DbConnectionString", displayName: "Database", description: "Orders ", typeName: "text", storeName: "encrypted", status: "Active", tags: [], createdAt: "2026-01-01T00:00:00Z" };
    const context = { baseUrl: "https://fixture.example", http: { getJson: vi.fn(async (url: string) => url.includes("descriptors") ? descriptors : secret) } } as unknown as StudioEndpointContext;
    const { host } = renderEditor({ context, name: secret.name });
    await vi.waitFor(() => expect(host.querySelector("textarea")?.value).toBe("Orders "));
    expect(blocked()).toBe(false);
  });

  it("shows a new value after a refresh in a field that was changed and changed back", async () => {
    let secret = { id: "1", name: "DbConnectionString", displayName: "Database", description: "", typeName: "text", storeName: "encrypted", status: "Active", tags: [], createdAt: "2026-01-01T00:00:00Z" };
    const context = { baseUrl: "https://fixture.example", http: { getJson: vi.fn(async (url: string) => url.includes("descriptors") ? descriptors : secret) } } as unknown as StudioEndpointContext;
    const { host } = renderEditor({ context, name: secret.name });
    const displayName = () => host.querySelector<HTMLInputElement>("form input")!;
    await vi.waitFor(() => expect(displayName()?.value).toBe("Database"));
    change(displayName(), "Archive");
    change(displayName(), "Database");
    secret = { ...secret, displayName: "Orders" };
    flushSync(() => host.querySelector<HTMLButtonElement>("button[aria-label='Refresh secret']")!.click());
    await vi.waitFor(() => expect(displayName().value).toBe("Orders"));
  });

  it("does not navigate after an outstanding discard confirmation outlives the page", async () => {
    const answer = deferred<boolean>(); const confirm = vi.fn(() => answer.promise);
    const { host, navigate, unmount } = renderEditor({ confirm }); await ready(host); fill(host); click(host, "Cancel");
    expect(confirm).toHaveBeenCalledTimes(1); unmount(); answer.resolve(true); await answer.promise;
    await new Promise(resolve => setTimeout(resolve, 0)); expect(navigate).not.toHaveBeenCalled();
  });
});
