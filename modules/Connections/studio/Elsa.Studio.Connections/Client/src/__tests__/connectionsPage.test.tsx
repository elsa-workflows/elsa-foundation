import React from "react";
import { flushSync } from "react-dom";
import { createRoot } from "react-dom/client";
import { afterEach, describe, expect, it, vi } from "vitest";
import { requestStudioNavigation, StudioWorkspaceTabProvider, type StudioDialogApi, type StudioEndpointContext } from "@elsa-workflows/studio-sdk";
import { ConnectionsPage } from "../ConnectionsPage";
import type { ConnectionDescriptorsResponse, ConnectionMetadata } from "../connectionTypes";

const auth = vi.hoisted(() => ({ permissions: undefined as string[] | undefined }));
vi.mock("@elsa-workflows/studio-sdk", async original => {
  const sdk = await original<typeof import("@elsa-workflows/studio-sdk")>();
  return { ...sdk, useMay: () => (permission: string) => sdk.sessionMay(auth.permissions && { ...sdk.anonymousAuthSession, status: "authenticated", permissions: auth.permissions }, permission) };
});

const notifications = { notify: vi.fn((_input: { level: string; title: string; message?: string }) => ({ id: "test", update() {}, dismiss() {} })), track: <T,>(work: Promise<T>) => work };
const cleanups: Array<() => void> = [];

afterEach(() => {
  window.history.replaceState(null, "", "/");
  auth.permissions = undefined;
  notifications.notify.mockClear();
  cleanups.splice(0).forEach(cleanup => cleanup());
});

