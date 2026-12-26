import { Activity } from "react";
import { flushSync } from "react-dom";
import { createRoot } from "react-dom/client";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { createEndpointContext } from "@elsa-workflows/studio-sdk";
import { WorkflowTagsRoute } from "../WorkflowTagsPage";
import { describe, expect, it, vi } from "vitest";
import { button, click, field, fill, pagedDefinitionCapabilities, renderWorkflowRoute, response, waitForText } from "../../definitions/__tests__/workflowDefinitionTestHelpers";
import type { WorkflowTag } from "../../definitions/workflowOrganizationApi";

const tag: WorkflowTag = { id: "region", name: "Region", description: "Geographical area", mode: "controlled", cardinality: "single", revision: "1", deprecated: false, values: [{ id: "eu", name: "Europe" }] };
const retired: WorkflowTag = { ...tag, id: "old", name: "Legacy", deprecated: true };
function capabilities() {
  const caps = pagedDefinitionCapabilities();
  caps.capabilities[0].links.push({ rel: "workflow-tags", href: "tags" }, { rel: "workflow-tag", href: "tags/{tagId}", templated: true });
  return caps;
}
function fixture(options: { denied?: boolean; fail?: boolean; deferred?: Promise<Response>; searchResult?: WorkflowTag[] } = {}) {
  const reads: string[] = [];
  const fetcher = vi.fn(async (input: RequestInfo | URL) => {
    const url = new URL(String(input)); reads.push(url.pathname + url.search);
    if (options.fail) throw new Error("Catalog offline");
    if (url.pathname === "/tags/region") return options.deferred ?? response(tag);
    if (url.pathname === "/tags") return response({ items: url.searchParams.has("search") ? options.searchResult ?? [] : url.searchParams.has("continuationToken") ? [retired] : [tag], permissions: { canManageTags: !options.denied }, nextContinuationToken: url.searchParams.has("search") || url.searchParams.has("continuationToken") ? null : "next-page" });
    throw new Error(`Unexpected request ${url}`);
  });
  return { fetcher, reads };
}

