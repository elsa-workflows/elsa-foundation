import { flushSync } from "react-dom";
import { createRoot, type Root } from "react-dom/client";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import type { StudioEndpointContext } from "@elsa-workflows/studio-sdk";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { ActivityVersionDownload } from "../ActivityVersionDownload";
import { clearApiCapabilityCache } from "../../shared/capabilities";
import { setNotifications } from "../../shared/notifications";

const versionId = "elsa.user.greet@1.0.0";
// A number JavaScript cannot hold exactly.
const catalog = '[{"activityTypeKey":"elsa.user.greet","version":"1.0.0","default":9007199254740993}]';
const objectUrlApi = URL as unknown as { createObjectURL?: (blob: Blob) => string; revokeObjectURL?: (url: string) => void };
let saved: { name: string; blob: Blob }[] = [];
let root: Root;
let container: HTMLElement;

beforeEach(() => {
  saved = [];
  let blob: Blob;
  objectUrlApi.createObjectURL = value => { blob = value; return "blob:1"; };
  objectUrlApi.revokeObjectURL = () => undefined;
  vi.spyOn(HTMLAnchorElement.prototype, "click").mockImplementation(function click(this: HTMLAnchorElement) {
    saved.push({ name: this.download, blob });
  });
  container = document.body.appendChild(document.createElement("div"));
  root = createRoot(container);
});

afterEach(() => {
  flushSync(() => root.unmount());
  container.remove();
  vi.restoreAllMocks();
  delete objectUrlApi.createObjectURL;
  delete objectUrlApi.revokeObjectURL;
  clearApiCapabilityCache();
  setNotifications(undefined);
});

describe("ActivityVersionDownload", () => {
  it("saves exactly what the server exports under the version's name and says so", async () => {
    const notify = vi.fn();
    setNotifications({ notify, track: work => work });
    render(async () => new Response(catalog));

    await clickDownload();

    await vi.waitFor(() => expect(saved).toHaveLength(1));
    expect(saved[0].name).toBe("elsa.user.greet-1.0.0.json");
    expect(await readText(saved[0].blob)).toBe(catalog);
    await vi.waitFor(() => expect(notify).toHaveBeenCalledWith({ level: "success", title: "Downloaded elsa.user.greet-1.0.0.json" }));
  });

  it("keeps focus on the button and starts one download at a time", async () => {
    let finish = (_: Response) => {};
    const { requestResponse } = render(() => new Promise(resolve => { finish = resolve; }));

    const button = await downloadButton();
    button.focus();
    flushSync(() => button.click());
    await vi.waitFor(() => expect(button.getAttribute("aria-disabled")).toBe("true"));
    flushSync(() => button.click());

    expect(document.activeElement).toBe(button);
    expect(button.disabled).toBe(false);
    finish(new Response(catalog));
    await vi.waitFor(() => expect(saved).toHaveLength(1));
    expect(requestResponse).toHaveBeenCalledTimes(1);
  });

  it("shows why the server refused and saves nothing", async () => {
    render(async () => new Response(JSON.stringify({ detail: "'elsa.user.greet' 1.0.0 is revoked, so it cannot be taken to another host." }),
      { status: 409, headers: { "Content-Type": "application/problem+json" } }));

    await clickDownload();

    await vi.waitFor(() => expect(container.querySelector("[role='alert']")?.textContent).toContain("is revoked"));
    expect(saved).toHaveLength(0);
  });

  it("explains a failure that has no reason of its own", async () => {
    render(async () => { throw new TypeError("Failed to fetch"); });

    await clickDownload();

    await vi.waitFor(() => expect(container.querySelector("[role='alert']")?.textContent)
      .toBe("Nothing was downloaded. The server did not answer as expected. Try again."));
  });

  it("offers nothing on a host without the export", async () => {
    const { getJson } = render(async () => new Response(catalog), []);

    await vi.waitFor(() => expect(getJson).toHaveBeenCalled());
    await new Promise(resolve => setTimeout(resolve));
    expect(container.querySelector("button")).toBeNull();
  });
});

function render(
  exportVersion: () => Promise<Response>,
  links = [{ rel: "activity-version-export", href: "design/activities/versions/{versionId}/export", templated: true }]
) {
  const getJson = vi.fn(async (url: string) => {
    if (url === "/capabilities") return { capabilities: [{ id: "elsa.api.activity-design", contractVersion: "1", links }] };
    throw new Error(`Unexpected GET ${url}`);
  });
  const requestResponse = vi.fn(async (url: string) => {
    if (url === "/design/activities/versions/elsa.user.greet%401.0.0/export") return exportVersion();
    throw new Error(`Unexpected request ${url}`);
  });
  const context = { baseUrl: "", http: { getJson, requestResponse } } as unknown as StudioEndpointContext;
  flushSync(() => root.render(
    <QueryClientProvider client={new QueryClient()}><ActivityVersionDownload context={context} versionId={versionId} /></QueryClientProvider>
  ));
  return { getJson, requestResponse };
}

function downloadButton() {
  return vi.waitFor(() => {
    const found = container.querySelector("button");
    expect(found?.textContent).toBe("Download for another host");
    return found!;
  });
}

async function clickDownload() {
  const button = await downloadButton();
  flushSync(() => button.click());
}

function readText(blob: Blob) {
  return new Promise<string>(resolve => {
    const reader = new FileReader();
    reader.onload = () => resolve(reader.result as string);
    reader.readAsText(blob);
  });
}
