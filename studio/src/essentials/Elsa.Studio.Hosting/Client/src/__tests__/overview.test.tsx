import React from "react";
import { createStudioRegistry } from "../app/registry";
import { flushSync } from "react-dom";
import { createRoot } from "react-dom/client";
import { afterEach, describe, expect, it, vi } from "vitest";
import { StudioPageHeader } from "@elsa-workflows/studio-ui";
import { DiagnosticsPage } from "../app/diagnostics/DiagnosticsPage";
import { ModuleLoadStatusPage } from "../app/diagnostics/ModuleLoadStatusPage";
import { NavigationViewsHost, findNavigationViews } from "../app/navigation/NavigationViews";
import { getStudioNavigation } from "../app/navigation/studioNavigation";
import { ShellFrame } from "../app/shell/ShellFrame";
import { filterAccessibleNavigation, type NavigationAccess } from "../app/navigation/placement";
import { createEndpointContext, createHttpClient, type StudioDashboardWidgetContribution, type ElsaStudioModuleApi, type StudioBackendManagementStatus, type StudioDiagnosticsWidgetContribution, type StudioDiagnosticsWidgetProps, type StudioNavigationContribution } from "../sdk";
import { withQueryClient } from "./queryTestUtils";

const mountedTestRoots = new Set<() => void>();

afterEach(() => {
  for (const unmount of [...mountedTestRoots]) unmount();
  vi.unstubAllGlobals();
});

