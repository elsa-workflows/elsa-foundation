import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import React from "react";
import { flushSync } from "react-dom";
import { createRoot } from "react-dom/client";
import {
  appendStructuredLogEntries,
  classifyStructuredLogError,
  createRecentPath,
  createStructuredLogExportContent,
  createStructuredLogExportFilename,
  createStreamUrl,
  formatStructuredLogSourceLabel,
  normalizeLogLevel,
  normalizeStructuredLogEntry,
  register,
  StructuredLogsPage,
  StructuredLogsPanel,
  type StructuredLogEntry
} from "../module";
import type { ElsaStudioModuleApi } from "@elsa-workflows/studio-sdk";
import { formatStudioDate, getStudioTimeZonePreference, setStudioTimeZonePreference } from "@elsa-workflows/studio-sdk";

const renderedPanelCleanups = new Set<() => Promise<void>>();

describe("structured logs module", () => {
  let originalEventSource: PropertyDescriptor | undefined;
  let originalClipboard: PropertyDescriptor | undefined;

  beforeEach(() => {
    originalEventSource = Object.getOwnPropertyDescriptor(globalThis, "EventSource");
    originalClipboard = Object.getOwnPropertyDescriptor(navigator, "clipboard");
    StubEventSource.instances = [];
    globalThis.EventSource = StubEventSource as unknown as typeof EventSource;
  });

  afterEach(async () => {
    try {
      await Promise.all([...renderedPanelCleanups].map(cleanup => cleanup()));
    } finally {
      restoreProperty(globalThis, "EventSource", originalEventSource);
      restoreProperty(navigator, "clipboard", originalClipboard);
    }
  });

  it("reacts to the selected zone in inspected metadata while retaining raw JSON and exports", async () => {
    const previous = getStudioTimeZonePreference();
    const timestamp = "2026-10-28T08:15:00Z";
    setStudioTimeZonePreference("Europe/Amsterdam");
    register(stubApi({ getJson: async url => url.includes("/sources") ? [] : [{ ...wireEntry(1), timestamp }] }));
    const view = await renderPanel(StructuredLogsPage);
    try {
      await vi.waitFor(() => expect(view.container.querySelector(".structured-log-row")).not.toBeNull());
      flushSync(() => (view.container.querySelector(".structured-log-row") as HTMLElement).click());
      const inspector = view.container.querySelector('[aria-label="Structured log details"]')!;
      const metadataTime = inspector.querySelector<HTMLTimeElement>("dl time")!;
      expect(metadataTime.textContent).toBe(formatStudioDate(timestamp, "Europe/Amsterdam"));
      expect(metadataTime.textContent).toContain("UTC+01:00");

      flushSync(() => setStudioTimeZonePreference("UTC"));

      expect(metadataTime.textContent).toBe(formatStudioDate(timestamp, "UTC"));
      expect(metadataTime.textContent).toContain("UTC+00:00");
      expect(metadataTime.dateTime).toBe(timestamp);
      expect(inspector.textContent).toContain(timestamp);
      const retained = { ...entry(1), timestamp };
      expect(JSON.parse(createStructuredLogExportContent([retained])).timestamp).toBe(timestamp);
    } finally { await view.unmount(); setStudioTimeZonePreference(previous); }
  });

  it("keeps recent logs visible when an anonymous custom transport cannot stream",async()=>{
    register(stubApi({anonymous:true,getJson:async url=>url.includes("/sources")?[]:[wireEntry(1,"recent anonymous log")]}));
    const view=await renderPanel();
    try {
      await vi.waitFor(()=>expect(view.container.textContent).toContain("Recent logs remain available"));
      expect(view.container.textContent).toContain("recent anonymous log");
      expect(StubEventSource.instances).toHaveLength(0);
    } finally {await view.unmount();}
  });

  it("uses cookie-free fetch SSE for anonymous backends and cancels on unmount",async()=>{
    const request=vi.fn(async(_url:string,_init?:RequestInit)=>new Response(new ReadableStream<Uint8Array>({start(controller){
      const text=`event: entry\r\ndata: ${JSON.stringify(wireEntry(1,"anonymous live log"))}\r\n\r\n`;
      controller.enqueue(new TextEncoder().encode(text.slice(0,9)));
      controller.enqueue(new TextEncoder().encode(text.slice(9)));
    }}),{status:200}));
    register(stubApi({anonymous:true,requestResponse:request}));
    const view=await renderPanel();
    try {
      await vi.waitFor(()=>expect(view.container.textContent).toContain("anonymous live log"));
      expect(StubEventSource.instances).toHaveLength(0);
      expect(request.mock.calls[0][1]?.credentials).toBe("omit");
    } finally {await view.unmount();}
    expect(request.mock.calls[0][1]?.signal?.aborted).toBe(true);
  });

  it("registers navigation, route, and bottom panel contributions", () => {
    const api = stubApi();

    register(api);

    expect(api.navigation.items).toMatchObject([
      {
        id: "structured-logs",
        label: "Structured logs",
        requiresPermission: "diagnostics/structured-logs:read",
        path: "/diagnostics/structured-logs",
        parentId: "diagnostics"
      }
    ]);
    expect(api.routes.items).toMatchObject([
      {
        id: "structured-logs",
        label: "Structured logs",
        path: "/diagnostics/structured-logs"
      }
    ]);
    expect(api.panels.items).toMatchObject([
      {
        id: "structured-logs",
        title: "Structured Logs",
        order: 1010
      }
    ]);
  });

  it("builds recent and stream URLs with filter query parameters", () => {
    const filters = { minLevel: "Warning" as const, sourceId: "server-1", category: "Elsa.Workflows" };

    expect(createRecentPath(filters, 100)).toBe("/_elsa/studio/diagnostics/structured-logs/recent?minLevel=Warning&category=Elsa.Workflows&source=server-1&take=100");
    expect(createStreamUrl({ baseUrl: "https://backend.example/", http: {} as never }, filters))
      .toBe("https://backend.example/_elsa/studio/diagnostics/structured-logs/stream?minLevel=Warning&category=Elsa.Workflows&source=server-1");
  });

  it.each([
    ["same-origin", `${window.location.origin}/`],
    ["separate-origin", "https://backend.example/"]
  ])("passes credentials to the rendered EventSource for a %s backend without changing its filter URL", async (_, baseUrl) => {
    register(stubApi({ baseUrl }));

    await renderPanel();

    const source = StubEventSource.instances[0];
    expect(StubEventSource.instances).toHaveLength(1);
    expect(source?.url).toBe(new URL("/_elsa/studio/diagnostics/structured-logs/stream?minLevel=Information", baseUrl).toString());
    expect(source?.initOptions).toEqual({ withCredentials: true });
  });

  it("replaces the credentialed stream for each filter and closes the active stream on unmount", async () => {
    register(stubApi({
      getJson: async url => url.includes("/sources") ? [{ id: "server-1", displayName: "Server" }] : []
    }));

    const { container, unmount } = await renderPanel(StructuredLogsPage);
    const scenarios = [
      { label: "Minimum log level", value: "Warning", query: "minLevel=Warning" },
      { label: "Structured log source", value: "server-1", query: "minLevel=Warning&source=server-1" },
      { label: "Filter by category", value: "Elsa.Workflows", query: "minLevel=Warning&category=Elsa.Workflows&source=server-1" }
    ];
    let expectedStreamCount = 1;

    for (const scenario of scenarios) {
      const previous = StubEventSource.instances.at(-1);
      await changeControlValue(container, scenario.label, scenario.value);

      const current = StubEventSource.instances.at(-1);
      expectedStreamCount++;
      expect(StubEventSource.instances).toHaveLength(expectedStreamCount);
      expect(previous?.readyState).toBe(StubEventSource.CLOSED);
      expect(current?.url).toBe(`https://backend.example/_elsa/studio/diagnostics/structured-logs/stream?${scenario.query}`);
      expect(current?.initOptions).toEqual({ withCredentials: true });
    }

    const active = StubEventSource.instances.at(-1);
    await unmount();
    expect(active?.readyState).toBe(StubEventSource.CLOSED);
  });

  it("preserves streamed page entries through pause and reconnect callbacks on the existing stream", async () => {
    register(stubApi());

    const { container, unmount } = await renderPanel(StructuredLogsPage);
    const source = StubEventSource.instances[0];
    expect(StubEventSource.instances).toHaveLength(1);
    if (!source)
      throw new Error("Expected the rendered page to open its structured log stream.");

    flushSync(() => source.onopen?.call(source, new Event("open")));
    await flushPromises();
    expect(container.querySelector(".structured-logs-status.live")).toBeTruthy();

    flushSync(() => source.dispatchEvent(new MessageEvent("entry", { data: JSON.stringify(wireEntry(1, "first streamed entry")) })));
    await flushPromises();
    expect(container.querySelectorAll(".structured-log-row")).toHaveLength(1);
    expect(container.textContent).toContain("first streamed entry");

    clickButton(container, "Pause");
    flushSync(() => source.dispatchEvent(new MessageEvent("entry", { data: JSON.stringify(wireEntry(2, "buffered streamed entry")) })));
    await flushPromises();
    expect(container.querySelectorAll(".structured-log-row")).toHaveLength(1);
    expect(container.textContent).toContain("1 buffered while paused");
    expect(container.textContent).not.toContain("buffered streamed entry");

    expect(container.querySelector('button[aria-pressed="true"]')?.textContent).toBe("Pause");
    clickButton(container, "Pause");
    expect(container.querySelectorAll(".structured-log-row")).toHaveLength(2);
    expect(container.textContent).toContain("buffered streamed entry");

    flushSync(() => source.onerror?.call(source, new Event("error")));
    await flushPromises();
    expect(container.querySelector(".structured-logs-status.disconnected")).toBeTruthy();
    expect(container.textContent).toContain("The browser will retry automatically.");
    expect(StubEventSource.instances).toEqual([source]);
    expect(source.readyState).not.toBe(StubEventSource.CLOSED);

    flushSync(() => source.onopen?.call(source, new Event("open")));
    await flushPromises();
    expect(container.querySelector(".structured-logs-status.live")).toBeTruthy();
    expect(StubEventSource.instances).toEqual([source]);

    await unmount();
    expect(source.readyState).toBe(StubEventSource.CLOSED);
  });

  it("renders a minimum log level selector in the bottom panel", async () => {
    register(stubApi({
      getJson: async url => url.includes("/sources") ? [] : []
    }));

    const { container, unmount } = await renderPanel();

    expect(findField(container, "Minimum log level")).toBeTruthy();

    await unmount();
  });

  it("renders a structured log download action in the bottom panel", async () => {
    register(stubApi({
      getJson: async url => url.includes("/sources") ? [] : [wireEntry(1)]
    }));

    const { container, unmount } = await renderPanel();

    const trigger = container.querySelector<HTMLButtonElement>('button[aria-label="More structured log actions"]')!;
    flushSync(() => trigger.click());
    const download = [...document.querySelectorAll<HTMLButtonElement>('[role="menuitem"]')].find(item => item.textContent === "Download");
    expect(download?.disabled).toBe(false);

    await unmount();
  });

  it("copies a single structured log message from the row action", async () => {
    const copiedText: string[] = [];
    Object.defineProperty(navigator, "clipboard", {
      configurable: true,
      value: { writeText: async (text: string) => copiedText.push(text) }
    });
    register(stubApi({
      getJson: async url => url.includes("/sources") ? [] : [wireEntry(1, "copy this message")]
    }));

    const { container, unmount } = await renderPanel();
    const copyButton = container.querySelector<HTMLButtonElement>("[aria-label='Copy structured log message from Elsa.Test']");

    copyButton?.click();
    await flushPromises();

    expect(copiedText).toEqual(["copy this message"]);

    await unmount();
  });

  it("exports visible rows as structured JSONL", () => {
    const content = createStructuredLogExportContent([
      entry(7, "first"),
      { ...entry(8, "second"), level: "Warning", sourceId: "server" }
    ]);
    const lines = content.split("\n").map(line => JSON.parse(line));

    expect(lines).toMatchObject([
      { sequence: 7, level: "Information", category: "Elsa.Test", message: "first" },
      { sequence: 8, level: "Warning", sourceId: "server", message: "second" }
    ]);
    expect(createStructuredLogExportFilename(new Date("2026-06-22T01:02:03.456Z"))).toBe("structured-logs-2026-06-22T01-02-03Z.jsonl");
  });

  it("normalizes log levels and wire entries", () => {
    expect(normalizeLogLevel(4)).toBe("Error");
    expect(normalizeLogLevel("warning")).toBe("Warning");
    expect(normalizeLogLevel("unknown")).toBe("Information");

    expect(normalizeStructuredLogEntry({
      sequence: 42,
      timestamp: "2026-06-18T10:31:22.114Z",
      level: "Error",
      category: "Elsa.Workflows.Runtime",
      message: "Activity failed",
      properties: { ActivityType: "HttpRequest", Attempt: 2 },
      scopes: [{ items: [{ name: "WorkflowInstanceId", value: "wf-123" }] }],
      sourceId: "elsa-server"
    })).toMatchObject({
      id: "42",
      sequence: 42,
      level: "Error",
      category: "Elsa.Workflows.Runtime",
      message: "Activity failed",
      properties: [
        { name: "ActivityType", value: "HttpRequest" },
        { name: "Attempt", value: "2" }
      ],
      scopes: [
        { items: [{ name: "WorkflowInstanceId", value: "wf-123" }] }
      ],
      sourceId: "elsa-server"
    });
  });

  it("deduplicates, sorts, and caps appended entries", () => {
    const current = Array.from({ length: 1_999 }, (_, index) => entry(index));
    const result = appendStructuredLogEntries(current, [entry(1_000, "replacement"), entry(1_999), entry(2_000)]);

    expect(result.rows).toHaveLength(2_000);
    expect(result.discarded).toBe(1);
    expect(result.rows[0].id).toBe("line-1");
    expect(result.rows.find(row => row.id === "line-1000")?.message).toBe("replacement");
    expect(result.rows.at(-1)?.id).toBe("line-2000");
  });

  it("formats source labels like the console stream module", () => {
    expect(formatStructuredLogSourceLabel({
      id: "machine:123",
      displayName: "Elsa.Server",
      machineName: "machine",
      processId: 123
    })).toBe("Elsa.Server · machine:123");

    expect(formatStructuredLogSourceLabel({
      id: "elsa-server",
      serviceName: "elsa-server"
    })).toBe("elsa-server");
  });

  it("classifies backend endpoint failures", () => {
    expect(classifyStructuredLogError(new Error("Status code '403'"))).toMatchObject({ status: "unauthorized" });
    expect(classifyStructuredLogError(new Error("Status code '404'"))).toMatchObject({ status: "unavailable" });
    expect(classifyStructuredLogError(new Error("Status code '500'"))).toMatchObject({ status: "failed" });
  });

  it("renders loading separately from an empty live result", async () => {
    register(stubApi({ getJson: () => new Promise(() => {}) }));
    const loading = await renderPanel(StructuredLogsPage);
    await flushPromises();

    expect(loading.container.textContent).toContain("Loading recent structured logs.");
    expect(loading.container.textContent).not.toContain("No structured logs received yet.");
    await loading.unmount();

    register(stubApi());
    const empty = await renderPanel(StructuredLogsPage);
    await flushPromises();
    const emptyStream = StubEventSource.instances.at(-1);
    flushSync(() => emptyStream?.onopen?.call(emptyStream, new Event("open")));
    await flushPromises();

    expect(empty.container.textContent).toContain("live");
    expect(empty.container.querySelector(".structured-logs-empty")?.textContent).toContain("No structured logs received yet.");
    await empty.unmount();
  });

  it.each([
    ["permission", "Status code '401'", /You do not have permission to view structured logs/],
    ["permission", "Status code '403'", /You do not have permission to view structured logs/],
    ["unavailable", "Status code '404'", /Structured logs are not available on this backend/],
    ["failure", "Status code '500'", /Structured logs failed:/]
  ])("renders a distinct structured logs %s state for %s", async (_state, message, expected) => {
    register(stubApi({ getJson: async () => { throw new Error(message); } }));
    const { container } = await renderPanel(StructuredLogsPage);
    await flushPromises();

    expect(container.textContent).toMatch(expected);
    expect(container.querySelector(".structured-logs-empty")?.textContent).not.toContain("No structured logs received yet.");

    const stream = StubEventSource.instances.at(-1);
    const streamUrl = "https://backend.example/_elsa/studio/diagnostics/structured-logs/stream?minLevel=Information";
    expect(stream).toBeDefined();
    expect(StubEventSource.instances).toEqual([stream]);
    expect(stream?.url).toBe(streamUrl);

    flushSync(() => stream?.onerror?.call(stream, new Event("error")));
    await flushPromises();

    expect(container.textContent).toMatch(expected);
    expect(StubEventSource.instances).toEqual([stream]);
    expect(stream?.url).toBe(streamUrl);

    flushSync(() => stream?.onopen?.call(stream, new Event("open")));
    await flushPromises();

    expect(container.textContent).toMatch(expected);
    expect(StubEventSource.instances).toEqual([stream]);
    expect(stream?.url).toBe(streamUrl);
  });

  it("keeps a recent-query permission state through pause/resume and recovers after filters change", async () => {
    const recentUrls: string[] = [];
    const permissionMessage = "You do not have permission to view structured logs.";
    register(stubApi({
      getJson: async url => {
        if (url.endsWith("/sources"))
          return [];

        if (url.includes("/recent")) {
          recentUrls.push(url);
          if (recentUrls.length === 1)
            throw new Error("Status code '403'");
          return [];
        }

        throw new Error(`Unexpected structured logs request: ${url}`);
      }
    }));
    const { container } = await renderPanel(StructuredLogsPage);
    await flushPromises();

    expect(recentUrls).toHaveLength(1);
    expect(recentUrls[0]).toContain("minLevel=Information");
    expect(container.querySelector(".structured-logs-empty")?.textContent).toBe(permissionMessage);

    const originalStream = StubEventSource.instances.at(-1);
    expect(originalStream).toBeDefined();
    expect(StubEventSource.instances).toEqual([originalStream]);

    clickButton(container, "Pause");
    expect(container.querySelector(".structured-logs-empty")?.textContent).toBe(permissionMessage);

    expect(container.querySelector('button[aria-pressed="true"]')?.textContent).toBe("Pause");
    clickButton(container, "Pause");
    expect(container.querySelector(".structured-logs-empty")?.textContent).toBe(permissionMessage);

    await changeControlValue(container, "Minimum log level", "Warning");
    await flushPromises();

    expect(recentUrls).toHaveLength(2);
    expect(recentUrls[1]).toContain("minLevel=Warning");
    expect(originalStream?.readyState).toBe(StubEventSource.CLOSED);

    const replacementStream = StubEventSource.instances.at(-1);
    expect(replacementStream).not.toBe(originalStream);
    expect(StubEventSource.instances).toEqual([originalStream, replacementStream]);
    expect(replacementStream?.url).toBe("https://backend.example/_elsa/studio/diagnostics/structured-logs/stream?minLevel=Warning");

    flushSync(() => replacementStream?.onopen?.call(replacementStream, new Event("open")));
    await flushPromises();

    expect(container.querySelector(".structured-logs-status")?.classList.contains("live")).toBe(true);
    expect(container.querySelector(".structured-logs-empty")?.textContent).toContain("No logs match these filters.");
    expect(container.querySelector(".structured-logs-empty button")?.textContent).toBe("Reset filters");
    expect(container.textContent).not.toContain(permissionMessage);
  });
});

