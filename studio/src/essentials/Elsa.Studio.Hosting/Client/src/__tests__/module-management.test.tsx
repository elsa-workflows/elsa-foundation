import React from "react";
import { flushSync } from "react-dom";
import { createRoot } from "react-dom/client";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { createStudioRegistry } from "../app/registry";
import { ModulesPage } from "../app/modules/ModulesPage";
import { PackageFeedsPage } from "../app/modules/PackageFeedsPage";
import type { CleanupReport } from "../app/modules/moduleManagementApi";
import { AuthContext } from "../auth/AuthContext";
import type { AuthContextValue } from "../auth/types";
import { createEndpointContext, createHttpClient } from "../sdk";
import { withQueryClient } from "./queryTestUtils";

const studioPath = "/_elsa/module-management";
const bridgePath = "/_elsa/studio/backend-management/registry";
const unmounts: (() => void)[] = [];
let answers: Record<string, () => Response | Promise<Response>>;
let requests: { method: string; path: string; body: unknown }[];

beforeEach(() => {
  requests = [];
  answers = {
    [`GET ${studioPath}/registry`]: () => Response.json(studioRegistry()),
    [`GET ${bridgePath}`]: () => Response.json({ status: "available", detail: "", registry: serverRegistry() })
  };
});
afterEach(() => {
  unmounts.splice(0).forEach(unmount => unmount());
  window.history.replaceState({}, "", "/");
});