describe("diagnostics", () => {
  it("lists only host-filtered diagnostic destinations and preserves their labels, routes, and order", async () => {
    const navigation: StudioNavigationContribution[] = [
      { id: "diagnostics", label: "Diagnostics", path: "/diagnostics", order: 10 },
      { id: "open-telemetry", label: "OpenTelemetry", description: "Follow a trace.", path: "/diagnostics/open-telemetry", parentId: "diagnostics", order: 20 },
      { id: "structured-logs", label: "Structured logs", path: "/diagnostics/structured-logs", parentId: "diagnostics", order: 30 },
      { id: "console", label: "Console", path: "/diagnostics/console", parentId: "diagnostics", order: 35 },
      { id: "custom-audit", label: "Database audit", path: "/diagnostics/audit", parentId: "diagnostics", order: 40 },
      { id: "custom-parent", label: "Restricted diagnostic group", path: "/diagnostics/restricted", parentId: "diagnostics", order: 50, requiresRole: "diagnostics-admin" },
      { id: "custom-child", label: "Private traces", path: "/diagnostics/restricted/traces", parentId: "custom-parent", order: 60 },
      { id: "not-a-diagnostic", label: "Unrelated activity", path: "/workflows/activity-availability", order: 80 }
    ];
    const access: NavigationAccess = {
      enabledFeatures: new Set(["otel-studio"]),
      roles: ["operator"],
      permissions: ["diagnostics.logs.read"],
      authenticated: true
    };
    const filtered = filterAccessibleNavigation(navigation, access);
    const onNavigate = vi.fn();
    const { container, unmount } = await renderDiagnosticsWithShell(stubApi(), filtered, onNavigate);

    const links = Array.from(container.querySelectorAll<HTMLAnchorElement>(".diagnostics-tools a[href]"));
    const expectedEntries = [
      ["OpenTelemetry", "/diagnostics/open-telemetry"],
      ["Structured logs", "/diagnostics/structured-logs"],
      ["Console", "/diagnostics/console"],
      ["Database audit", "/diagnostics/audit"],
      ["Module load status", "/diagnostics/modules"]
    ];
    expect(links.map(link => link.getAttribute("href"))).toEqual(expectedEntries.map(([, path]) => path));
    for (const [label, path] of expectedEntries) {
      expect(links.find(link => link.getAttribute("href") === path)?.textContent).toContain(label);
    }
    expect(links[0].textContent).toContain("Follow a trace.");
    expect(visibleText(container)).not.toContain("Private traces");
    expect(container.querySelector(".diagnostics-tools")?.textContent).not.toContain("Unrelated activity");
    const navigationPaths = new Set(Array.from(container.querySelectorAll<HTMLAnchorElement>("nav a[href]"), link => link.getAttribute("href")));
    expect(links.some(link => navigationPaths.has(link.getAttribute("href")))).toBe(false);

    links[0].dispatchEvent(new MouseEvent("click", { bubbles: true, cancelable: true, button: 0 }));
    expect(onNavigate).toHaveBeenCalledWith("/diagnostics/open-telemetry");

    await unmount();
  });

  it("allows anonymous navigation through role and permission gates but still respects registered features", async () => {
    const navigation: StudioNavigationContribution[] = [
      { id: "diagnostics", label: "Diagnostics", path: "/diagnostics" },
      { id: "anonymous-tool", label: "Anonymous tool", path: "/diagnostics/anonymous", parentId: "diagnostics", requiresRole: "operators", requiresPermission: "diagnostics.read" },
      { id: "missing-feature-parent", label: "Missing feature", path: "/diagnostics/feature", parentId: "diagnostics", requiresFeature: "missing-module" },
      { id: "missing-feature-child", label: "Hidden child", path: "/diagnostics/feature/child", parentId: "missing-feature-parent" }
    ];
    const filtered = filterAccessibleNavigation(navigation, { enabledFeatures: new Set(), authenticated: false });
    const { container, unmount } = await renderDiagnosticsWithNavigation(stubApi(), filtered);

    const links = Array.from(container.querySelectorAll<HTMLAnchorElement>("a[href]"));
    expect(links.map(link => link.getAttribute("href"))).toEqual(["/diagnostics/anonymous", "/diagnostics/modules"]);
    expect(links[0].textContent).toContain("Anonymous tool");
    expect(container.textContent).not.toContain("Missing feature");
    expect(container.textContent).not.toContain("Hidden child");

    await unmount();
  });

  it("includes registered nested Diagnostics descendants as destinations", async () => {
    const navigation: StudioNavigationContribution[] = [
      { id: "diagnostics", label: "Diagnostics", path: "/diagnostics" },
      { id: "custom-audit-group", label: "Audit tools", path: "/diagnostics/audit-tools", parentId: "diagnostics" },
      { id: "custom-event-details", label: "Event index", path: "/diagnostics/audit-tools/events", parentId: "custom-audit-group" }
    ];
    const filtered = filterAccessibleNavigation(navigation, { authenticated: false });
    const { container, unmount } = await renderDiagnosticsWithNavigation(stubApi(), filtered);

    const links = Array.from(container.querySelectorAll<HTMLAnchorElement>("a[href]"));
    expect(links.map(link => link.getAttribute("href"))).toEqual([
      "/diagnostics/audit-tools",
      "/diagnostics/audit-tools/events",
      "/diagnostics/modules"
    ]);
    expect(links[0].textContent).toContain("Audit tools");
    expect(links[1].textContent).toContain("Event index");

    await unmount();
  });

  it("leaves out a tool that the user may not open and keeps widgets visible", async () => {
    function Widget() {
      return <div>Widget remains available</div>;
    }
    const api = stubApi({ diagnosticsWidgets: [diagnosticsWidget("retained", "Retained", Widget)] });
    const restricted: StudioNavigationContribution[] = [
      { id: "diagnostics", label: "Diagnostics", path: "/diagnostics" },
      { id: "secret-tool", label: "Restricted recorder", path: "/diagnostics/recorder", parentId: "diagnostics", requiresPermission: "diagnostics.record" }
    ];
    const filtered = filterAccessibleNavigation(restricted, {
      authenticated: true,
      permissions: [],
      enabledFeatures: new Set()
    });
    const { container, unmount } = await renderDiagnosticsWithNavigation(api, filtered);

    expect(container.textContent).toContain("Widget remains available");
    expect(container.textContent).not.toContain("Restricted recorder");

    await unmount();
  });

  it("renders diagnostics widgets in deterministic order", async () => {
    const { container, unmount } = await renderDiagnostics(stubApi({
      diagnosticsWidgets: [
        diagnosticsWidget("beta", "Beta", () => <div>Beta widget</div>),
        diagnosticsWidget("alpha", "Alpha", () => <div>Alpha widget</div>),
        diagnosticsWidget("first", "First", () => <div>First widget</div>, 10)
      ]
    }));

    expect(visibleText(container)).toMatch(/First widget.*Alpha widget.*Beta widget/s);

    await unmount();
  });

  it("isolates failed snapshot widgets from healthy widgets", async () => {
    function SnapshotWidget({ state }: StudioDiagnosticsWidgetProps) {
      return <div>Snapshot status: {state.status} {String(state.snapshot ?? state.error ?? "")}</div>;
    }

    const { container, unmount } = await renderDiagnostics(stubApi({
      diagnosticsWidgets: [
        {
          id: "healthy",
          title: "Healthy",
          load: async () => "ready",
          component: SnapshotWidget
        },
        {
          id: "failed",
          title: "Failed",
          load: async () => {
            throw new Error("stream unavailable");
          },
          component: SnapshotWidget
        }
      ]
    }));

    await flushPromises();

    expect(container.textContent).toContain("Snapshot status: ready ready");
    expect(container.textContent).toContain("Snapshot status: error stream unavailable");

    await unmount();
  });

  it("cleans up live diagnostics subscriptions on unmount", async () => {
    const cleanup = vi.fn();
    function LiveWidget({ state }: StudioDiagnosticsWidgetProps) {
      return <div>Live status: {state.status} {String(state.snapshot ?? "")}</div>;
    }

    const { container, unmount } = await renderDiagnostics(stubApi({
      diagnosticsWidgets: [
        {
          id: "live",
          title: "Live",
          mode: "live",
          subscribe: publish => {
            publish("connected");
            return cleanup;
          },
          component: LiveWidget
        }
      ]
    }));

    await flushPromises();

    expect(container.textContent).toContain("Live status: streaming connected");

    await unmount();

    expect(cleanup).toHaveBeenCalledTimes(1);
  });

  it("keeps the rest of the page when a widget's component fails", async () => {
    vi.spyOn(console, "error").mockImplementation(() => {});
    const { container, unmount } = await renderDiagnostics(stubApi({ diagnosticsWidgets: [
      diagnosticsWidget("broken", "Broken", () => { throw new Error("Internals"); }), diagnosticsWidget("fine", "Fine", () => <div>Still here</div>)
    ] }));
    expect(container.textContent).toContain("This part of the page stopped working.");
    expect(container.textContent).not.toContain("Internals");
    expect(container.textContent).toContain("Still here");
    await unmount();
  });

  it("puts the modules that did not load first", async () => {
    const { container, unmount } = await renderComponent(<ModuleLoadStatusPage navigate={() => {}} api={stubApi({ diagnostics: [
      { moduleId: "Elsa.Fine", status: "available", reason: "Accepted." }, { moduleId: "Elsa.Fine", status: "loaded", reason: "Loaded." }, { moduleId: "Acme.Old", status: "incompatible", reason: "Needs another version." }
    ] })} />);
    expect(Array.from(container.querySelectorAll("tbody tr"), row => row.textContent)).toEqual(["Acme.OldIncompatibleNeeds another version.", "Elsa.FineLoaded—"]);
    await unmount();
  });

  it("renders link-based Diagnostics views below StudioPageHeader across all Diagnostics routes including Module load status", async () => {
    const navigation = getStudioNavigation([
      { id: "structured-logs", parentId: "diagnostics", label: "Structured logs", path: "/diagnostics/structured-logs", order: 20 }
    ]);
    const onNavigate = vi.fn();
    const views = findNavigationViews("/diagnostics/modules", navigation);
    expect(views?.views.map(view => [view.label, view.path])).toEqual([
      ["Overview", "/diagnostics"],
      ["Structured logs", "/diagnostics/structured-logs"],
      ["Module load status", "/diagnostics/modules"]
    ]);

    const { container, unmount } = await renderComponent(
      <NavigationViewsHost viewNavigation={views} path="/diagnostics/modules" onNavigate={onNavigate}>
        <ModuleLoadStatusPage api={stubApi()} navigate={onNavigate} />
      </NavigationViewsHost>
    );

    const heading = container.querySelector(".studio-page-header h2")!;
    const nav = container.querySelector<HTMLElement>('nav.studio-view-navigation[aria-label="Diagnostics views"]')!;
    expect(nav).not.toBeNull();
    expect(heading.compareDocumentPosition(nav) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
    expect(nav.closest(".studio-page-header-views")).not.toBeNull();

    const links = Array.from(nav.querySelectorAll<HTMLAnchorElement>("a[href]"));
    expect(links.map(link => [link.textContent, link.getAttribute("href"), link.getAttribute("aria-current")])).toEqual([
      ["Overview", "/diagnostics", null],
      ["Structured logs", "/diagnostics/structured-logs", null],
      ["Module load status", "/diagnostics/modules", "page"]
    ]);

    // Cmd/Ctrl-click preserves native new-tab intent without intercepting navigation.
    links[1].dispatchEvent(new MouseEvent("click", { bubbles: true, cancelable: true, button: 0, metaKey: true }));
    expect(onNavigate).not.toHaveBeenCalled();

    // Plain left-click navigates in-app.
    links[1].dispatchEvent(new MouseEvent("click", { bubbles: true, cancelable: true, button: 0 }));
    expect(onNavigate).toHaveBeenCalledWith("/diagnostics/structured-logs");

    await unmount();
  });

  it("keeps the keyboard focus on the view that a link opens, although the links move to its page", async () => {
    const views = findNavigationViews("/diagnostics", [
      { id: "diagnostics", label: "Diagnostics", path: "/diagnostics", childDisplay: "views", viewLabel: "Overview", order: 60 }
    ])!;
    function Diagnostics() {
      const [path, setPath] = React.useState("/diagnostics");
      return <NavigationViewsHost viewNavigation={views} path={path} onNavigate={setPath}>
        <StudioPageHeader key={path} title={path} />
      </NavigationViewsHost>;
    }
    const { container, unmount } = await renderComponent(<Diagnostics />);
    const link = () => container.querySelector<HTMLAnchorElement>('nav.studio-view-navigation a[href="/diagnostics/modules"]')!;
    link().focus();
    flushSync(() => link().click());

    expect(container.querySelector(".studio-page-header")?.textContent).toContain("/diagnostics/modules");
    expect(document.activeElement).toBe(link());

    await unmount();
  });
});

describe("built-in navigation", () => {
  it("accepts Home navigation from the dashboard module", () => {
    const navigation = getStudioNavigation([
      { id: "home", label: "Home", path: "/dashboard", order: 10, placement: "home" },
      { id: "weather", label: "Weather", path: "/weather", order: 20 }
    ]);

    expect(navigation.filter(item => item.path === "/dashboard").map(item => item.id)).toEqual(["home"]);
    expect(navigation.map(item => item.id)).not.toContain("overview");
    expect(navigation.map(item => item.id)).toContain("weather");
  });

  it("only includes Diagnostics when a widget or an accessible tool is available", () => {
    const tool: StudioNavigationContribution = {
      id: "structured-logs",
      parentId: "diagnostics",
      label: "Structured logs",
      path: "/diagnostics/structured-logs",
      requiresPermission: "diagnostics/structured-logs:read"
    };
    const hasDiagnostics = (items: StudioNavigationContribution[]) => items.some(item => item.id === "diagnostics");

    expect(hasDiagnostics(getStudioNavigation([]))).toBe(false);
    expect(hasDiagnostics(getStudioNavigation([], { hasDiagnosticWidgets: true }))).toBe(true);
    expect(hasDiagnostics(getStudioNavigation([tool], { access: { authenticated: true, permissions: [] } }))).toBe(false);
    for (const permission of ["diagnostics/structured-logs:read", "diagnostics/*:manage", "*"]) {
      expect(hasDiagnostics(getStudioNavigation([tool], {
        access: { authenticated: true, permissions: [permission] }
      }))).toBe(true);
    }
    expect(hasDiagnostics(getStudioNavigation([tool], {
      access: { authenticated: true, permissions: ["diagnostics/opentelemetry:read", " * ", "diagnostics/*:read "] }
    }))).toBe(false);
  });
});

// All host-health reads go through `api.host.http` now: the Studio module registry and the Studio management bridge
// status both live on the Studio origin. The host getJson dispatches by URL so a single stub covers both, and tests
// can assert the bridge path is hit while the backend context is never probed.
function stubApi(options: {
  backendStatus?: StudioBackendManagementStatus;
  bridgeGetJson?: (url: string) => Promise<unknown>;
  backendGetJson?: (url: string) => Promise<unknown>;
  widgets?: StudioDashboardWidgetContribution[];
  diagnosticsWidgets?: StudioDiagnosticsWidgetContribution[];
  diagnostics?: Array<{ moduleId: string; status: string; reason: string }>;
} = {}): ElsaStudioModuleApi {
  const bridgeGetJson = options.bridgeGetJson ?? (async () => options.backendStatus ?? bridgeStatus("available"));
  const hostGetJson = async (url: string) =>
    url === "/_elsa/studio/backend-management/status" ? bridgeGetJson(url) : healthyRegistry();

  const api = createStudioRegistry({ hostVersion: "1.0.0", sdkVersion: "1.0.0", ...createEndpointContext("https://studio.example/") });
  return {
    ...api,
    host: {
      baseUrl: "https://studio.example/",
      hostVersion: "1.0.0",
      sdkVersion: "1.0.0",
      http: {
        ...createEndpointContext("https://studio.example/").http,
        getJson: stubGetJson("https://studio.example/", hostGetJson),
        postJson: stubPostJson("https://studio.example/")
      }
    },
    backend: {
      baseUrl: "https://foundation.example/",
      http: {
        // Must never be called by host-health anymore; a probe here fails the test loudly.
        ...createEndpointContext("https://foundation.example/").http,
        getJson: stubGetJson("https://foundation.example/", options.backendGetJson ?? (async () => { throw new Error("backend context must not be probed by host-health"); })),
        postJson: stubPostJson("https://foundation.example/")
      }
    },
    dashboardWidgets: {
      ...api.dashboardWidgets,
      add() {},
      list: () => options.widgets ?? []
    },
    diagnosticsWidgets: {
      ...api.diagnosticsWidgets,
      add() {},
      list: () => options.diagnosticsWidgets ?? []
    },
    diagnostics: {
      ...api.diagnostics,
      add() {},
      list: () => options.diagnostics ?? []
    }
  };
}

function bridgeStatus(status: StudioBackendManagementStatus["status"], detail = ""): StudioBackendManagementStatus {
  return { status, detail, backendBaseUrl: "https://foundation.example", checkedAt: new Date().toISOString() };
}

function healthyRegistry() {
  return {
    modules: [
      { status: "available", diagnostics: [] }
    ],
    diagnostics: []
  };
}

async function renderDiagnostics(api: ElsaStudioModuleApi) {
  return renderComponent(<DiagnosticsPage api={api} navigation={[]} navigate={() => {}} />);
}

async function renderDiagnosticsWithNavigation(api: ElsaStudioModuleApi, navigation: StudioNavigationContribution[], onNavigate: (path: string) => void = () => {}) {
  return renderComponent(<DiagnosticsPage api={api} navigation={navigation} navigate={onNavigate} />);
}

async function renderDiagnosticsWithShell(api: ElsaStudioModuleApi, navigation: StudioNavigationContribution[], onNavigate: (path: string) => void) {
  return renderComponent(
    <ShellFrame navigation={navigation} panels={[]} path="/diagnostics" title="Diagnostics" onNavigate={onNavigate}>
      <DiagnosticsPage api={api} navigation={navigation} navigate={onNavigate} />
    </ShellFrame>
  );
}

async function renderComponent(component: React.ReactNode) {
  const container = document.createElement("div");
  document.body.appendChild(container);
  const root = createRoot(container);

  flushSync(() => {
    root.render(withQueryClient(component));
  });

  const unmount = () => {
    if (!mountedTestRoots.delete(unmount)) return;
    flushSync(() => root.unmount());
    container.remove();
  };
  mountedTestRoots.add(unmount);

  return {
    container,
    unmount: async () => unmount()
  };
}

function diagnosticsWidget(id: string, title: string, component: React.ComponentType<StudioDiagnosticsWidgetProps>, order?: number): StudioDiagnosticsWidgetContribution {
  return { id, title, order, component };
}

function visibleText(container: HTMLElement) {
  return container.textContent?.replace(/\s+/g, " ").trim() ?? "";
}

async function flushPromises() {
  // TanStack Query settles across several microtask/render cycles (queryFn resolve → cache commit →
  // re-render), so flush a handful of macrotasks to let the host-health query reach its terminal state.
  for (let i = 0; i < 5; i++) {
    await new Promise(resolve => setTimeout(resolve, 0));
  }
}

// Preserve the generic HTTP contract by parsing fixture JSON through the normal transport.
function stubGetJson(baseUrl: string, read: (url: string) => Promise<unknown>) {
  return createHttpClient(baseUrl, {
    fetch: async input => Response.json(await read(new URL(String(input)).pathname))
  }).getJson;
}

function stubPostJson(baseUrl: string) {
  const http = createHttpClient(baseUrl, {
    fetch: async () => Response.json({})
  });
  vi.spyOn(http, "postJson");
  return http.postJson;
}