function stubApi(options?: {
  baseUrl?: string;
  anonymous?: boolean;
  requestResponse?: (url:string,init?:RequestInit)=>Promise<Response>;
  getJson?: (url: string, init?: RequestInit) => Promise<unknown>;
}) {
  return {
    backend: {
      baseUrl: options?.baseUrl ?? "https://backend.example/",
      ...(!options?.anonymous ? {accessTokenFactory:async()=>"test-interactive-session"} : {}),
      http: { getJson: options?.getJson ?? (async () => []), requestResponse:options?.requestResponse }
    },
    navigation: registry(),
    routes: registry(),
    panels: registry()
  } as unknown as ElsaStudioModuleApi & {
    navigation: ReturnType<typeof registry>;
    routes: ReturnType<typeof registry>;
    panels: ReturnType<typeof registry>;
  };
}

async function renderPanel(component: React.ComponentType = StructuredLogsPanel) {
  const container = document.createElement("div");
  document.body.appendChild(container);
  const root = createRoot(container);
  let mounted = true;

  const unmount = async () => {
    if (!mounted)
      return;

    mounted = false;
    try {
      flushSync(() => root.unmount());
    } finally {
      container.remove();
      renderedPanelCleanups.delete(unmount);
    }
    await flushPromises();
  };

  renderedPanelCleanups.add(unmount);

  try {
    flushSync(() => {
      root.render(React.createElement(component));
    });
    await flushPromises();
  } catch (error) {
    await unmount();
    throw error;
  }

  return {
    container,
    unmount
  };
}