describe("modules", () => {
  it("lists the server's modules first, and Studio's in their own view", async () => {
    const page = await open("/settings/modules");
    expect(page.rows()).toEqual(["Acme.Activities Loaded, with problems 1.2.3 Acme feed", "Elsa.Workbench Loaded — Built in"]);

    await page.click("Studio");
    expect(window.location.search).toBe("?host=studio");
    expect(page.rows()).toEqual(["Acme.Orphan Loaded, with problems 3.0.0 Studio feed", "Secrets Available 2.0.0 Studio feed", "Workflows Disabled 1.0.0 Built in"]);
  });

  it("narrows the list by name, ID and source", async () => {
    const page = await open("/settings/modules?host=studio");
    await page.fill("Search modules", "elsa.studio.sec");
    expect(page.rows()).toHaveLength(1);
    await page.click("Server");
    expect(window.location.search).toBe("?host=server&search=elsa.studio.sec");
    await page.click("Studio");
    expect(page.rows()).toHaveLength(1);
    await page.fill("Search modules", "");
    await page.select("Source", "Built in");
    expect(page.rows()).toEqual(["Workflows Disabled 1.0.0 Built in"]);
  });

  it("opens a module at its own address, with its problems, contents and package", async () => {
    const page = await open("/settings/modules");
    await page.click("Acme.Activities");
    expect(window.location.pathname).toBe("/settings/modules/server/Acme.Activities%401.2.3");
    const text = page.text();
    for (const expected of ["Package manifest not found.", "Send mail", "Enabled", "Acme.Core", "[1.0.0, )", "/packages/acme"]) expect(text).toContain(expected);
  });

  it("doesn't call Studio's note that it accepted a module a problem", async () => {
    const page = await open("/settings/modules/studio/Elsa.Studio.Secrets");
    expect(page.text()).toContain("Secrets");
    expect(page.text()).not.toContain("Problems");
  });

  it("tells why a module is disabled without calling it a problem", async () => {
    const page = await open("/settings/modules/studio/Elsa.Studio.Workflows");
    expect(page.text()).toContain("Why it is disabledIts feature 'WorkflowsStudio' is not enabled.");
    expect(page.text()).not.toContain("Problems");
  });

  it("explains on the module itself that its package could not be read", async () => {
    const page = await open("/settings/modules/studio/Acme.Orphan");
    expect(page.text()).toContain("Studio could not read what is in this package.");
    expect(page.text()).not.toContain("Metadata-unavailable");
  });

  it("says that a module at an old address is gone", async () => {
    const page = await open("/settings/modules/server/Acme.Gone%401.0.0");
    expect(page.text()).toContain("This module is no longer installed");
    expect(page.button("Try again")).toBeUndefined();
  });

  it.each([
    ["unreachable", "Studio can't reach the server."],
    ["unauthorized", "The server refused Studio's management key."],
    ["degraded", "The server did not answer as expected."]
  ])("explains once that the server is %s, and offers to try again", async (status, words) => {
    answers[`GET ${bridgePath}`] = () => Response.json({ status, detail: "Bridge internals", registry: null });
    const page = await open("/settings/modules");
    expect(page.text().split(words)).toHaveLength(2);
    expect(page.text()).not.toContain("Bridge internals");

    answers[`GET ${bridgePath}`] = () => Response.json({ status: "available", registry: serverRegistry() });
    await page.click("Try again");
    expect(page.rows()).toHaveLength(2);
  });

  it("explains a server that was never connected as a setup, not as an error", async () => {
    answers[`GET ${bridgePath}`] = () => Response.json({ status: "unconfigured", detail: "", registry: null });
    const page = await open("/settings/modules");
    expect(page.text()).toContain("The server is not connected");
    expect(page.container.querySelector("[role='alert']")).toBeNull();
    expect(page.container.querySelector(".studio-code-chip")?.textContent).toContain("Studio:BackendModuleManagementApiKey");
    const tabs = [...page.container.querySelectorAll<HTMLButtonElement>('[role="tablist"] [role="tab"]')];
    expect(tabs.map(tab => tab.textContent?.trim())).toEqual(["Studio", "Server"]);
    expect(tabs[1].getAttribute("aria-selected")).toBe("true");
  });

  it("renders Studio | Server underline tabs consistently on Package feeds", async () => {
    const page = await open("/settings/package-feeds");
    const tabs = [...page.container.querySelectorAll<HTMLButtonElement>('[role="tablist"] [role="tab"]')];
    expect(tabs.map(tab => tab.textContent?.trim())).toEqual(["Studio", "Server"]);
    expect(tabs[1].getAttribute("aria-selected")).toBe("true");
  });

  it("keeps the list after a failed refresh, but not after the user lost access", async () => {
    const page = await open("/settings/modules?host=studio");
    answers[`GET ${studioPath}/registry`] = () => new Response("", { status: 500 });
    await page.click("Refresh modules");
    expect(page.rows()).toHaveLength(3);
    expect(page.text()).toContain("Modules could not be loaded. Studio did not answer as expected.");

    answers[`GET ${studioPath}/registry`] = () => new Response("", { status: 403 });
    await page.click("Try again");
    expect(page.container.querySelectorAll("tbody tr")).toHaveLength(0);
    expect(page.text()).toContain("You don't have permission to see them.");
  });
});