describe("Connections page", () => {
  it.each([
    { permissions: ["*:read"], create: false, actions: ["Close"] },
    { permissions: ["*:read", "connections:test"], create: false, actions: ["Close", "Test"] },
    { permissions: ["connections:*"], create: true, actions: ["Revoke", "Delete", "Edit", "Close", "Test"] }
  ])("offers what $permissions allow", async ({ permissions, create, actions }) => {
    auth.permissions = permissions;
    const { host } = renderPage(endpointContext().context);
    await waitFor(() => connectionRow(host) !== null);
    expect(findButton(host, "New connection") !== null).toBe(create);
    click(connectionRow(host)!);
    expect([...host.querySelectorAll("[role=dialog] footer button")].map(item => item.textContent).sort()).toEqual([...actions].sort());
  });

  it("keeps details closed until requested and restores focus after Escape", async () => {
    const { context } = endpointContext();
    const { host } = renderPage(context);

    await waitFor(() => connectionRow(host) !== null);
    const opener = connectionRow(host)!;
    expect(host.querySelector('[role="dialog"]')).toBeNull();

    opener.focus();
    click(opener);
    const dialog = host.querySelector<HTMLElement>('[role="dialog"]');
    expect(dialog).not.toBeNull();
    const titleId = dialog!.getAttribute("aria-labelledby");
    expect(titleId).toBeTruthy();
    expect(dialog!.querySelector("h2")?.id).toBe(titleId);
    expect(dialog!.querySelector("h2")?.textContent).toBe(connection.displayName);

    flushSync(() => document.activeElement?.dispatchEvent(new KeyboardEvent("keydown", { key: "Escape", bubbles: true })));

    expect(host.querySelector('[role="dialog"]')).toBeNull();
    await vi.waitFor(() => expect(document.activeElement).toBe(opener));
  });

  it("distinguishes an empty collection from an empty search and clears the search", async () => {
    const { context } = endpointContext({
      getJson: vi.fn(async (url: string) => url.startsWith("/connections?") ? { items: [] } : descriptors)
    });
    const { host } = renderPage(context);

    await waitFor(() => host.textContent?.includes("No connections yet") === true);
    changeSearch(host, "missing-service");

    await waitFor(() => host.textContent?.includes("No connections match your search") === true);
    expect(host.textContent).toContain("Try a different name.");
    click(button(host, "Clear search"));
    await waitFor(() => host.textContent?.includes("No connections yet") === true);
    expect(host.textContent).not.toContain("No connections match your search");
  });

  it("starts with the search in its address, and loads the whole list when the menu opens it again", async () => {
    window.history.replaceState(null, "", "/connections?search=customer");
    const queries: (string | null)[] = [];
    const { context } = endpointContext({
      getJson: vi.fn(async (url: string) => {
        if (!url.startsWith("/connections?")) return descriptors;
        queries.push(new URL(url, "https://server.example").searchParams.get("search"));
        return { items: [connection] };
      })
    });
    const { host } = renderPage(context);
    await waitFor(() => connectionRow(host) !== null);
    window.history.pushState(null, "", "/connections");
    window.dispatchEvent(new PopStateEvent("popstate"));
    await waitFor(() => queries.length === 2);
    expect(queries).toEqual(["customer", null]);
  });

  it("keeps the accepted search after creating a connection outside its results", async () => {
    const listQueries: string[] = [];
    const created = { ...connection, name: "billing-api", displayName: "Billing API" };
    const { context } = endpointContext({
      getJson: vi.fn(async (url: string) => {
        if (url.startsWith("/connections?")) {
          const query = new URL(url, "https://server.example").searchParams.get("search") ?? "";
          listQueries.push(query);
          return { items: query === "customer" ? [connection] : [] };
        }
        return descriptors;
      }),
      postJson: vi.fn(async () => created)
    });
    const { host } = renderPage(context);

    await waitFor(() => listQueries.length === 1);
    await waitFor(() => !button(host, "New connection").disabled);
    changeSearch(host, "customer");
    await waitFor(() => listQueries.length === 2);
    expect(listQueries).toEqual(["", "customer"]);
    await waitFor(() => connectionRow(host) !== null);
    changeSearch(host, "draft-only");
    await createConnection(host, created.name);

    await waitFor(() => notifications.notify.mock.calls.length === 1);
    expect(notifications.notify).toHaveBeenCalledWith({ level: "success", title: "Connection 'billing-api' created." });
    expect(host.querySelector(".studio-alert-dismissible")).toBeNull();
    expect(listQueries).toEqual(["", "customer", "draft-only", "draft-only"]);
    expect(host.querySelector<HTMLInputElement>('input[aria-label="Search connections"]')?.value).toBe("draft-only");
    expect(host.querySelector('[role="dialog"]')).toBeNull();
  });

  it("lists a connection whose creation finishes while its workspace tab is in the background", async () => {
    const pending = deferred<ConnectionMetadata>(); let accepted = false;
    const created = { ...connection, name: "late-api", displayName: "Late API" };
    const { context } = endpointContext({
      getJson: vi.fn(async (url: string) => url.startsWith("/connections?") ? { items: accepted ? [created] : [] } : descriptors),
      postJson: vi.fn(async () => { const result = await pending.promise; accepted = true; return result; })
    });
    const { host, setVisible } = renderPage(context);
    await waitFor(() => host.textContent?.includes("No connections yet") === true);
    await createConnection(host, created.name);
    setVisible(false);
    pending.resolve(created);
    await new Promise(resolve => setTimeout(resolve, 0));
    setVisible(true);
    await waitFor(() => host.textContent?.includes(created.displayName!) === true);
    expect(host.querySelector('[role="dialog"]')).toBeNull();
  });

  it("keeps an unsaved new connection when its workspace tab goes to the background and returns", async () => {
    const { context } = endpointContext();
    const { host, setVisible } = renderPage(context);
    await waitFor(() => connectionRow(host) !== null);
    click(button(host, "New connection"));
    const name = host.querySelector<HTMLInputElement>(".connections-create-shell input[autocomplete='off']")!;
    expect(requestStudioNavigation("/connections", "/", "close")).toBe(true);
    changeInput(name, "billing-api");
    expect(requestStudioNavigation("/connections", "/", "close")).toBe(false);

    setVisible(false); setVisible(true);
    await new Promise(resolve => setTimeout(resolve, 0));
    expect(name.isConnected).toBe(true);
    expect(name.value).toBe("billing-api");
  });

  it("refreshes the list, with its search, when its workspace tab returns", async () => {
    const queries: string[] = [];
    const { context } = endpointContext({
      getJson: vi.fn(async (url: string) => {
        if (!url.startsWith("/connections?")) return descriptors;
        queries.push(new URL(url, "https://server.example").searchParams.get("search") ?? "");
        return { items: [connection] };
      })
    });
    const { host, setVisible } = renderPage(context);
    await waitFor(() => connectionRow(host) !== null);
    changeSearch(host, "customer");
    await waitFor(() => queries.length === 2);

    setVisible(false); setVisible(true);
    await waitFor(() => queries.length === 3);
    expect(queries).toEqual(["", "customer", "customer"]);
  });

  it("returns to the refreshed collection without opening details when the created connection is present", async () => {
    const created = { ...connection, name: "customer-api" };
    let listCalls = 0;
    const { context } = endpointContext({
      getJson: vi.fn(async (url: string) => {
        if (url.startsWith("/connections?")) return { items: ++listCalls === 1 ? [] : [created] };
        return descriptors;
      }),
      postJson: vi.fn(async () => created)
    });
    const { host } = renderPage(context);

    await waitFor(() => listCalls === 1 && findButton(host, "New connection")?.disabled === false);
    await createConnection(host, created.name);

    await waitFor(() => connectionRow(host) !== null);
    expect(host.querySelector('[role="dialog"]')).toBeNull();
    expect(notifications.notify).toHaveBeenCalledWith({ level: "success", title: "Connection 'customer-api' created." });
    expect(host.querySelector(".studio-alert-dismissible")).toBeNull();
  });

  it.each(["leave", "switch backend"])("does not announce a delayed create after %s", async action => {
    const pending = deferred<ConnectionMetadata>();
    const { context, http } = endpointContext({ postJson: () => pending.promise });
    const view = renderPage(context);
    await waitFor(() => connectionRow(view.host) !== null);
    await createConnection(view.host, "delayed-api");
    expect(http.postJson).toHaveBeenCalledTimes(1);
    if (action === "leave") view.leave();
    else view.changeContext(endpointContext().context);

    pending.resolve({ ...connection, name: "delayed-api" });
    // Observe after the HTTP promise and its create callback have had a turn to settle.
    await new Promise<void>(resolve => setTimeout(resolve, 0));
    expect(notifications.notify).not.toHaveBeenCalled();
  });

  it("shows a list error and retries the current search", async () => {
    const listQueries: string[] = [];
    let listCalls = 0;
    const { context } = endpointContext({
      getJson: vi.fn(async (url: string) => {
        if (url.startsWith("/connections?")) {
          listQueries.push(new URL(url, "https://server.example").searchParams.get("search") ?? "");
          listCalls++;
          if (listCalls === 2) throw new Error("temporary network failure");
          return { items: [connection] };
        }
        return descriptors;
      })
    });
    const { host } = renderPage(context);

    await waitFor(() => connectionRow(host) !== null);
    changeSearch(host, "customer");
    await waitFor(() => host.textContent?.includes("Connections could not be loaded") === true);
    expect(host.querySelector('[role="alert"]')?.textContent).toContain("Connections could not be loaded");
    expect(connectionRow(host)).not.toBeNull();

    click(button(host, "Try again"));
    await waitFor(() => host.querySelector('[role="alert"]') === null);
    expect(listQueries).toEqual(["", "customer", "customer"]);
  });

  it("locks test, revoke, and delete while a connection test is pending", async () => {
    const result = deferred<{ succeeded: boolean; message: string }>();
    const postJson = vi.fn(async () => result.promise);
    const dialogs = createDialogs();
    const { context } = endpointContext({ postJson });
    const { host } = renderPage(context, dialogs);

    await waitFor(() => connectionRow(host) !== null);
    click(connectionRow(host)!);
    click(button(host, "Test"));
    await waitFor(() => findButton(host, "Testing…") !== null);

    expect(button(host, "Testing…").disabled).toBe(true);
    expect(button(host, "Revoke").disabled).toBe(true);
    expect(button(host, "Delete").disabled).toBe(true);
    click(button(host, "Testing…"));
    expect(postJson).toHaveBeenCalledTimes(1);
    expect(dialogs.confirm).not.toHaveBeenCalled();

    result.resolve({ succeeded: true, message: "Connection is available." });
    await waitFor(() => findButton(host, "Test") !== null);
    expect(notifications.notify).toHaveBeenCalledWith({ level: "success", title: "Connection test succeeded.", message: "Connection is available." });
    expect(notifications.notify).toHaveBeenCalledTimes(1);
    expect(host.querySelector(".studio-alert-dismissible")).toBeNull();
  });

  it("announces an unsuccessful connection test as an error", async () => {
    const postJson = vi.fn(async () => ({ succeeded: false, message: "Authorization has expired." }));
    const { context } = endpointContext({ postJson });
    const { host } = renderPage(context);

    await waitFor(() => connectionRow(host) !== null);
    click(connectionRow(host)!);
    click(button(host, "Test"));
    await waitFor(() => host.querySelector('.studio-alert-dismissible [role="alert"]') !== null);

    expect(host.querySelector('.studio-alert-dismissible [role="alert"]')?.textContent).toContain("Authorization has expired.");
    expect(host.querySelector('.studio-alert-dismissible [role="status"]')).toBeNull();
    expect(notifications.notify).not.toHaveBeenCalled();

    flushSync(() => document.activeElement?.dispatchEvent(new KeyboardEvent("keydown", { key: "Escape", bubbles: true })));
    expect(host.textContent).toContain("Authorization has expired.");
    changeSearch(host, "billing");
    expect(host.textContent).not.toContain("Authorization has expired.");
  });

  it.each(["Revoke", "Delete"] as const)("shows the result of %s when the refresh after it fails", async action => {
    let accepted = false;
    const accept = async () => { accepted = true; };
    const { context } = endpointContext({
      postJson: accept,
      deleteJson: accept,
      getJson: async url => {
        if (accepted) throw new Error("temporary network failure");
        return url.startsWith("/connections?") ? { items: [connection] } : descriptors;
      }
    });
    const { host } = renderPage(context, createDialogs({ confirm: async () => true }));

    await waitFor(() => connectionRow(host) !== null);
    connectionRow(host)!.focus();
    click(connectionRow(host)!);
    click(button(host, action));
    await waitFor(() => host.textContent?.includes("Connections could not be loaded") === true);

    expect(host.textContent).not.toContain("Ready");
    if (action === "Revoke") expect(host.querySelector('[role="dialog"]')?.textContent).toContain("Revoked");
    else {
      expect(connectionRow(host)).toBeNull();
      await waitFor(() => document.activeElement === host.querySelector('[role="group"][tabindex="-1"]'));
    }
  });

  it.each(["Revoke", "Delete"] as const)("does not %s a connection when confirmation is cancelled", async action => {
    const confirm = vi.fn(async () => false);
    const dialogs = createDialogs({ confirm });
    const { context, http } = endpointContext();
    const { host } = renderPage(context, dialogs);

    await waitFor(() => connectionRow(host) !== null);
    click(connectionRow(host)!);
    click(button(host, action));
    await waitFor(() => confirm.mock.calls.length === 1);
    await waitFor(() => findButton(host, action)?.disabled === false);

    expect(confirm).toHaveBeenCalledWith({ title: `${action} connection`, confirmLabel: action, message: `${action} ${connection.name}?`, tone: "danger" });
    expect(http.postJson).not.toHaveBeenCalled();
    expect(http.deleteJson).not.toHaveBeenCalled();
    expect(notifications.notify).not.toHaveBeenCalled();
    expect(host.querySelector('[role="dialog"]')).not.toBeNull();
    expect(host.textContent).not.toContain("revoked");
    expect(host.textContent).not.toContain("deleted");
  });
});