function findField(container: HTMLElement, label: string) {
  const text = [...container.querySelectorAll("label")].find(candidate => candidate.textContent === label);
  return text?.control as HTMLInputElement | HTMLSelectElement | null | undefined;
}

async function changeControlValue(container: HTMLElement, label: string, value: string) {
  const control = findField(container, label);
  if (!control)
    throw new Error(`Expected to find the ${label} filter.`);

  const setter = Object.getOwnPropertyDescriptor(Object.getPrototypeOf(control), "value")?.set;
  if (!setter)
    throw new Error(`Expected ${label} to expose a value setter.`);

  flushSync(() => {
    setter.call(control, value);
    control.dispatchEvent(new Event(control instanceof HTMLSelectElement ? "change" : "input", { bubbles: true }));
  });
  await flushPromises();
}

function clickButton(container: HTMLElement, label: string) {
  const button = [...container.querySelectorAll("button")].find(candidate => candidate.textContent === label);
  if (!button)
    throw new Error(`Expected to find the ${label} button.`);

  flushSync(() => button.click());
}

async function flushPromises() {
  await Promise.resolve();
  await Promise.resolve();
  await new Promise(resolve => setTimeout(resolve, 0));
}

class StubEventSource extends EventTarget {
  static readonly CONNECTING = 0;
  static readonly OPEN = 1;
  static readonly CLOSED = 2;
  readonly CONNECTING = 0;
  readonly OPEN = 1;
  readonly CLOSED = 2;
  onerror: ((this: StubEventSource, ev: Event) => unknown) | null = null;
  onmessage: ((this: StubEventSource, ev: MessageEvent) => unknown) | null = null;
  onopen: ((this: StubEventSource, ev: Event) => unknown) | null = null;
  readyState = StubEventSource.OPEN;
  static instances: StubEventSource[] = [];
  url: string;
  initOptions: EventSourceInit | undefined;
  withCredentials: boolean;