describe("workflow tag pages", () => {
  it("opens a tag from the collection at its edit URL and returns to the collection", async () => {
    const { fetcher, reads } = fixture();
    const { container } = await renderWorkflowRoute("/workflows/tags", fetcher, capabilities(), { followNavigation: true });
    await waitForText(container, "Region");
    const collectionBreadcrumbs = container.querySelector<HTMLElement>('nav[aria-label="Breadcrumb"]')!;
    expect(Array.from(collectionBreadcrumbs.querySelectorAll("a")).map(link => link.textContent)).toEqual(["Definitions"]);
    expect(collectionBreadcrumbs.querySelector('[aria-current="page"]')?.textContent).toBe("Workflow tags");
    expect(container.querySelector('[role="dialog"]')).toBeNull();
    await click(container.querySelector('a[href="/workflows/tags/region"]'));
    await waitForText(container, "Details");
    expect(window.location.pathname).toBe("/workflows/tags/region");
    expect(field(container, "Name")?.value).toBe("Region");
    const editBreadcrumbs = container.querySelector<HTMLElement>('nav[aria-label="Breadcrumb"]')!;
    expect(Array.from(editBreadcrumbs.querySelectorAll("a")).map(link => link.textContent)).toEqual(["Definitions", "Workflow tags"]);
    expect(editBreadcrumbs.querySelector('[aria-current="page"]')?.textContent).toBe("Region");
    expect(reads).toContain("/tags/region");
    await click(editBreadcrumbs.querySelector('a[href="/workflows/tags"]'));
    await waitForText(container, "Region");
    expect(window.location.pathname).toBe("/workflows/tags");
    await click(button(container, "New tag"));
    await waitForText(container, "Details");
    expect(window.location.pathname).toBe("/workflows/tags/new");
    expect(field(container, "Name")?.value).toBe("");
    expect(container.querySelector('nav[aria-label="Breadcrumb"] [aria-current="page"]')?.textContent).toBe("New workflow tag");
  });

  it("tells a user who may not manage tags why an empty list has no way to create one", async () => {
    const { container } = await renderWorkflowRoute("/workflows/tags", vi.fn(async () => response({ items: [], permissions: {} })), capabilities());
    await waitForText(container, "Creating a tag requires permission to manage tags.");
    expect(button(container, "New tag")).toBeNull();
  });

  it("loads continuation pages including retired tags and searches on the server", async () => {
    const { fetcher, reads } = fixture();
    const { container } = await renderWorkflowRoute("/workflows/tags", fetcher, capabilities());
    await waitForText(container, "1 tag loaded");
    await click(button(container, "Load more"));
    await waitForText(container, "2 tags");
    expect(container.textContent).toContain("Retired");
    expect(reads).toContain("/tags?pageSize=100&continuationToken=next-page");
    await fill(container.querySelector('[aria-label="Search tags"]'), "missing");
    await waitForText(container, "No tags match your search");
    expect(container.querySelectorAll("tbody tr")).toHaveLength(0);
    expect(reads).toContain("/tags?pageSize=100&search=missing");
  });

  it("keeps the search on the way to a tag and back, until the menu opens the whole list", async () => {
    const { fetcher } = fixture({ searchResult: [tag] });
    const { container } = await renderWorkflowRoute("/workflows/tags", fetcher, capabilities(), { followNavigation: true });
    const search = () => container.querySelector<HTMLInputElement>('[aria-label="Search tags"]')!;
    const breadcrumb = () => container.querySelector('nav[aria-label="Breadcrumb"] a[href^="/workflows/tags"]');
    await waitForText(container, "1 tag loaded");
    await fill(search(), "R & D");
    await click(container.querySelector('a[href="/workflows/tags/region"]'));
    await waitForText(container, "Details");
    await click(breadcrumb());
    await waitForText(container, "Region");
    expect(search().value).toBe("R & D");
    await click(button(container, "New tag"));
    await waitForText(container, "Details");
    await click(breadcrumb());
    await waitForText(container, "Region");
    expect(search().value).toBe("R & D");

    window.history.pushState({}, "", "/workflows/tags");
    window.dispatchEvent(new PopStateEvent("popstate"));
    await vi.waitFor(() => expect(search().value).toBe(""));
  });

  for (const path of ["/workflows/tags/new", "/workflows/tags/region"]) it(`denies direct mutation navigation to ${path}`, async () => {
    const { fetcher, reads } = fixture({ denied: true });
    const { container } = await renderWorkflowRoute(path, fetcher, capabilities());
    await waitForText(container, "You don't have permission to manage tags.");
    expect(container.querySelector("input")).toBeNull();
    expect(reads).not.toContain("/tags/region");
  });

  it("offers retry after an initial load failure", async () => {
    const options = { fail: true };
    const { fetcher } = fixture(options);
    const { container } = await renderWorkflowRoute("/workflows/tags", fetcher, capabilities());
    await waitForText(container, "Tags could not be loaded");
    options.fail = false;
    await click(button(container, "Try again"));
    await waitForText(container, "Region");
  });

  it("lists tags without a way to change them for a reader", async () => {
    const { fetcher } = fixture({ denied: true });
    const { container } = await renderWorkflowRoute("/workflows/tags", fetcher, capabilities());
    await waitForText(container, "Region");
    expect(button(container, "New tag")).toBeNull();
    expect(container.querySelector("tbody a, tbody tr[tabindex]")).toBeNull();
  });

  it("discards an old tag detail after navigating to the create page", async () => {
    let resolve!: (value: Response) => void;
    const { fetcher, reads } = fixture({ deferred: new Promise<Response>(done => { resolve = done; }) });
    const { container } = await renderWorkflowRoute("/workflows/tags/region", fetcher, capabilities(), { followNavigation: true });
    await vi.waitFor(() => expect(reads).toContain("/tags/region"));
    window.history.pushState({}, "", "/workflows/tags/new");
    window.dispatchEvent(new PopStateEvent("popstate"));
    await waitForText(container, "Details");
    resolve(response(tag));
    await new Promise(done => setTimeout(done, 20));
    expect(field(container, "Name")?.value).toBe("");
  });
  it("retains unsaved tag fields when a workspace tab is restored offline", async () => {
    const options = { fail: false };
    const { fetcher } = fixture(options);
    vi.stubGlobal("fetch", (input: RequestInfo | URL) => String(input).includes("/capabilities") ? Promise.resolve(response(capabilities())) : fetcher(input));
    window.history.replaceState({}, "", "/workflows/tags/region");
    const context = createEndpointContext("https://server.example/");
    const container = document.createElement("div"); document.body.append(container);
    const root = createRoot(container);
    const render = (mode: "visible" | "hidden") => flushSync(() => root.render(<Activity mode={mode}><WorkflowTagsRoute context={context} view="edit" navigate={() => undefined} /></Activity>));
    try {
      render("visible");
      await waitForText(container, "Details");
      await fill(field(container, "Name"), "Unsaved region");
      render("hidden");
      await new Promise(done => setTimeout(done, 20));
      options.fail = true;
      render("visible");
      await waitForText(container, "The tag could not be loaded. Catalog offline");
      expect(field(container, "Name")?.value).toBe("Unsaved region");
    } finally { flushSync(() => root.unmount()); container.remove(); }
  });

  it("shows the search result after its workspace tab was hidden during the search", async () => {
    const { fetcher } = fixture();
    let resolve!: (value: Response) => void;
    const searchResult = new Promise<Response>(done => { resolve = done; });
    vi.stubGlobal("fetch", (input: RequestInfo | URL) => String(input).includes("/capabilities") ? Promise.resolve(response(capabilities())) : String(input).includes("search=missing") ? searchResult.then(result => result.clone()) : fetcher(input));
    window.history.replaceState({}, "", "/workflows/tags");
    const context = createEndpointContext("https://server.example/");
    const queryClient = new QueryClient();
    const container = document.createElement("div"); document.body.append(container);
    const root = createRoot(container);
    const render = (mode: "visible" | "hidden") => flushSync(() => root.render(<QueryClientProvider client={queryClient}><Activity mode={mode}><WorkflowTagsRoute context={context} view="list" navigate={() => undefined} /></Activity></QueryClientProvider>));
    try {
      render("visible");
      await waitForText(container, "Region");
      await fill(container.querySelector('[aria-label="Search tags"]'), "missing");
      render("hidden");
      await new Promise(done => setTimeout(done, 20));
      resolve(response({ items: [], permissions: { canManageTags: true } }));
      await new Promise(done => setTimeout(done, 20));
      render("visible");
      await waitForText(container, "No tags match your search");
    } finally { flushSync(() => root.unmount()); container.remove(); }
  });
});
