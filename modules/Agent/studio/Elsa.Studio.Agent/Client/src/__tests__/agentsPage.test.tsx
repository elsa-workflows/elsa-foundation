import React from "react";
import { flushSync } from "react-dom";
import { createRoot } from "react-dom/client";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { afterEach, describe, expect, it, vi } from "vitest";
import { StudioHttpError, type AuthSession, type StudioEndpointContext } from "@elsa-workflows/studio-sdk";

// The signed-in session the page reads to decide whether to offer creation; undefined is a host without sign-in.
const auth = vi.hoisted(() => ({ session: undefined as undefined | { status: string; permissions: string[] } }));
vi.mock("@elsa-workflows/studio-sdk", async original => {
  const sdk = await original<typeof import("@elsa-workflows/studio-sdk")>();
  return { ...sdk, useMay: () => (permission: string) => sdk.sessionMay(auth.session as AuthSession | undefined, permission) };
});

import { AgentsPage, agentWorkspaceDraftPath } from "../AgentsPage";
import type { AgentRow } from "../agentsApi";

const cleanup = new Set<() => void>();
afterEach(() => { for (const dispose of cleanup) dispose(); cleanup.clear(); auth.session = undefined; });

const authoring = {
  contractSchemaVersions: ["1"],
  providers: [
    { providerKey: "elsa.activity-graph", manifestSchemas: [{ schemaVersion: "2", isAuthorable: true }], requiredOutcomes: [] },
    { providerKey: "elsa.agent", manifestSchemas: [{ schemaVersion: "1", isAuthorable: true }, { schemaVersion: "2", isAuthorable: true }],
      requiredOutcomes: [{ referenceKey: "done", name: "Done", isEmitted: true }] }
  ]
};

function row(id: string, overrides: Partial<AgentRow> = {}): AgentRow {
  return {
    definition: { definitionId: id, activityTypeKey: `Agents.${id}`, category: "Agents", displayName: `Agent ${id}`, description: `Purpose ${id}`, contentAuthority: { kind: "design" } },
    lifecycle: { draftCount: 0, versionCount: 1, head: { versionId: `${id}-v1`, version: "1.0.0", lifecycle: "active", providerKey: "elsa.agent", providerSchemaVersion: "2" } },
    actions: [{ action: "edit-definition", allowed: true }],
    updatedAt: "2026-11-02T10:00:00Z",
    ...overrides
  };
}

type Page = { items: AgentRow[]; totalCount: number; hasMore?: boolean; continuation?: string };

function fakeContext(pages: Array<Page | Error | Promise<Page>>, options: { authoring?: unknown; drafts?: Record<string, string[] | Promise<string[]>> } = {}) {
  const getJson = vi.fn(async (path: string) => {
    if (path.startsWith("/design/activities/authoring-capabilities")) {
      if (options.authoring instanceof Error) throw options.authoring;
      return options.authoring ?? authoring;
    }
    const drafts = /^\/design\/activities\/definitions\/([^/?]+)\/drafts\?/.exec(path);
    if (drafts) return { items: (await options.drafts?.[decodeURIComponent(drafts[1])] ?? []).map(draftId => ({ draft: { draftId } })) };
    const page = await pages.shift();
    if (!page) throw new Error(`unexpected ${path}`);
    if (page instanceof Error) throw page;
    return { count: page.items.length, hasMore: false, continuation: null, ...page };
  });
  const postJson = vi.fn(async (_path: string, _body: unknown) => ({ definition: { definitionId: "new-agent" }, draft: { draftId: "draft-1" } }));
  return { context: { http: { getJson, postJson } } as unknown as StudioEndpointContext, getJson, postJson };
}

async function settle() {
  for (let index = 0; index < 8; index++) await new Promise(resolve => setTimeout(resolve, 0));
}

async function render(context: StudioEndpointContext, navigate = vi.fn()) {
  const container = document.createElement("div");
  document.body.appendChild(container);
  const root = createRoot(container);
  flushSync(() => root.render(<QueryClientProvider client={new QueryClient()}><AgentsPage context={context} navigate={navigate} /></QueryClientProvider>));
  await settle();
  await new Promise(resolve => setTimeout(resolve, 300));
  await settle();
  cleanup.add(() => { root.unmount(); container.remove(); });
  return container;
}

function input(element: HTMLInputElement | HTMLTextAreaElement, value: string) {
  const setter = Object.getOwnPropertyDescriptor(Object.getPrototypeOf(element), "value")!.set!;
  setter.call(element, value);
  element.dispatchEvent(new Event("input", { bubbles: true }));
}