const connection: ConnectionMetadata = {
  tenantId: "tenant-a",
  name: "customer-api",
  displayName: "Customer API",
  typeName: "http",
  authScheme: "bearer",
  settings: {},
  secretFieldNames: [],
  managedBy: "studio",
  owner: "tenant",
  status: "Ready",
  createdAt: "2026-10-18T00:00:00Z",
  lastTestedAt: "2026-10-18T00:00:00Z",
  tags: []
};

const descriptors: ConnectionDescriptorsResponse = {
  types: [{ name: "http", displayName: "HTTP", supportedSchemes: ["bearer"], settings: [] }],
  schemes: [{ name: "bearer", displayName: "Bearer", fields: [], hasInteractiveAuthorization: false }]
};

function endpointContext(options: {
  getJson?: (url: string) => Promise<unknown>;
  postJson?: (url: string, body?: unknown) => Promise<unknown>;
  deleteJson?: (url: string) => Promise<unknown>;
} = {}) {
  const http = {
    requestJson: vi.fn(),
    getJson: vi.fn(options.getJson ?? (async (url: string) => {
      if (url.startsWith("/connections?")) return { items: [connection] };
      if (url === "/connections/descriptors") return descriptors;
      throw new Error(`Unexpected GET: ${url}`);
    })),
    postJson: vi.fn(options.postJson ?? (async () => ({ succeeded: true, message: "Connection is available." }))),
    putJson: vi.fn(),
    deleteJson: vi.fn(options.deleteJson ?? (async () => undefined))
  };
  const context = { baseUrl: "https://server.example", http } as unknown as StudioEndpointContext;
  return { context, http };
}