describe("package feeds", () => {
  const studioFeeds = "/settings/package-feeds?host=studio";

  it("only shows the server's feeds, and the rules of its own cleanup", async () => {
    const page = await open("/settings/package-feeds");
    expect(page.text()).toContain("Change them on the server itself.");
    expect(page.text()).toContain("Acme feed");
    expect(page.text()).toContain("The server keeps the last 3 versions of each package, and every version younger than 30 days.");
    for (const action of ["New feed", "Upload packages", "Preview cleanup", "Save"]) expect(page.button(action)).toBeUndefined();
  });

  it("shows a feed whose only pattern is an asterisk as a feed with all packages", async () => {
    const registry = await (await answers[`GET ${studioPath}/registry`]()).json();
    answers[`GET ${studioPath}/registry`] = () => Response.json({ ...registry, feeds: [{ ...feed("Local"), trust: "Trusted", includePatterns: ["*"] }] });
    const page = await open(studioFeeds);
    expect(page.rows()[0]).toContain("Local https://acme.example/index.json All Trusted");
    await page.click("Actions for Local");
    await page.click("Edit");
    expect(page.text()).not.toContain("Packages (required)");
  });

  it("keeps the keyboard focus on the host that the user switches to", async () => {
    const page = await open("/settings/package-feeds");
    await page.click("Studio");
    expect(document.activeElement?.textContent).toBe("Studio");
  });

  it("creates a feed with an online address or a folder", async () => {
    answers[`POST ${studioPath}/feeds`] = () => Response.json({ requiresRestart: true });
    const page = await open(studioFeeds);
    await page.click("New feed");
    await page.click("Create");
    expect(page.text()).toContain("Enter a name.");
    expect(page.text()).toContain("Enter an address or a folder.");

    await page.fill("Name (required)", "Nightly");
    await page.fill("Address (required)", "https://feeds.example/index.json");
    await page.click("Trust this feed. Studio installs packages only from feeds you trust.");
    await page.click("Create");
    expect(sent("POST", "/feeds")).toEqual([expect.objectContaining({
      name: "Nightly", serviceIndex: "https://feeds.example/index.json", directoryPath: null, trust: "Trusted", includeAll: true, includePatterns: ["*"]
    })]);
    expect(page.text()).toContain("Restart Studio to use the changed feeds.");
    // The dialog is a form of its own: it must not save the page around it.
    expect(sent("PUT", "/retention-policy")).toEqual([]);
  });

  it("takes the trust back when a feed gets another address, and keeps what the server refused", async () => {
    answers[`PUT ${studioPath}/feeds/Studio%20feed`] = () => Response.json({ error: "Feed 'Studio feed' is read-only." }, { status: 409 });
    const page = await open(studioFeeds);
    await page.click("Actions for Studio feed");
    await page.click("Edit");
    await page.fill("Address (required)", "/other");
    await page.click("Save", "[role='dialog']");
    expect(sent("PUT", "/feeds/Studio%20feed")).toEqual([expect.objectContaining({ serviceIndex: null, directoryPath: "/other", trust: "Untrusted", includePatterns: ["Acme.*"], includeAll: false })]);
    expect(page.text()).toContain("The feed could not be saved. Feed 'Studio feed' is read-only.");
    expect(page.field("Address (required)").value).toBe("/other");
  });

  it("deletes a feed only after the user agrees", async () => {
    answers[`DELETE ${studioPath}/feeds/Studio%20feed`] = () => Response.json({ requiresRestart: true });
    const confirm = vi.fn(async () => false);
    const page = await open(studioFeeds, { confirm });
    const remove = async () => { await page.click("Actions for Studio feed"); await page.click("Delete", "[role='menu']"); };
    await remove();
    expect(sent("DELETE", "/feeds/Studio%20feed")).toHaveLength(0);
    confirm.mockResolvedValue(true);
    await remove();
    expect(sent("DELETE", "/feeds/Studio%20feed")).toHaveLength(1);
  });

  it("does nothing when the user agrees after leaving the page", async () => {
    let agree!: (answer: boolean) => void;
    const page = await open(studioFeeds, { confirm: () => new Promise(resolve => { agree = resolve; }) });
    await page.click("Actions for Acme.Upload.1.0.0.nupkg");
    await page.click("Delete", "[role='menu']");
    await page.click("Server");
    agree(true);
    await settle();
    expect(requests.filter(request => request.method === "DELETE")).toEqual([]);
  });

  it("shows a deleted feed as gone, even when the feeds can't be read again", async () => {
    answers[`DELETE ${studioPath}/feeds/Studio%20feed`] = () => {
      answers[`GET ${studioPath}/registry`] = () => new Response("", { status: 500 });
      return Response.json({});
    };
    const page = await open(studioFeeds);
    await page.click("Actions for Studio feed");
    await page.click("Delete", "[role='menu']");
    expect(page.text()).toContain("No feeds yet.");
    expect(page.text()).toContain("Restart Studio to use the changed feeds.");
    expect(page.container.contains(document.activeElement)).toBe(true);
  });

  it.each(["api.nuget.org/v3/index.json", "localhost:5000/v3/index.json"])("asks for the scheme of %s, which would else be taken for a folder", async address => {
    const page = await open(studioFeeds);
    await page.click("New feed");
    await page.fill("Name (required)", "Nightly");
    await page.fill("Address (required)", address);
    await page.click("Create");
    expect(page.text()).toContain("Start an online address with https://");
    expect(sent("POST", "/feeds")).toEqual([]);
  });

  it.each([
    [new Response("", { status: 403 }), "You don't have permission to change packages."],
    [new Response("<html>", { status: 502 }), "Studio did not answer as expected."],
    [null, "Studio can't be reached."]
  ])("words a failure for the user (%#)", async (answer, words) => {
    answers[`POST ${studioPath}/reconcile`] = () => answer ?? Promise.reject(new TypeError("fetch failed"));
    const page = await open(studioFeeds);
    await page.click("Check for new packages");
    expect(page.text()).toContain(`Studio could not check for new packages. ${words}`);
  });

  it("doesn't call a check a success when a part of it failed", async () => {
    answers[`POST ${studioPath}/reconcile`] = () => Response.json({ reconcile: { outcome: "Completed", isDegraded: true, failedPackages: [] } });
    const page = await open(studioFeeds);
    await page.click("Check for new packages");
    expect(page.text()).toContain("Not every feed or package could be used.");
    expect(page.notify).not.toHaveBeenCalled();
  });

  it("names the packages that a check could not install", async () => {
    answers[`POST ${studioPath}/reconcile`] = () => Response.json({ reconcile: { outcome: "Completed", failedPackages: ["Acme.Broken"] } });
    const page = await open(studioFeeds);
    await page.click("Check for new packages");
    expect(page.text()).toContain("Studio could not check for new packages. These packages could not be installed: Acme.Broken.");
  });

  it("uploads packages, reads the list again and names the one that failed", async () => {
    answers[`POST ${studioPath}/packages/upload`] = vi.fn()
      .mockImplementationOnce(() => Response.json({ fileName: "One.nupkg" }))
      .mockImplementationOnce(() => Response.json({ error: "The uploaded file is not a valid .nupkg package." }, { status: 400 }));
    const page = await open(studioFeeds);
    const reads = () => requests.filter(request => request.path === `${studioPath}/registry`).length;
    const before = reads();
    await page.choose("One.nupkg", "Two.nupkg");
    expect(page.notify).toHaveBeenCalledWith({ level: "success", title: "1 package uploaded." });
    expect(page.text()).toContain("Not every package was uploaded. Two.nupkg: The uploaded file is not a valid .nupkg package.");
    expect(reads()).toBeGreaterThan(before);

    await page.choose("Notes.txt");
    expect(page.text()).toContain("“Notes.txt” could not be uploaded. Choose .nupkg files only.");
  });

  it("offers a user who may only look no way to change anything", async () => {
    const page = await open(studioFeeds, { permissions: ["module-management:read"] });
    expect(page.text()).toContain("Acme.Upload.1.0.0.nupkg");
    for (const action of ["New feed", "Check for new packages", "Upload packages", "Preview cleanup", "Save", "Actions for Studio feed"]) expect(page.button(action)).toBeUndefined();
  });

  describe("cleanup", () => {
    const keep = "Old versions to keep of each package";

    it("saves the number of versions with the page", async () => {
      let saved: number | null = 2;
      answers[`GET ${studioPath}/registry`] = () => Response.json({ ...studioRegistry(), retentionPolicy: { status: "Supported", keepNewestInactiveVersionsPerPackage: saved } });
      answers[`PUT ${studioPath}/retention-policy`] = () => { saved = null; return Response.json({}); };
      const page = await open(studioFeeds);
      await page.fill(keep, "some");
      await page.click("Save");
      expect(page.text()).toContain("Enter a whole number of versions, or nothing to keep them all.");
      expect(sent("PUT", "/retention-policy")).toEqual([]);

      await page.fill(keep, "");
      expect(page.text()).not.toContain("Enter a whole number");
      await page.click("Save");
      expect(sent("PUT", "/retention-policy")).toEqual([{ keepNewestInactiveVersionsPerPackage: null }]);
      expect(page.field(keep).value).toBe("");
      expect(page.text()).not.toContain("You have unsaved changes.");
      expect(page.button("Preview cleanup")!.getAttribute("aria-disabled")).toBe("true");
    });

    it("deletes only what the user saw in the preview and agreed to", async () => {
      const page = await open(studioFeeds);
      answers[`POST ${studioPath}/prune`] = () => Response.json(report());
      await page.click("Preview cleanup");
      expect(sent("POST", "/prune")).toEqual([{ dryRun: true }]);
      expect(page.text()).toContain("1 version can be deleted. Nothing is deleted yet.");

      answers[`POST ${studioPath}/prune`] = () => Response.json(report({ mode: "Execute", status: "Completed" }, "Deleted"));
      await page.click("Delete 1 version");
      const { rootLabel, rootIdentity, enrollmentEpoch, retention } = report();
      expect(sent("POST", "/prune")[1]).toEqual({ dryRun: false, confirmation: { rootLabel, rootIdentity, enrollmentEpoch, retention } });
      expect(page.text()).toContain("1 version deleted.");
      expect(page.button("Delete 1 version")).toBeUndefined();
      expect(document.activeElement?.getAttribute("aria-label")).toBe("Cleanup result");
    });

    it("tells how far a cleanup came that stopped", async () => {
      const page = await open(studioFeeds);
      answers[`POST ${studioPath}/prune`] = () => Response.json(report());
      await page.click("Preview cleanup");
      answers[`POST ${studioPath}/prune`] = () => Response.json(report({ mode: "Execute", status: "Failed" }, "Deleted"));
      await page.click("Delete 1 version");
      expect(page.text()).toContain("The cleanup stopped after it deleted 1 version. Preview it again to see what is left.");
    });

    it.each<Partial<CleanupReport>>([
      { inventoryComplete: false }, { enrollmentEpoch: null }, { rootIdentity: null },
      { protectionKnowledge: "Unknown", diagnostics: [{ code: "GraphUseUnknown", message: "" }] }
    ])("offers no deletion when Studio can't be sure what is in use: %j", async overrides => {
      answers[`POST ${studioPath}/prune`] = () => Response.json(report(overrides));
      const page = await open(studioFeeds);
      await page.click("Preview cleanup");
      expect(page.text()).toContain("Studio can't clean up safely");
      expect(page.button("Delete 1 version")).toBeUndefined();
    });

    it("says that an administrator must first set up cleanup", async () => {
      answers[`POST ${studioPath}/prune`] = () => Response.json(report({ protectionKnowledge: "Unknown", candidates: [], diagnostics: [{ code: "EnrollmentRequired", message: "EnrollmentRequired" }] }));
      const page = await open(studioFeeds);
      await page.click("Preview cleanup");
      expect(page.text()).toContain("Cleanup is not set up yet.");
    });

    it("can clean up after a process that stopped without ending its use of a package", async () => {
      answers[`POST ${studioPath}/prune`] = () => Response.json(report({ protectionKnowledge: "Unknown", diagnostics: [{ code: "StaleGraphUseRequiresRecovery", message: "" }] }));
      const page = await open(studioFeeds);
      await page.click("Preview cleanup");
      expect(page.button("Delete 1 version")).toBeDefined();
    });
  });
});