const listPaths = (getJson: ReturnType<typeof vi.fn>) => getJson.mock.calls.map(call => String(call[0])).filter(path => path.startsWith("/design/activities/definitions"));

describe("agents page", () => {
  it("asks the server for agent definitions only and shows its exact count", async () => {
    const { context, getJson } = fakeContext([{ items: [row("a"), row("b")], totalCount: 2 }]);
    const container = await render(context);

    const [path] = listPaths(getJson);
    const parameters = new URL(path, "http://studio").searchParams;
    expect(parameters.get("providerKey")).toBe("elsa.agent");
    expect(parameters.get("limit")).toBe("25");
    expect(container.querySelector("footer")?.textContent).toBe("2 agents");
    expect(container.textContent).toContain("Agent a");
  });

  it("shows draft-only, configuration-owned, read-only and other-provider rows truthfully", async () => {
    const { context } = fakeContext([{ items: [
      row("draft", { lifecycle: { draftCount: 1, versionCount: 0, head: null } }),
      row("configured", { definition: { ...row("configured").definition, contentAuthority: { kind: "providerSource", authorityKey: "config" } },
        actions: [{ action: "edit-definition", allowed: false, unavailableCode: "activity.definition.source-owned" }, { action: "fork-definition", allowed: true }] }),
      row("viewer", { actions: [{ action: "edit-definition", allowed: false }] }),
      row("mixed", { lifecycle: { draftCount: 1, versionCount: 1, head: { versionId: "mixed-v1", version: "1.0.0", lifecycle: "active", providerKey: "elsa.activity-graph", providerSchemaVersion: "2" } } }),
      row("retired", { lifecycle: { draftCount: 0, versionCount: 1, head: { versionId: "retired-v1", version: "1.0.0", lifecycle: "retired", providerKey: "elsa.agent", providerSchemaVersion: "2" } } })
    ], totalCount: 5 }]);
    const container = await render(context);
    const text = (id: string) => [...container.querySelectorAll("[role='row']")].find(x => x.textContent?.includes(`Agent ${id}`))?.textContent ?? "";

    expect(text("draft")).toContain("Not published");
    expect(text("draft")).toContain("1 draft");
    expect(text("configured")).toContain("Configuration, read-only");
    expect(text("viewer")).toContain("Studio, read-only");
    // Another provider's version is not the agent's.
    expect(text("mixed")).toContain("Not published");
    expect(text("mixed")).not.toContain("1.0.0");
    expect(text("mixed")).toContain("1 draft");
    expect(text("retired")).toContain("1.0.0 retired");
    expect(text("retired")).not.toContain("Published");
  });

  it("shows latest and published Agent versions in one definition row without merging equal names", async () => {
    const first = row("first", { definition: { ...row("first").definition, displayName: "Shared name" },
      lifecycle: { draftCount: 2, versionCount: 3,
        head: { versionId: "first-v3", version: "3.0.0", lifecycle: "active", providerKey: "elsa.agent", providerSchemaVersion: "2" },
        recommendation: { versionId: "first-v2", version: "2.0.0", lifecycle: "active", providerKey: "elsa.agent", providerSchemaVersion: "2" } } });
    const second = row("second", { definition: { ...row("second").definition, displayName: "Shared name" },
      lifecycle: { draftCount: 0, versionCount: 1,
        head: { versionId: "second-v1", version: "1.0.0", lifecycle: "active", providerKey: "elsa.agent", providerSchemaVersion: "2" } } });
    const { context } = fakeContext([{ items: [first, second], totalCount: 2 }]);
    const container = await render(context);
    const rows = [...container.querySelectorAll("[role='row']")];

    expect(rows.filter(item => item.textContent?.includes("Shared name"))).toHaveLength(2);
    expect(container.textContent).toContain("Latest version");
    expect(rows[1].textContent).toContain("3.0.0");
    expect(rows[1].textContent).toContain("Published 2.0.0");
    expect(rows[1].textContent).toContain("3.0.0, 2 drafts");
    expect(rows[2].textContent).toContain("1.0.0");
    expect(rows[2].textContent).toContain("Published 1.0.0");
    expect(rows[2].textContent).not.toContain("draft");
  });

  it("continues with the server's cursor and appends the next page", async () => {
    const { context, getJson } = fakeContext([
      { items: [row("a")], totalCount: 2, hasMore: true, continuation: "cursor-1" },
      { items: [row("b")], totalCount: 2 }
    ]);
    const container = await render(context);

    [...container.querySelectorAll("button")].find(x => x.textContent === "Load more")!.click();
    await settle();

    expect(new URL(listPaths(getJson)[1], "http://studio").searchParams.get("cursor")).toBe("cursor-1");
    expect(container.textContent).toContain("Agent a");
    expect(container.textContent).toContain("Agent b");
    expect([...container.querySelectorAll("button")].some(x => x.textContent === "Load more")).toBe(false);
  });

  it("says when its snapshot expired instead of silently restarting the list", async () => {
    const expired = new StudioHttpError(410, "Gone", null, { errorCode: "activity.cursor.expired", recovery: { instruction: "restart-without-cursor" } });
    const { context, getJson } = fakeContext([{ items: [row("a")], totalCount: 2, hasMore: true, continuation: "cursor-1" }, expired, { items: [row("a"), row("b")], totalCount: 2 }]);
    const container = await render(context);

    [...container.querySelectorAll("button")].find(x => x.textContent === "Load more")!.click();
    await settle();

    expect(container.textContent).toContain("The list has changed since it was loaded.");
    expect(container.textContent).toContain("Agent a");
    expect(listPaths(getJson)).toHaveLength(2);
    [...container.querySelectorAll("button")].find(x => x.textContent === "Try again")!.click();
    await settle();
    expect(new URL(listPaths(getJson)[2], "http://studio").searchParams.get("cursor")).toBeNull();
    expect(container.querySelector("footer")?.textContent).toBe("2 agents");
  });

  it("searches on the server", async () => {
    const { context, getJson } = fakeContext([{ items: [row("a")], totalCount: 1 }, { items: [], totalCount: 0 }]);
    const container = await render(context);

    input(container.querySelector("input[type='search']")!, "moss");
    await new Promise(resolve => setTimeout(resolve, 300));
    await settle();

    expect(new URL(listPaths(getJson).at(-1)!, "http://studio").searchParams.get("search")).toBe("moss");
    expect(container.textContent).toContain("No agents match your search");
  });

  it("does not continue the old list after a search failed", async () => {
    const { context } = fakeContext([{ items: [row("a")], totalCount: 2, hasMore: true, continuation: "cursor-1" }, new Error("offline")]);
    const container = await render(context);

    input(container.querySelector("input[type='search']")!, "moss");
    await new Promise(resolve => setTimeout(resolve, 300));
    await settle();

    expect(container.textContent).toContain("The server could not list agents.");
    expect(container.textContent).not.toContain("Agent a");
    expect([...container.querySelectorAll("button")].some(x => x.textContent === "Load more")).toBe(false);
  });

  it("explains a denied list without showing rows", async () => {
    const { context } = fakeContext([{ items: [row("a")], totalCount: 2, hasMore: true, continuation: "cursor-1" }, new StudioHttpError(403, "Forbidden")]);
    const container = await render(context);

    [...container.querySelectorAll("button")].find(x => x.textContent === "Load more")!.click();
    await settle();

    expect(container.textContent).toContain("You don't have permission to view this list.");
    expect(container.textContent).not.toContain("Agent a");
  });

  it("creates an agent draft with the newest schema and opens it in the Agent workspace", async () => {
    const navigate = vi.fn();
    const { context, postJson } = fakeContext([{ items: [], totalCount: 0 }]);
    const container = await render(context, navigate);

    [...container.querySelectorAll("button")].find(x => x.textContent?.includes("New agent"))!.click();
    await settle();
    expect(document.querySelector('[role="dialog"]')).not.toBeNull();
    await settle();
    input(document.querySelector('[role="dialog"] input')!, "Copywriter");
    input(document.querySelector('[role="dialog"] textarea')!, "Writes short articles.");
    await settle();
    (document.querySelector('form[role="dialog"]') as HTMLFormElement).requestSubmit();
    await settle();

    const [path, body] = postJson.mock.calls[0] as [string, Record<string, unknown>];
    expect(path).toBe("/design/activities/definitions");
    expect(body.displayName).toBe("Copywriter");
    expect(body.description).toBe("Writes short articles.");
    expect(body.provider).toMatchObject({ providerKey: "elsa.agent", schemaVersion: "2",
      payload: { instructions: "", allowContinuity: false, limits: { maximumModelCalls: 8, timeoutMilliseconds: 300000 } } });
    expect(body.contract).toEqual({ contractSchemaVersion: "1", inputs: [], outputs: [], outcomes: [{ referenceKey: "done", name: "Done", isEmitted: true, description: null }] });
    expect(navigate).toHaveBeenCalledWith(agentWorkspaceDraftPath("new-agent", "draft-1"));
    expect(agentWorkspaceDraftPath("new-agent", "draft-1")).toBe("/agents/workspace/new-agent/drafts/draft-1");
  });

  it("offers no creation to a signed-in reader without the manage permission", async () => {
    auth.session = { status: "authenticated", permissions: ["activities/design:read"] };
    const { context } = fakeContext([{ items: [row("a")], totalCount: 1 }]);
    const container = await render(context);

    expect([...container.querySelectorAll("button")].some(x => x.textContent?.includes("New agent"))).toBe(false);
    expect(container.textContent).toContain("Agent a");
  });

  it("offers creation to a signed-in author and returns focus to it on cancel", async () => {
    auth.session = { status: "authenticated", permissions: ["activities/design:read", "activities/design:manage"] };
    const { context } = fakeContext([{ items: [], totalCount: 0 }]);
    const container = await render(context);
    const newAgent = () => [...container.querySelectorAll("button")].find(x => x.textContent?.includes("New agent"));

    newAgent()!.focus();
    newAgent()!.click();
    await settle();
    expect(document.activeElement).toBe(document.querySelector('[role="dialog"] input'));
    [...document.querySelectorAll<HTMLButtonElement>('[role="dialog"] button')].find(x => x.textContent === "Cancel")!.click();
    await settle();

    expect(document.activeElement).toBe(newAgent());
  });

  it("moves focus to the error when creating fails", async () => {
    const { context, postJson } = fakeContext([{ items: [], totalCount: 0 }]);
    postJson.mockRejectedValueOnce(new StudioHttpError(500, "Server Error"));
    const container = await render(context);

    [...container.querySelectorAll("button")].find(x => x.textContent?.includes("New agent"))!.click();
    await settle();
    expect(document.querySelector('[role="dialog"]')).not.toBeNull();
    await settle();
    input(document.querySelector('[role="dialog"] input')!, "Copywriter");
    await settle();
    (document.querySelector('form[role="dialog"]') as HTMLFormElement).requestSubmit();
    await settle();

    expect(document.activeElement?.textContent).toBe("The agent could not be created. Nothing was saved.");
  });

  it("offers no creation when the server has no authorable agent schema", async () => {
    const { context } = fakeContext([{ items: [row("a")], totalCount: 1 }], { authoring: { contractSchemaVersions: ["1"], providers: [] } });
    const container = await render(context);

    expect([...container.querySelectorAll("button")].some(x => x.textContent?.includes("New agent"))).toBe(false);
    expect(container.textContent).toContain("Agent a");
  });

  it("opens the Agent workspace without resolving drafts in the collection", async () => {
    const navigate = vi.fn();
    const { context, getJson } = fakeContext([{ items: [row("a"), row("draft", { lifecycle: { draftCount: 1, versionCount: 0, head: null } })], totalCount: 2 }]);
    const container = await render(context, navigate);
    const rowFor = (id: string) => [...container.querySelectorAll("[role='row']")].find(x => x.textContent?.includes(`Agent ${id}`)) as HTMLElement;

    rowFor("draft").click();
    await settle();
    rowFor("a").click();
    await settle();

    expect(navigate.mock.calls.map(call => call[0])).toEqual(["/agents/workspace/draft", "/agents/workspace/a?fallbackVersion=a-v1"]);
    expect(getJson.mock.calls.some(call => String(call[0]).includes("/drafts?"))).toBe(false);
  });

  it("opens the Agent workspace and preserves the exact published fallback", async () => {
    const navigate = vi.fn();
    const draftOnly = (id: string) => row(id, { lifecycle: { draftCount: 2, versionCount: 0, head: null } });
    const { context, getJson } = fakeContext([{ items: [row("a"), draftOnly("one"), draftOnly("two")], totalCount: 3 }]);
    const container = await render(context, navigate);
    const open = async (id: string) => {
      ([...container.querySelectorAll("[role='row']")].find(x => x.textContent?.includes(`Agent ${id}`)) as HTMLElement).click();
      await settle();
    };

    await open("a");
    await open("one");
    await open("two");

    expect(navigate.mock.calls.map(call => call[0])).toEqual([
      "/agents/workspace/a?fallbackVersion=a-v1",
      "/agents/workspace/one",
      "/agents/workspace/two"
    ]);
    expect(getJson.mock.calls.some(call => String(call[0]).includes("/drafts?"))).toBe(false);
  });
});