function createDialogs(overrides: Partial<StudioDialogApi> = {}): StudioDialogApi {
  return {
    confirm: vi.fn(async () => true),
    prompt: vi.fn(),
    alert: vi.fn(),
    ...overrides
  } as unknown as StudioDialogApi;
}

function renderPage(context: StudioEndpointContext, dialogs = createDialogs()) {
  const host = document.createElement("div");
  document.body.appendChild(host);
  const root = createRoot(host);
  let visible = true;
  const render = (target: StudioEndpointContext, mode: "visible" | "hidden" = "visible") => {
    visible = mode === "visible"; const active = visible;
    const tab = { id: "connections", active, location: "/connections", isActive: () => visible, holdWork: () => () => {}, setTitle() {} };
    flushSync(() => root.render(<React.Activity mode={mode}><StudioWorkspaceTabProvider value={tab}><ConnectionsPage context={target} dialogs={dialogs} notifications={notifications} /></StudioWorkspaceTabProvider></React.Activity>));
  };
  render(context);
  cleanups.push(() => {
    flushSync(() => root.unmount());
    host.remove();
  });
  return {
    host: document.body,
    leave: () => flushSync(() => root.render(<p>Another page</p>)),
    changeContext: (next: StudioEndpointContext) => render(next),
    setVisible: (visible: boolean) => render(context, visible ? "visible" : "hidden")
  };
}