const sent = (method: string, path: string) => requests.filter(request => request.method === method && request.path === studioPath + path).map(request => request.body);

async function open(path: string, options: { confirm?: () => Promise<boolean>; permissions?: string[] } = {}) {
  window.history.replaceState({}, "", path);
  const http = createHttpClient("https://studio.example/", { fetch: async (input, init) => {
    const { pathname } = new URL(String(input));
    const method = init?.method ?? "GET";
    requests.push({ method, path: pathname, body: typeof init?.body === "string" ? JSON.parse(init.body) : undefined });
    return answers[`${method} ${pathname}`]?.() ?? new Response("", { status: 404 });
  } });
  const context = createEndpointContext("https://studio.example/");
  const notify = vi.fn();
  const registry = createStudioRegistry({ hostVersion: "1.0.0", sdkVersion: "1.0.0", ...context });
  const api = {
    ...registry, host: { ...registry.host, http }, notifications: { ...registry.notifications!, notify },
    dialogs: { ...registry.dialogs, confirm: options.confirm ?? (async () => true) }
  };
  const auth = options.permissions ? { session: { status: "authenticated", permissions: options.permissions } } as unknown as AuthContextValue : null;
  const Page = path.startsWith("/settings/modules") ? ModulesPage : PackageFeedsPage;
  function Host() {
    const [, render] = React.useReducer((count: number) => count + 1, 0);
    return <Page api={api} navigate={next => { window.history.replaceState({}, "", next); render(); }} />;
  }

  const container = document.createElement("div");
  document.body.append(container);
  const root = createRoot(container);
  flushSync(() => root.render(<AuthContext.Provider value={auth}>{withQueryClient(<Host />)}</AuthContext.Provider>));
  unmounts.push(() => { flushSync(() => root.unmount()); container.remove(); });
  await settle();

  // Menus and dialogs open outside the container.
  const nameOf = (element: Element) => element.getAttribute("aria-label") ?? element.textContent?.trim();
  const button = (name: string, within = "body") => [...document.querySelectorAll<HTMLElement>(`${within} :is(button, [role='menuitem'], label, a, tbody tr)`)]
    .find(element => nameOf(element) === name || (element.matches("tr") && element.querySelector("td, th")?.textContent === name));
  const field = (label: string) => {
    const byLabel = document.querySelector<HTMLInputElement>(`[aria-label="${label}"]`);
    return byLabel ?? document.getElementById([...document.querySelectorAll("label")].find(item => item.textContent === label)!.htmlFor) as HTMLInputElement;
  };
  const change = async (element: HTMLInputElement | HTMLSelectElement, value: string, event: string) => {
    Object.getOwnPropertyDescriptor(Object.getPrototypeOf(element), "value")!.set!.call(element, value);
    flushSync(() => { element.dispatchEvent(new Event(event, { bubbles: true })); });
    await settle();
  };
  return {
    container, notify, button, field,
    text: () => document.body.textContent!,
    rows: () => [...container.querySelectorAll("tbody tr")].map(row => [...row.children].map(cell => cell.textContent).join(" ")),
    fill: (label: string, value: string) => change(field(label), value, "input"),
    select: (label: string, value: string) => change(field(label), value, "change"),
    async click(name: string, within?: string) {
      const target = button(name, within);
      if (!target) throw new Error(`No "${name}" to click.`);
      flushSync(() => target.click());
      await settle();
    },
    async choose(...names: string[]) {
      const input = field("Package files");
      Object.defineProperty(input, "files", { configurable: true, value: names.map(name => new File(["x"], name)) });
      flushSync(() => { input.dispatchEvent(new Event("change", { bubbles: true })); });
      await settle();
    }
  };
}

