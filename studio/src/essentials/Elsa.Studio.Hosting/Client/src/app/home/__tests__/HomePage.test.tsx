import React from "react";
import { flushSync } from "react-dom";
import { createRoot } from "react-dom/client";
import { afterEach, describe, expect, it, vi } from "vitest";
import { AnonymousAuthProvider } from "@elsa-workflows/studio-sdk";
import { registerBuiltInSettingEditors } from "@elsa-workflows/studio-ui";
import { HomePage } from "../HomePage";
import { homeLayoutLocalStoragePrefix } from "../homeLayout";
import { flush, seedHomeLayout, stubApi, waitUntil, widget } from "./testSupport";

describe("HomePage", () => {
  afterEach(() => {
    vi.restoreAllMocks();
    localStorage.clear();
  });

  it("offers the contributed actions in the header, in order, once no checklist is open", async () => {
    const api = stubApi();
    let done = false;
    api.homeActions.add({ id: "later", moduleId: "Acme", label: "New report", path: "/reports?new", order: 20 });
    api.homeActions.add({ id: "first", moduleId: "Acme", label: "New order", path: "/orders?new", order: 10 });
    api.homeActions.add({ id: "gated", moduleId: "Acme", label: "New thing", path: "/things?new", requiresFeature: "things" });
    api.dashboardWidgets.add(widget({ id: "checklist", title: "Checklist", load: async () => ({ done }), isComplete: snapshot => (snapshot as { done: boolean }).done }));
    seedHomeLayout(api, ["checklist"]);
    const navigate = vi.fn();
    const { container, root } = render(api, navigate);
    const actions = () => [...container.querySelectorAll<HTMLAnchorElement>(".studio-page-header a")];
    const refresh = () => container.querySelector<HTMLButtonElement>('button[aria-label="Refresh Home"]');
    await waitUntil(() => refresh()?.getAttribute("aria-busy") === "false");
    expect(actions()).toEqual([]);

    done = true;
    flushSync(() => refresh()!.click());
    await waitUntil(() => actions().length > 0);
    expect(actions().map(action => action.textContent?.trim())).toEqual(["New order", "New report"]);
    flushSync(() => actions()[0].click());
    expect(navigate).toHaveBeenCalledWith("/orders?new");
    flushSync(() => root.unmount());
  });

  it("names a frameless widget and offers the actions when a load fails", async () => {
    const api = stubApi();
    const load = async () => { throw new Error("Unavailable"); };
    api.homeActions.add({ id: "order", moduleId: "Orders", label: "New order", path: "/orders/new" });
    api.dashboardWidgets.add(widget({ id: "status", title: "Status", frameless: true, load }));
    api.dashboardWidgets.add(widget({ id: "checklist", title: "Checklist", load, isComplete: () => false }));
    seedHomeLayout(api, ["status", "checklist"]);
    const { container, root } = render(api);
    await waitUntil(() => container.querySelectorAll('[role="alert"]').length === 2 && container.querySelector(".studio-page-header a") !== null);
    expect(container.querySelector('[data-widget-id="status"] h3')?.textContent).toBe("Status");
    expect(container.querySelector(".studio-page-header a")?.textContent?.trim()).toBe("New order");
    flushSync(() => root.unmount());
  });

  it("leaves a frameless widget to its body until the user edits Home", async () => {
    const api = stubApi();
    api.dashboardWidgets.add(widget({ id: "status", title: "Status", frameless: true, component: () => <p>All quiet</p> }));
    seedHomeLayout(api, ["status"]);
    const { container, root } = render(api);
    await waitUntil(() => container.textContent?.includes("All quiet") === true);
    expect(container.querySelector("article h3")).toBeNull();
    expect(container.querySelector("article")?.getAttribute("aria-label")).toBe("Status");

    clickText(container, "Edit home");
    expect(container.querySelector("article h3")?.textContent).toContain("Status");
    expect(container.querySelector('button[aria-label="Hide Status"]')).not.toBeNull();
    flushSync(() => root.unmount());
  });

  it("links a widget to its page through the shell's navigation", async () => {
    const api = stubApi();
    api.dashboardWidgets.add(widget({ id: "orders", title: "Orders", link: { label: "All orders", path: "/orders" } }));
    seedHomeLayout(api, ["orders"]);
    const navigate = vi.fn();
    const { container, root } = render(api, navigate);
    await waitUntil(() => container.querySelector("article a") !== null);
    const link = container.querySelector<HTMLAnchorElement>("article a")!;
    expect(link.textContent).toBe("All orders");
    flushSync(() => link.click());
    expect(navigate).toHaveBeenCalledWith("/orders");
    flushSync(() => root.unmount());
  });

  it("auto-hides a completed checklist widget once and offers it again from Add widget", async () => {
    const api = stubApi();
    api.dashboardWidgets.add(widget({
      id: "acme.checklist",
      title: "Checklist",
      load: async () => ({ done: true }),
      isComplete: snapshot => (snapshot as { done?: boolean } | undefined)?.done === true,
      component: () => <span>Checklist body</span>
    }));
    seedHomeLayout(api, ["acme.checklist"]);
    const { container, root } = render(api);

    await waitUntil(() => container.querySelector('[data-widget-id="acme.checklist"]') === null && container.querySelector(".dashboard-empty") !== null);
    clickText(container, "Edit home");
    clickText(container, "Add widget");
    expect(document.body.textContent).toContain("Hidden: all steps done");
    flushSync(() => root.unmount());
  });

  it("moves, resizes, hides, and restores widgets in Edit home", async () => {
    const api = stubApi();
    api.dashboardWidgets.add(widget({ id: "first", title: "First", component: () => <span>First body</span> }));
    api.dashboardWidgets.add(widget({ id: "second", title: "Second", component: () => <span>Second body</span> }));
    seedHomeLayout(api, ["first", "second"]);
    const { container, root } = render(api);
    await waitUntil(() => container.querySelectorAll("article").length === 2);

    clickText(container, "Edit home");
    click(container, "Move Second earlier");
    expect([...container.querySelectorAll(".dashboard-grid article h3")].map(value => value.textContent?.replace("⠿", ""))).toEqual(["Second", "First"]);
    expect(container.querySelector("[aria-live='polite']")?.textContent).toBe("Second moved to position 1 of 2");
    expect(container.querySelector('button[aria-label="Move Second earlier"]')).toBe(document.activeElement);

    const size = container.querySelector('[data-widget-id="second"] select') as HTMLSelectElement;
    flushSync(() => { size.value = "medium"; size.dispatchEvent(new Event("change", { bubbles: true })); });
    expect(container.querySelector("article")?.getAttribute("data-size")).toBe("medium");

    click(container, "Hide Second");
    expect(container.textContent).not.toContain("Second body");
    const addWidget = [...container.querySelectorAll("button")].find(value => value.textContent?.includes("Add widget"));
    if (!addWidget) throw new Error("Missing Add widget");
    flushSync(() => addWidget.focus());
    flushSync(() => addWidget.click());
    await new Promise<void>(resolve => requestAnimationFrame(() => resolve()));
    const dialog = container.querySelector('[role="dialog"]');
    expect(dialog).not.toBeNull();
    expect(dialog?.contains(document.activeElement)).toBe(true);
    flushSync(() => document.activeElement?.dispatchEvent(new KeyboardEvent("keydown", { key: "Escape", bubbles: true })));
    expect(container.querySelector('[role="dialog"]')).toBeNull();
    await waitUntil(() => document.activeElement === addWidget);

    clickText(container, "Add widget");
    clickText(container, "Second");
    expect(container.textContent).toContain("Second body");
    flushSync(() => root.unmount());
  });

  it("reorders visible widgets past hidden entries", async () => {
    const api = stubApi();
    api.dashboardWidgets.add(widget({ id: "first", title: "First" }));
    api.dashboardWidgets.add(widget({ id: "second", title: "Second" }));
    api.dashboardWidgets.add(widget({ id: "third", title: "Third" }));
    seedHomeLayout(api, ["first", "second", "third"]);
    const { container, root } = render(api);
    await waitUntil(() => container.querySelectorAll("article").length === 3);

    clickText(container, "Edit home");
    click(container, "Hide Second");
    click(container, "Move First later");

    expect([...container.querySelectorAll("article h3")].map(value => value.textContent?.replace("⠿", ""))).toEqual(["Third", "First"]);
    expect(container.querySelector("[aria-live='polite']")?.textContent).toBe("First moved to position 2 of 2");
    flushSync(() => root.unmount());
  });

  it("shows that a refresh runs until the last widget has loaded", async () => {
    const api = stubApi();
    let release: (() => void) | undefined;
    const load = vi.fn(async () => ({}));
    api.dashboardWidgets.add(widget({ id: "quick", title: "Quick", load: async () => ({}) }));
    api.dashboardWidgets.add(widget({ id: "slow", title: "Slow", load }));
    seedHomeLayout(api, ["quick", "slow"]);
    const { container, root } = render(api);
    const refresh = () => container.querySelector<HTMLButtonElement>('button[aria-label="Refresh Home"]');
    await waitUntil(() => load.mock.calls.length === 1 && refresh()?.getAttribute("aria-busy") === "false");

    load.mockImplementation(() => new Promise(resolve => { release = () => resolve({}); }));
    flushSync(() => refresh()!.click());
    await waitUntil(() => container.querySelector('[data-widget-id="quick"]')!.getAttribute("aria-busy") === "false" && release !== undefined);
    expect(refresh()!.getAttribute("aria-busy")).toBe("true");
    release!();
    await waitUntil(() => refresh()!.getAttribute("aria-busy") === "false");
    flushSync(() => root.unmount());
  });

  it("isolates loader failure and retries only the failed widget", async () => {
    const api = stubApi();
    const load = vi.fn()
      .mockRejectedValueOnce(new Error("offline"))
      .mockResolvedValueOnce({ total: 12 });
    api.dashboardWidgets.add(widget({ load, component: ({ snapshot }) => <span>Total {(snapshot as { total?: number } | undefined)?.total}</span> }));
    seedHomeLayout(api, ["workflows.runs"]);
    const { container, root } = render(api);
    await waitUntil(() => container.textContent?.includes("offline") === true);

    clickText(container, "Retry");

    await waitUntil(() => container.textContent?.includes("Total 12") === true);
    expect(load).toHaveBeenCalledTimes(2);
    flushSync(() => root.unmount());
  });

  it("isolates a widget render failure and recovers through the host retry", async () => {
    const consoleError = vi.spyOn(console, "error").mockImplementation(() => undefined);
    const api = stubApi();
    let shouldThrow = true;
    api.dashboardWidgets.add(widget({
      id: "failing",
      title: "Failing widget",
      component: () => {
        if (shouldThrow) throw new Error("render failed");
        return <span>Recovered body</span>;
      }
    }));
    api.dashboardWidgets.add(widget({ id: "healthy", title: "Healthy widget", component: () => <span>Healthy body</span> }));
    seedHomeLayout(api, ["failing", "healthy"]);
    const { container, root } = render(api);

    await waitUntil(() => container.textContent?.includes("Failing widget could not be rendered.") === true);
    expect(container.textContent).toContain("Healthy body");

    shouldThrow = false;
    clickText(container, "Retry");

    await waitUntil(() => container.textContent?.includes("Recovered body") === true);
    expect(container.textContent).toContain("Healthy body");
    expect(consoleError).toHaveBeenCalled();
    flushSync(() => root.unmount());
  });

  it("does not load while hidden and resumes when Home becomes visible", async () => {
    const hidden = Object.getOwnPropertyDescriptor(document, "hidden");
    Object.defineProperty(document, "hidden", { configurable: true, value: true });
    const api = stubApi();
    const load = vi.fn(async () => ({}));
    api.dashboardWidgets.add(widget({ load }));
    seedHomeLayout(api, ["workflows.runs"]);
    const { root } = render(api);
    await flush();
    expect(load).not.toHaveBeenCalled();

    Object.defineProperty(document, "hidden", { configurable: true, value: false });
    document.dispatchEvent(new Event("visibilitychange"));
    await waitUntil(() => load.mock.calls.length === 1);
    flushSync(() => root.unmount());
    if (hidden) Object.defineProperty(document, "hidden", hidden);
  });

  it("aborts and removes a widget when a rebuilt registry no longer contributes it", async () => {
    const first = stubApi();
    let signal: AbortSignal | undefined;
    first.dashboardWidgets.add(widget({ load: ({ signal: next }) => { signal = next; return new Promise(() => undefined); } }));
    seedHomeLayout(first, ["workflows.runs"]);
    const view = render(first);
    await waitUntil(() => signal != null);

    const second = stubApi();
    flushSync(() => view.root.render(<AnonymousAuthProvider><HomePage api={second} navigate={vi.fn()} /></AnonymousAuthProvider>));

    await waitUntil(() => signal?.aborted === true);
    expect(view.container.textContent).not.toContain("Workflow runs");
    flushSync(() => view.root.unmount());
  });

  it("renders an empty state without Home actions when no module contributes a widget", async () => {
    const api = stubApi();
    const { container, root } = render(api);
    await waitUntil(() => container.querySelector(".dashboard-empty") !== null);

    expect(container.textContent).toContain("No installed module adds content to Home yet.");
    expect(container.querySelectorAll("article.dashboard-widget")).toHaveLength(0);
    expect(container.querySelector("h2")?.textContent).toBe("Home");
    expect([...container.querySelectorAll("button")].map(button => button.textContent)).not.toContain("Edit home");
    flushSync(() => root.unmount());
  });

  it("says the installed widgets are unavailable here when a feature gate filters every one", async () => {
    const api = stubApi();
    api.runtime.enabledFeatures = [];
    api.dashboardWidgets.add(widget({ id: "home.recent-workflows", title: "Recent workflows", requiresFeature: "workflows", component: () => <span>Recent body</span> }));
    const { container, root } = render(api);
    await waitUntil(() => container.querySelector(".dashboard-empty") !== null);

    expect(container.textContent).toContain("The installed Home widgets need a backend capability, a module feature or a permission that this session lacks.");
    expect(container.textContent).not.toContain("No installed module adds content to Home yet.");
    flushSync(() => root.unmount());
  });

  it("offers Add widget when every contributed widget is hidden", async () => {
    const api = stubApi();
    api.dashboardWidgets.add(widget({ id: "hidden-one", title: "Hidden one", component: () => <span>Hidden body</span> }));
    localStorage.setItem(`${homeLayoutLocalStoragePrefix}${encodeURIComponent(JSON.stringify({ studioHostId: "test", backendBaseUrl: "https://backend.example", subjectId: "anonymous", tenantId: "default" }))}`,
      JSON.stringify({ source: "local", namespace: "home-layout", schemaVersion: 1, value: { widgets: [{ id: "hidden-one", size: "wide", visible: false }] } }));
    const { container, root } = render(api);
    await waitUntil(() => container.querySelector(".dashboard-empty") !== null);

    expect(container.textContent).toContain("No Home widgets are visible.");
    expect(container.querySelector(".dashboard-empty button")?.textContent).toBe("Add widget");
    flushSync(() => root.unmount());
  });

  it.each(["legacy", "outlined"])("contains focus and preserves an invalid widget settings draft until it is dismissed (%s)", async presentation => {
    const api = stubApi();
    if (presentation === "outlined") registerBuiltInSettingEditors(api);
    else api.settingEditors.add({
      id: "test-text",
      supports: () => true,
      component: ({ setting, value, onChange }) => <input aria-label={setting.displayName} value={String(value ?? "")} onChange={event => onChange(event.target.value)} />
    });
    const validate = vi.fn((value: unknown) => (value as { message?: string }).message === "ready" ? value as { message: string } : null);
    api.dashboardWidgets.add(widget({
      id: "settings-test",
      title: "Settings test",
      settings: {
        schemaVersion: 1,
        defaults: { message: "" },
        descriptors: [{
          name: "message", displayName: "Message", jsonType: "string", required: true,
          secret: false, sensitive: false, restartRequired: false, advanced: false, experimental: false, options: []
        }],
        validate
      }
    }));
    seedHomeLayout(api, ["settings-test"]);
    const { container, root } = render(api);
    await waitUntil(() => container.querySelector("article[data-widget-id='settings-test']") !== null);

    clickText(container, "Edit home");
    const opener = container.querySelector<HTMLButtonElement>('button[aria-label="Settings for Settings test"]')!;
    opener.focus();
    flushSync(() => opener.click());
    const dialog = container.querySelector<HTMLElement>("[role='dialog']")!;
    const input = dialog.querySelector<HTMLInputElement>('input')!;
    expect(document.activeElement).toBe(input);
    expect(input.labels).toHaveLength(1);
    expect(input.labels?.[0].textContent).toBe("Message");
    expect(dialog.querySelectorAll("label label")).toHaveLength(0);

    const nativeSetter = Object.getOwnPropertyDescriptor(HTMLInputElement.prototype, "value")!.set!;
    flushSync(() => {
      nativeSetter.call(input, "draft to keep");
      input.dispatchEvent(new Event("input", { bubbles: true }));
    });
    clickText(dialog, "Save");

    expect(dialog.querySelector("[role='alert']")?.textContent).toBe("Review the settings and try again.");
    expect(dialog.querySelector<HTMLInputElement>('input')?.value).toBe("draft to keep");
    expect(validate).toHaveBeenCalledOnce();
    expect(api.backend.http.putJson).not.toHaveBeenCalled();
    expect(document.activeElement).toBe(input);

    clickText(dialog, "Cancel");
    expect(container.querySelector("[role='dialog']")).toBeNull();
    await waitUntil(() => document.activeElement === opener);
    flushSync(() => root.unmount());
  });

  it("skips an unregistered widget and keeps it in the saved layout", async () => {
    const api = stubApi();
    api.dashboardWidgets.add(widget({ id: "first", title: "First", component: () => <span>First body</span> }));
    seedHomeLayout(api, ["first", "weather.forecast"]);
    const { container, root } = render(api);
    await waitUntil(() => container.querySelectorAll("article").length === 1);

    expect(container.textContent).toContain("First body");
    expect(container.querySelector('[data-widget-id="weather.forecast"]')).toBeNull();

    clickText(container, "Edit home");
    click(container, "Hide First");
    const stored = JSON.parse(localStorage.getItem(`${homeLayoutLocalStoragePrefix}${encodeURIComponent(JSON.stringify({
      studioHostId: "test",
      backendBaseUrl: "https://backend.example",
      subjectId: "anonymous",
      tenantId: "default"
    }))}`)!);
    expect(stored.value.widgets.map((entry: { id: string }) => entry.id)).toEqual(["first", "weather.forecast"]);
    flushSync(() => root.unmount());
  });

  it("keeps unavailable and missing contributions out of Home without changing saved layout state", async () => {
    const api = stubApi();
    api.runtime.enabledFeatures = [];
    api.dashboardWidgets.add(widget({ id: "second", title: "Second", component: () => <span>Second body</span> }));
    api.dashboardWidgets.add(widget({ id: "first", title: "First", component: () => <span>First body</span> }));
    api.dashboardWidgets.add(widget({
      id: "workflows.portfolio",
      title: "Workflow portfolio",
      requiresFeature: "workflows",
      component: () => <span>Portfolio placeholder</span>
    }));
    const scope = {
      studioHostId: "test",
      backendBaseUrl: "https://backend.example",
      subjectId: "anonymous",
      tenantId: "default"
    };
    const original = {
      source: "local",
      namespace: "home-layout",
      schemaVersion: 1,
      value: { widgets: [
        { id: "workflows.portfolio", size: "medium", visible: true, options: { sort: "name" } },
        { id: "second", size: "wide", visible: true, options: { range: "7d", keepVisible: true } },
        { id: "workflows.run-health", size: "full", visible: true, options: { range: "12h", includeTestRuns: true } },
        { id: "first", size: "wide", visible: true, options: { color: "blue" } },
        { id: "hidden", size: "small", visible: false, options: { pinned: true } },
        { id: "weather.forecast", size: "medium", visible: true, options: { unit: "c" } }
      ] }
    };
    const storageKey = `${homeLayoutLocalStoragePrefix}${encodeURIComponent(JSON.stringify(scope))}`;
    localStorage.setItem(storageKey, JSON.stringify(original));
    const { container, root } = render(api);
    await waitUntil(() => container.querySelectorAll("article.dashboard-widget").length === 2);

    expect([...container.querySelectorAll("article.dashboard-widget")].map(article => article.getAttribute("data-widget-id")))
      .toEqual(["second", "first"]);
    expect(container.querySelector('[data-widget-id="workflows.run-health"]')).toBeNull();
    expect(container.querySelector('[data-widget-id="workflows.portfolio"]')).toBeNull();
    expect(container.querySelector('[data-widget-id="weather.forecast"]')).toBeNull();
    expect(container.textContent).not.toContain("Portfolio placeholder");
    expect(JSON.parse(localStorage.getItem(storageKey)!)).toEqual(original);
    flushSync(() => root.unmount());
  });

  it("merges widget defaults with metadata when adding a workflow run-health widget", async () => {
    const api = stubApi();
    const load = vi.fn(async ({ settings }: { settings: unknown }) => ({ settings }));
    api.dashboardWidgets.add(widget({
      id: "workflows.run-health",
      title: "Workflow run health",
      defaultSize: "full",
      supportedSizes: ["full", "medium"],
      settings: {
        schemaVersion: 1,
        defaults: { range: "24h", includeTestRuns: false },
        descriptors: [],
        validate: value => value as { range: string; includeTestRuns: boolean }
      },
      load,
      component: ({ settings }) => <span>{JSON.stringify(settings)}</span>
    }));
    seedHomeLayout(api, []);
    const { container, root } = render(api);
    await waitUntil(() => [...container.querySelectorAll("button")].some(value => value.textContent?.includes("Edit home")));

    clickText(container, "Edit home");
    clickText(container, "Add widget");
    clickText(container, "Workflow run health");
    await waitUntil(() => load.mock.calls.length === 1);

    const settings = (load.mock.calls[0][0] as { settings: unknown }).settings;
    expect(settings).toEqual({ range: "24h", includeTestRuns: false, keepVisible: true });
    await waitUntil(() => container.textContent?.includes(JSON.stringify(settings)) === true);
    expect(container.textContent).toContain(JSON.stringify(settings));
    flushSync(() => root.unmount());
  });

  it("skips a widget whose required feature is disabled", async () => {
    const api = stubApi();
    api.runtime.enabledFeatures = [];
    api.dashboardWidgets.add(widget({
      id: "home.recent-workflows",
      title: "Recent workflows",
      requiresFeature: "workflows",
      component: () => <span>Recent body</span>
    }));
    seedHomeLayout(api, ["home.recent-workflows"]);
    const { container, root } = render(api);
    await waitUntil(() => container.querySelector("h2")?.textContent === "Home");
    expect(container.textContent).not.toContain("Recent body");
    flushSync(() => root.unmount());
  });

  it("treats Elsa.Studio.Workflows as the workflows feature gate", async () => {
    const api = stubApi();
    api.runtime.enabledFeatures = ["Elsa.Studio.Workflows"];
    api.dashboardWidgets.add(widget({
      id: "home.recent-workflows",
      title: "Recent workflows",
      requiresFeature: "workflows",
      component: () => <span>Recent body</span>
    }));
    seedHomeLayout(api, ["home.recent-workflows"]);
    const { container, root } = render(api);
    await waitUntil(() => container.textContent?.includes("Recent body") === true);
    expect(container.textContent).toContain("Recent body");
    flushSync(() => root.unmount());
  });

  it("shows Tasks only when user-tasks is enabled", async () => {
    const api = stubApi();
    api.runtime.enabledFeatures = ["Elsa.Studio.Workflows"];
    api.dashboardWidgets.add(widget({
      id: "acme.workflows",
      title: "Workflows",
      requiresFeature: "workflows",
      component: () => <a href="/workflows/definitions">Create a workflow</a>
    }));
    api.dashboardWidgets.add(widget({
      id: "acme.tasks",
      title: "Tasks",
      requiresFeature: "user-tasks",
      component: () => <span>Task inbox</span>
    }));
    seedHomeLayout(api, ["acme.workflows", "acme.tasks"]);
    const hidden = render(api);
    await waitUntil(() => hidden.container.textContent?.includes("Create a workflow") === true);
    expect(hidden.container.textContent).not.toContain("Task inbox");
    flushSync(() => hidden.root.unmount());

    api.runtime.enabledFeatures = ["Elsa.Studio.Workflows", "Elsa.Studio.UserTasks"];
    const shown = render(api);
    await waitUntil(() => shown.container.textContent?.includes("Task inbox") === true);
    expect(shown.container.textContent).toContain("Create a workflow");
    flushSync(() => shown.root.unmount());
  });

  it("drives widget auto-refresh polling through StudioRefreshControl", async () => {
    const api = stubApi();
    let calls = 0;
    const load = vi.fn(async () => ({ count: ++calls }));
    api.dashboardWidgets.add(widget({
      id: "polling-widget",
      title: "Polling widget",
      load,
      component: ({ snapshot }) => <span>Load {(snapshot as { count?: number } | undefined)?.count ?? 0}</span>
    }));
    seedHomeLayout(api, ["polling-widget"]);
    const { container, root } = render(api);
    await waitUntil(() => container.textContent?.includes("Load 1") === true);

    const intervalTrigger = container.querySelector<HTMLButtonElement>(".studio-refresh-trigger")!;
    expect(intervalTrigger).not.toBeNull();
    expect(container.querySelector(".studio-refresh-interval")?.textContent).toBe("5 minutes");
    flushSync(() => intervalTrigger.click());
    const oneMinute = [...document.querySelectorAll<HTMLButtonElement>('[role="menuitemradio"]')]
      .find(item => item.textContent?.includes("1 minute"))!;
    expect(oneMinute).toBeDefined();
    const setInterval = vi.spyOn(window, "setInterval");
    flushSync(() => oneMinute.click());
    expect(container.querySelector(".studio-refresh-interval")?.textContent).toBe("1 minute");
    const poll = setInterval.mock.calls.find(([, delay]) => delay === 60_000)?.[0] as () => void;
    poll();
    await waitUntil(() => container.textContent?.includes("Load 2") === true);

    const mainRefresh = container.querySelector<HTMLButtonElement>(".studio-refresh-main")!;
    flushSync(() => mainRefresh.click());
    await waitUntil(() => container.textContent?.includes("Load 3") === true);
    expect(load).toHaveBeenCalledTimes(3);
    flushSync(() => root.unmount());
  });
});

function render(api: ReturnType<typeof stubApi>, navigate = vi.fn()) {
  const container = document.createElement("div");
  document.body.append(container);
  const root = createRoot(container);
  flushSync(() => root.render(<AnonymousAuthProvider><HomePage api={api} navigate={navigate} /></AnonymousAuthProvider>));
  const originalUnmount = root.unmount.bind(root);
  root.unmount = () => {
    originalUnmount();
    container.remove();
  };
  return { container: document.body, root };
}

function click(container: HTMLElement, label: string) {
  const button = container.querySelector(`button[aria-label="${label}"]`) as HTMLButtonElement | null;
  if (!button) throw new Error(`Missing button: ${label}`);
  flushSync(() => button.click());
}

function clickText(container: HTMLElement, text: string) {
  const button = [...container.querySelectorAll("button")].find(value => value.textContent?.trim() === text || value.textContent?.includes(text));
  if (!button) throw new Error(`Missing button text: ${text}`);
  flushSync(() => button.click());
}