function connectionRow(host: HTMLElement) {
  return host.querySelector<HTMLTableRowElement>('tr[data-studio-row-interactive]');
}

function button(host: HTMLElement, text: string) {
  const result = findButton(host, text);
  if (!result) throw new Error(`Button not found: ${text}`);
  return result;
}

function findButton(host: HTMLElement, text: string) {
  return Array.from(host.querySelectorAll<HTMLButtonElement>("button")).find(item => item.textContent?.trim() === text) ?? null;
}

function click(element: HTMLElement) {
  flushSync(() => element.click());
}

function changeSearch(host: HTMLElement, value: string) {
  const input = host.querySelector<HTMLInputElement>('input[aria-label="Search connections"]');
  if (!input) throw new Error("Search connections input not found.");
  changeInput(input, value);
}

function changeInput(input: HTMLInputElement, value: string) {
  const setter = Object.getOwnPropertyDescriptor(HTMLInputElement.prototype, "value")?.set;
  setter?.call(input, value);
  flushSync(() => input.dispatchEvent(new Event("input", { bubbles: true })));
}

async function createConnection(host: HTMLElement, name: string) {
  click(button(host, "New connection"));
  await waitFor(() => host.querySelector<HTMLInputElement>(".connections-create-shell input[autocomplete='off']") !== null);
  const input = host.querySelector<HTMLInputElement>(".connections-create-shell input[autocomplete='off']");
  if (!input) throw new Error("New connection name input not found.");
  changeInput(input, name);
  click(button(host, "Create"));
}

async function waitFor(predicate: () => boolean) {
  for (let attempt = 0; attempt < 400; attempt++) {
    if (predicate()) return;
    await new Promise(resolve => setTimeout(resolve, 0));
  }
  throw new Error("Timed out waiting for UI state.");
}

function deferred<T>() {
  let resolve!: (value: T) => void;
  const promise = new Promise<T>(resolvePromise => {
    resolve = resolvePromise;
  });
  return { promise, resolve };
}