  constructor(url: string | URL, initOptions?: EventSourceInit) {
    super();
    this.url = String(url);
    this.initOptions = initOptions;
    this.withCredentials = initOptions?.withCredentials ?? false;
    StubEventSource.instances.push(this);
  }

  close() {
    this.readyState = StubEventSource.CLOSED;
  }
}

function restoreProperty(target: object, property: PropertyKey, descriptor: PropertyDescriptor | undefined) {
  if (descriptor)
    Object.defineProperty(target, property, descriptor);
  else
    Reflect.deleteProperty(target, property);
}

function registry() {
  const items: unknown[] = [];
  return {
    items,
    add(item: unknown) {
      items.push(item);
    },
    list() {
      return items;
    }
  };
}

function wireEntry(sequence: number, message = `line ${sequence}`) {
  return {
    sequence,
    timestamp: new Date(sequence).toISOString(),
    level: "Information",
    category: "Elsa.Test",
    message
  };
}

function entry(sequence: number, message = `line ${sequence}`): StructuredLogEntry {
  return {
    id: `line-${sequence}`,
    sequence,
    timestamp: new Date(sequence).toISOString(),
    level: "Information",
    category: "Elsa.Test",
    eventId: null,
    eventName: null,
    message,
    messageTemplate: null,
    properties: [],
    scopes: [],
    exception: null,
    sourceId: null,
    raw: { sequence, message }
  };
}