async function settle() {
  for (let i = 0; i < 6; i++) await new Promise(resolve => setTimeout(resolve, 0));
}

function report(overrides: Partial<CleanupReport> = {}, physicalOutcome: string | null = null): CleanupReport {
  return {
    mode: "Preview", status: "Preview", rootLabel: "default", rootIdentity: { volume: "v", file: "f" }, enrollmentEpoch: 7,
    retention: { keepNewestInactiveVersionsPerPackage: 1 }, protectionKnowledge: "Known", inventoryComplete: true, diagnostics: [], inventoryIssues: [],
    candidates: [
      { install: { packageId: "Acme.Widget", version: "1.0.0" }, classification: "Eligible", reasons: [], physicalOutcome },
      { install: { packageId: "Acme.Widget", version: "2.0.0" }, classification: "Retained", reasons: ["Active"], physicalOutcome: null }
    ],
    ...overrides
  };
}

const feed = (name: string) => ({ name, serviceIndex: "https://acme.example/index.json", directoryPath: null, includeAll: false, includePatterns: ["Acme.*"], directory: { watch: true, debounceWindow: "00:00:01" } });

/** As Elsa.Studio.Hosting.Nuplane answers. */
function studioRegistry() {
  const module = { surface: "Studio", runtime: "Acme.Studio", scope: "frontend", sourceKind: "static-web-asset", compatibility: "compatible", packageId: null, packageVersion: null, contributions: [], manifest: { entry: "/module.js", styles: [], capabilities: [] } };
  const installed = { feedName: "Studio feed", sourceName: "", installPath: "/packages", manifest: null, dependencies: [] };
  return {
    host: { id: "studio", displayName: "Studio", runtime: "Acme.Studio", contentRootPath: "/studio" }, generatedAt: "2026-01-01T00:00:00Z",
    modules: [
      { ...module, id: "Elsa.Studio.Workflows", displayName: "Workflows", version: "1.0.0", status: "disabled", diagnostics: [{ source: "Elsa.Studio.Workflows", status: "disabled", reason: "Its feature 'WorkflowsStudio' is not enabled." }] },
      { ...module, id: "Elsa.Studio.Secrets", displayName: "Secrets", version: "2.0.0", status: "available", diagnostics: [{ source: "Elsa.Studio.Secrets", status: "available", reason: "Module manifest accepted." }] }
    ],
    packages: [{ ...installed, id: "elsa.studio.secrets", version: "2.0.0" }, { ...installed, id: "Acme.Orphan", version: "3.0.0" }],
    dropFolderPackages: [{ fileName: "Acme.Upload.1.0.0.nupkg", path: "/drop/Acme.Upload.1.0.0.nupkg", size: 4096, lastWriteTimeUtc: "2026-01-01T00:00:00Z" }],
    feeds: [{ ...feed("Studio feed"), trust: "Trusted" }],
    retentionPolicy: { keepNewestInactiveVersionsPerPackage: 1, status: "Supported" },
    capabilities: { canUploadPackages: true, canManageFeeds: true, canReconcile: true, canPrunePackages: true, feedChangesRequireRestart: true, canManageRetentionPolicy: true },
    diagnostics: [{ source: "Acme.Orphan", status: "metadata-unavailable", reason: "ArchiveCorrupt" }]
  };
}

/** As Elsa.Modularity.Api answers. */
function serverRegistry() {
  return {
    host: { id: "server", displayName: "Server", runtime: "Elsa.Workbench", contentRootPath: "/server" }, generatedAt: "2026-01-01T00:00:00Z",
    modules: [
      { id: "Elsa.Workbench", displayName: "Elsa.Workbench", packageId: "Elsa.Workbench", version: "", sourceKind: "server", feedName: "", sourceName: "", installPath: "", status: "loaded", compatibility: "compatible", manifest: null, dependencies: [], features: [], diagnostics: [] },
      { id: "Acme.Activities@1.2.3", displayName: "Acme.Activities", packageId: "Acme.Activities", version: "1.2.3", sourceKind: "package", feedName: "acme", sourceName: "Acme feed", installPath: "/packages/acme", status: "loaded", compatibility: "warning", manifest: null,
        dependencies: [{ id: "Acme.Core", versionRange: "[1.0.0, )", group: "net10.0", source: "nuspec" }],
        features: [{ id: "SendMail", displayName: "Send mail", enabled: true, diagnostics: [] }],
        diagnostics: [{ source: "Acme.Activities", status: "warning", reason: "Package manifest not found." }] }
    ],
    dropFolderPackages: [], feeds: [feed("Acme feed")],
    retentionPolicy: { retainLastNVersions: 3, retainYoungerThanDays: 30, mode: "Automatic", protectLastKnownGood: true },
    capabilities: { canUploadPackages: true, canManageFeeds: true, canReconcile: true, canPrunePackages: true, feedChangesRequireRestart: true },
    diagnostics: []
  };
}
