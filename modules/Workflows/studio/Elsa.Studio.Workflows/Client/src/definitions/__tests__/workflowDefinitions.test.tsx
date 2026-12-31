import React from "react";
import { flushSync } from "react-dom";
import { createRoot, type Root } from "react-dom/client";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { createAssistantRegistry, StudioHttpError, StudioWorkspaceTabProvider, type StudioEndpointContext, type StudioNotificationApi, type StudioAssistantPreparedInvocation } from "@elsa-workflows/studio-sdk";
import { afterEach, beforeEach, expect, it, vi } from "vitest";
import { clearApiCapabilityCache } from "../../shared/capabilities";
import { getDialogs, setDialogs } from "../../shared/dialogs";
import { setNotifications } from "../../shared/notifications";
import { registerWorkflowAssistant } from "../../assistant/workflowAssistant";
import type { WorkflowDefinitionSummary } from "../../workflow-model/workflowTypes";
import { WorkflowDefinitions } from "../WorkflowDefinitions";

const auth = vi.hoisted(() => ({ permissions: undefined as string[] | undefined }));
vi.mock("@elsa-workflows/studio-sdk", async original => {
  const sdk = await original<typeof import("@elsa-workflows/studio-sdk")>();
  return { ...sdk, useMay: () => (permission: string) => sdk.sessionMay(auth.permissions && { ...sdk.anonymousAuthSession, status: "authenticated", permissions: auth.permissions }, permission) };
});

const hostDialogs = getDialogs();
const permissions = { canAssignTags: true, canManageFolders: true, canManageTags: true, canShareViews: true };
const finance = { id: "finance", name: "Finance", parentId: null, revision: "r1" };
const savedView = { id: "mine", name: "Recent invoices", shared: false, revision: "3", columns: ["tags"], canEdit: true, query: { searchTerm: "invoice", sort: "modified" } };
const organizationLinks = [
  { rel: "workflow-organization", href: "definitions/{definitionId}/organization", templated: true },
  { rel: "workflow-favorites", href: "definitions/{definitionId}/favorite", templated: true },
  { rel: "workflow-tags", href: "tags" }, { rel: "workflow-views", href: "views" }, { rel: "workflow-view", href: "views/{viewId}", templated: true }, { rel: "workflow-folders", href: "folders" }
];

let host: HTMLDivElement;
let root: Root;
let definitions: Partial<WorkflowDefinitionSummary>[];
let links: { rel: string; href: string; templated?: boolean }[];
/** Answers of the server that differ from the usual ones, by the start of the path. */
let answers: Record<string, () => Promise<unknown>>;
const requested: URL[] = [];
const deleteJson = vi.fn<(url: string) => Promise<unknown>>();
const postJson = vi.fn<(url: string, body?: unknown) => Promise<unknown>>();
const putJson = vi.fn<(url: string, body?: unknown) => Promise<unknown>>();
const onOpen = vi.fn();

const getJson = async (path: string) => {
  const url = new URL(path, "https://elsa.test");
  if (url.pathname === "/capabilities") return { capabilities: [{ id: "elsa.api.workflow-design", contractVersion: "1", links }] };
  requested.push(url);
  const own = Object.entries(answers).find(([start]) => url.pathname.startsWith(start));
  if (own) return own[1]();
  if (url.pathname === "/tags") return url.searchParams.has("continuationToken")
    ? { items: [{ id: "team", name: "Team", mode: "controlled", cardinality: "single", values: [{ id: "sales", name: "Sales" }] }], permissions }
    : { items: [{ id: "urgent", name: "Urgent", mode: "label", values: [] }], permissions, nextContinuationToken: "more" };
  if (url.pathname === "/views") return { items: [savedView], permissions };
  if (url.pathname === "/folders/finance") return { folder: finance, ancestors: [] };
  if (url.pathname === "/folders") return { items: [finance] };
  const deleted = url.searchParams.get("state") === "deleted";
  return { items: definitions.filter(definition => !!definition.deletedAt === deleted), totalCount: definitions.length };
};

const markDeleted = (id: string, deleted: boolean) => { definitions = definitions.map(item => item.id === id ? { ...item, deletedAt: deleted ? "2026-01-01T00:00:00Z" : undefined } : item); };

const context = { baseUrl: "https://elsa.test", http: { getJson, postJson, putJson, deleteJson } } as unknown as StudioEndpointContext;

beforeEach(() => {
  auth.permissions = undefined;
  definitions = [
    { id: "invoice", name: "Invoice evaluator", latestVersion: "2", publishedVersion: "1", publishedVersionId: "v1", publicationState: "published", draftId: "d1", tags: [{ tagId: "team", valueId: "sales" }] },
    { id: "order", name: "Order intake", draftId: "d2" }
  ];
  links = [
    { rel: "workflow-definitions", href: "definitions" }, { rel: "workflow-definitions-page", href: "definitions/page" }, { rel: "workflow-definitions-query", href: "definitions/page" },
    ...organizationLinks
  ];
  answers = {};
  deleteJson.mockImplementation(async url => markDeleted(url.split("/").at(-1)!, true));
  postJson.mockImplementation(async url => { if (url.endsWith("/restore")) markDeleted(url.split("/").at(-2)!, false); });
  requested.length = 0;
  setDialogs({ confirm: async () => true, prompt: async () => null, alert: async () => {} });
  Element.prototype.scrollIntoView = vi.fn();
  host = document.body.appendChild(document.createElement("div"));
  root = createRoot(host);
});

afterEach(() => {
  flushSync(() => root.unmount());
  host.remove();
  setDialogs(hostDialogs);
  setNotifications(undefined);
  clearApiCapabilityCache();
  vi.resetAllMocks();
  window.history.replaceState({}, "", "/");
});

it("shows what runs and what is still a draft", async () => {
  await open();
  expect(row("Invoice evaluator")!.textContent).not.toContain("Draft");
  expect(row("Order intake")!.textContent).toContain("Draft");
});

it("keeps the search, the view and the filters in the address and asks the server for them", async () => {
  await open("?search=invoice&favoritesOnly=true&publicationState=published&sort=modified&backend=authoring");
  expect(Object.fromEntries(lastList().searchParams)).toMatchObject({ searchTerm: "invoice", favoritesOnly: "true", publicationState: "published", sort: "modified" });

  click(tab("All"));
  expect(window.location.search).not.toContain("favoritesOnly");
  expect(window.location.search).toContain("backend=authoring");
  await vi.waitFor(() => expect(lastList().searchParams.has("favoritesOnly")).toBe(false));
  expect(lastList().searchParams.get("searchTerm")).toBe("invoice");
});

it("offers only what the server supports without folders, tags, views and favorites", async () => {
  links = links.filter(link => !organizationLinks.includes(link));
  await open();
  expect([...host.querySelectorAll("[role=tab]")].map(item => item.textContent)).toEqual(["All", "Recycle bin"]);
  expect(host.textContent).not.toContain("Saved view");
  expect(await openMenu("Order intake")).toEqual(["Show executables", "Delete"]);
});

it("offers a reader no action that changes workflows, in the list and in the Recycle bin", async () => {
  auth.permissions = ["*:read"];
  answers = { "/tags": async () => ({ items: [], permissions: {} }) };
  await open();
  expect(button("New workflow")).toBeUndefined();
  expect(host.querySelector("input[type=checkbox]")).toBeNull();
  expect(await openMenu("Invoice evaluator")).toEqual(["Show executables", "Add to favorites"]);

  definitions = definitions.map(item => ({ ...item, deletedAt: "2026-01-01T00:00:00Z" }));
  click(tab("Recycle bin"));
  await vi.waitFor(() => expect(row("Order intake")!.textContent).toContain("Deleted"));
  expect(row("Order intake")!.querySelector("[aria-haspopup=menu]")).toBeNull();
});

it("tells a reader why an empty list has no way to create a workflow, also when another page asked for a new one", async () => {
  auth.permissions = ["*:read"];
  definitions = [];
  // Loaded beforehand, so that a dialog that opens is there at once.
  await import("../create/CreateWorkflowDialog");
  const onCreateRequestHandled = vi.fn();
  flushSync(() => root.render(<QueryClientProvider client={new QueryClient()}>
    <WorkflowDefinitions context={context} ai={createAssistantRegistry()} onOpen={onOpen} createRequested onCreateRequestHandled={onCreateRequestHandled} />
  </QueryClientProvider>));
  await vi.waitFor(() => expect(host.textContent).toContain("Creating a workflow requires workflow design access."));
  expect(onCreateRequestHandled).toHaveBeenCalled();
  await new Promise(resolve => setTimeout(resolve));
  expect(document.querySelector("[role=dialog]")).toBeNull();
});

it("offers the executables of a workflow only to a user who may read them", async () => {
  auth.permissions = ["workflows/design:read"];
  await open();
  expect(await openMenu("Order intake")).not.toContain("Show executables");
});

it("lets a user who may only assign tags select workflows, but not delete them", async () => {
  auth.permissions = ["*:read"];
  answers = { "/tags": async () => ({ items: [], permissions: { canAssignTags: true } }) };
  await open();
  await vi.waitFor(() => expect(host.querySelector("input[type=checkbox]")).not.toBeNull());
  click(host.querySelector("tbody input[type=checkbox]")!);
  expect(button("Edit tags")).toBeDefined();
  expect(button("Delete")).toBeUndefined();
});

it("leaves out of a link what the server doesn't support without folders, tags, views and favorites", async () => {
  links = links.filter(link => !organizationLinks.includes(link));
  await open("?folderId=finance&favoritesOnly=true&view=mine&search=in");
  await vi.waitFor(() => expect(lastList().searchParams.has("folderId")).toBe(false));
  expect(lastList().searchParams.get("favoritesOnly")).not.toBe("true");
  expect(lastList().searchParams.get("searchTerm")).toBe("in");
});

it("names the tags of a workflow, also those beyond the first part of the catalog", async () => {
  await open("?columns=tags");
  await vi.waitFor(() => expect(row("Invoice evaluator")!.textContent).toContain("Team: Sales"));
});

it.each([
  { hasUnpublishedChanges: true, shown: true },
  { hasUnpublishedChanges: false, shown: false },
  // The server can know that a workflow is published without knowing one version.
  { hasUnpublishedChanges: undefined, publishedVersionId: undefined, shown: false }
])("shows Draft beside Published only when the server says that the draft differs: %o", async ({ shown, ...facts }) => {
  definitions = definitions.map(item => item.id === "invoice" ? { ...item, ...facts } : item);
  await open();
  expect(row("Invoice evaluator")!.textContent!.includes("PublishedDraft")).toBe(shown);
});

it("shows a folder that the address names, and goes back to it with the browser", async () => {
  await open("?folderId=finance");
  await vi.waitFor(() => expect(host.querySelector('[role="treeitem"][aria-selected="true"]')?.textContent).toContain("Finance"));
  const length = window.history.length;
  click([...host.querySelectorAll('[role="treeitem"]')].find(item => item.textContent === "Unfiled")!);
  await vi.waitFor(() => expect(lastList().searchParams.get("unfiled")).toBe("true"));
  expect(window.history.length).toBe(length + 1);
});

it("announces a new history entry, which the shell keeps as the address of the workspace tab", async () => {
  await open();
  const announced: string[] = [];
  const listen = () => announced.push(window.location.search);
  window.addEventListener("popstate", listen);
  click(tab("Recycle bin"));
  select(field("Sort"), "modified");
  window.removeEventListener("popstate", listen);
  expect(announced).toEqual(["?state=deleted"]);
  await vi.waitFor(() => expect(lastList().searchParams.get("sort")).toBe("modified"));
  expect(lastList().searchParams.get("state")).toBe("deleted");
});

it("empties the list while another folder or view loads, and keeps it while a search does", async () => {
  await open();
  answers = { "/definitions/page": () => new Promise(() => {}) };
  select(field("Sort"), "modified");
  await vi.waitFor(() => expect(lastList().searchParams.get("sort")).toBe("modified"));
  expect(row("Order intake")).toBeDefined();
  click(tab("Recycle bin"));
  await vi.waitFor(() => expect(lastList().searchParams.get("state")).toBe("deleted"));
  expect(row("Order intake")).toBeUndefined();
});

it("tells when tags or saved views could not be loaded, and loads them again", async () => {
  answers = { "/tags": async () => { throw new Error("Down."); } };
  await open("?view=gone");
  await vi.waitFor(() => expect(host.textContent).toContain("Tags and permissions could not be loaded."));
  expect(viewsTrigger()!.textContent).toContain("Unavailable view");
  answers = {};
  click(button("Try again"));
  await vi.waitFor(() => expect(host.textContent).not.toContain("could not be loaded"));
});

it("scrolls to a failed action also while the tags could not be loaded", async () => {
  answers = { "/tags": async () => { throw new Error("Down."); } };
  putJson.mockRejectedValue(new Error("It is locked."));
  await open();
  await vi.waitFor(() => expect(host.textContent).toContain("Tags and permissions could not be loaded."));
  vi.mocked(Element.prototype.scrollIntoView).mockClear();
  await choose("Order intake", "Add to favorites");
  await vi.waitFor(() => expect(host.textContent).toContain("It is locked."));
  expect(Element.prototype.scrollIntoView).toHaveBeenCalled();
  expect(host.textContent).toContain("Tags and permissions could not be loaded.");
});

it("applies a saved view, and says when the list no longer matches it", async () => {
  await open();
  await vi.waitFor(() => expect(viewsTrigger()).toBeTruthy());
  click(viewsTrigger()!);
  const recentItem = await vi.waitFor(() => {
    const found = [...document.querySelectorAll<HTMLElement>("[role=menuitemradio]")].find(item => item.textContent?.includes("Recent invoices"));
    expect(found).toBeDefined();
    return found!;
  });
  click(recentItem);
  await vi.waitFor(() => expect(lastList().searchParams.get("searchTerm")).toBe("invoice"));
  expect(new URLSearchParams(window.location.search).get("view")).toBe("mine");
  select(field("Sort"), "name");
  expect(viewsTrigger()!.textContent).toContain("Recent invoices (changed)");
});

it("filters by one-click sidebar tags, shows removable tag chips, and surfaces Manage tags/views in Manage menu", async () => {
  await open();
  const urgentOption = await vi.waitFor(() => {
    const found = [...host.querySelectorAll<HTMLButtonElement>('[role="listbox"] [role="option"]')].find(item => item.textContent === "Urgent");
    expect(found).toBeDefined();
    return found!;
  });
  click(urgentOption);
  await vi.waitFor(() => expect(JSON.parse(lastList().searchParams.get("tagFilters") ?? "[]")).toEqual([{ tagId: "urgent", operator: "exists", valueIds: [] }]));
  expect(host.querySelector(".studio-active-filters")?.textContent).toContain("Tag: Urgent");

  click(host.querySelector('button[aria-label="Remove Tag: Urgent"]')!);
  await vi.waitFor(() => expect(lastList().searchParams.has("tagFilters")).toBe(false));

  click(button("Manage"));
  const manageMenuItems = await vi.waitFor(() => {
    const items = [...document.querySelectorAll<HTMLElement>("[role=menuitem]")];
    expect(items.length).toBeGreaterThan(0);
    return items.map(item => item.textContent);
  });
  expect(manageMenuItems).toEqual(["Manage tags", "Manage saved views"]);
});

it("clears all active tag rules when Clear filters is clicked with two or more sidebar tags selected", async () => {
  await open();
  const findTagOption = (name: string) => vi.waitFor(() => {
    const found = [...host.querySelectorAll<HTMLButtonElement>('[role="listbox"] [role="option"]')].find(item => item.textContent === name);
    expect(found).toBeDefined();
    return found!;
  });

  click(await findTagOption("Urgent"));
  await vi.waitFor(() => expect(host.querySelector(".studio-active-filters")?.textContent).toContain("Tag: Urgent"));
  click(await findTagOption("Team"));
  await vi.waitFor(() => {
    const text = host.querySelector(".studio-active-filters")?.textContent ?? "";
    expect(text).toContain("Tag: Urgent");
    expect(text).toContain("Tag: Team");
  });
  expect(JSON.parse(new URLSearchParams(window.location.search).get("tagFilters") ?? "[]")).toHaveLength(2);

  click(button("Clear filters"));
  await vi.waitFor(() => expect(new URLSearchParams(window.location.search).has("tagFilters")).toBe(false));
  await vi.waitFor(() => expect(lastList().searchParams.has("tagFilters")).toBe(false));
  expect(host.querySelector(".studio-active-filters")).toBeNull();
});

it("keeps advanced missing/value tag rules unselected in the sidebar and does not delete them on sidebar toggle", async () => {
  const advancedRules = [
    { tagId: "urgent", operator: "missing" },
    { tagId: "team", operator: "none", valueIds: ["sales"] }
  ];
  await open(`?tagFilters=${encodeURIComponent(JSON.stringify(advancedRules))}`);
  const urgentOption = await vi.waitFor(() => {
    const found = [...host.querySelectorAll<HTMLButtonElement>('[role="listbox"] [role="option"]')].find(item => item.textContent === "Urgent");
    expect(found).toBeDefined();
    return found!;
  });
  const teamOption = [...host.querySelectorAll<HTMLButtonElement>('[role="listbox"] [role="option"]')].find(item => item.textContent === "Team")!;
  expect(urgentOption.getAttribute("aria-selected")).toBe("false");
  expect(teamOption.getAttribute("aria-selected")).toBe("false");

  // Clicking Urgent in the sidebar adds an exists rule without removing the missing/none rules.
  click(urgentOption);
  await vi.waitFor(() => expect(urgentOption.getAttribute("aria-selected")).toBe("true"));
  expect(JSON.parse(new URLSearchParams(window.location.search).get("tagFilters") ?? "[]")).toEqual([
    { tagId: "urgent", operator: "missing" },
    { tagId: "team", operator: "none", valueIds: ["sales"] },
    { tagId: "urgent", operator: "exists" }
  ]);

  // Clicking Urgent again removes only the exists rule and leaves both advanced rules intact.
  click(urgentOption);
  await vi.waitFor(() => expect(urgentOption.getAttribute("aria-selected")).toBe("false"));
  expect(JSON.parse(new URLSearchParams(window.location.search).get("tagFilters") ?? "[]")).toEqual([
    { tagId: "urgent", operator: "missing" },
    { tagId: "team", operator: "none", valueIds: ["sales"] }
  ]);
});

it("toggles the advanced Filters panel from the Tags sidebar Rules button", async () => {
  await open();
  const rulesButton = await vi.waitFor(() => {
    const found = button("Rules");
    expect(found).toBeDefined();
    return found;
  });
  expect(rulesButton.getAttribute("aria-pressed")).toBe("false");
  expect(host.querySelector('[role="region"][aria-label="Filters"]')).toBeNull();

  click(rulesButton);
  expect(rulesButton.getAttribute("aria-pressed")).toBe("true");
  expect(host.querySelector('[role="region"][aria-label="Filters"]')?.textContent).toContain("Add tag condition");

  click(rulesButton);
  expect(rulesButton.getAttribute("aria-pressed")).toBe("false");
  expect(host.querySelector('[role="region"][aria-label="Filters"]')).toBeNull();
});

it("shows Save view only when the list differs from Default or the applied saved view", async () => {
  await open();
  await vi.waitFor(() => expect(viewsTrigger()).toBeTruthy());
  expect(button("Save view")).toBeUndefined();

  // Modifying the default list marks it dirty and surfaces Save view.
  select(field("Sort"), "modified");
  expect(button("Save view")).toBeDefined();

  // Applying a saved view whose query matches the current list hides Save view.
  click(viewsTrigger()!);
  const recentItem = await vi.waitFor(() => {
    const found = [...document.querySelectorAll<HTMLElement>("[role=menuitemradio]")].find(item => item.textContent?.includes("Recent invoices"));
    expect(found).toBeDefined();
    return found!;
  });
  click(recentItem);
  await vi.waitFor(() => expect(viewsTrigger()!.textContent).toContain("Recent invoices"));
  expect(viewsTrigger()!.textContent).not.toContain("(changed)");
  expect(button("Save view")).toBeUndefined();

  // Changing the applied view surfaces Save view again.
  select(field("Sort"), "name");
  expect(viewsTrigger()!.textContent).toContain("Recent invoices (changed)");
  expect(button("Save view")).toBeDefined();

  // Default is the list without any choice, not only without the name of a view.
  click(viewsTrigger()!);
  click([...document.querySelectorAll<HTMLElement>("[role=menuitemradio]")].find(item => item.textContent === "Default")!);
  await vi.waitFor(() => expect(viewsTrigger()!.textContent).toContain("Default"));
  expect(button("Save view")).toBeUndefined();
  expect(window.location.search).not.toMatch(/view=|search=|sort=|tagFilters=/);
});

it("shows Loading tags… while tags load, then No tags yet with Create when the user can manage tags", async () => {
  let resolveTags!: (value: unknown) => void;
  answers["/tags"] = () => new Promise(resolve => { resolveTags = resolve; });
  await open();
  await vi.waitFor(() => expect(host.textContent).toContain("Loading tags…"));
  expect(host.textContent).not.toContain("No tags yet");
  expect(button("Create")).toBeUndefined();

  resolveTags({ items: [], permissions: { ...permissions, canManageTags: true } });
  await vi.waitFor(() => expect(host.textContent).toContain("No tags yet"));
  expect(button("Create")).toBeDefined();
  expect(host.querySelector('button[aria-label="Manage tags"]')).not.toBeNull();
});

it("omits Create and Manage tags when no tags exist and the user cannot manage tags", async () => {
  answers["/tags"] = async () => ({ items: [], permissions: { ...permissions, canManageTags: false } });
  await open();
  await vi.waitFor(() => expect(host.textContent).toContain("No tags yet"));
  expect(button("Create")).toBeUndefined();
  expect(host.querySelector('button[aria-label="Manage tags"]')).toBeNull();
});

it("shows Tags unavailable instead of No tags yet when the tag catalog fails to load", async () => {
  answers["/tags"] = async () => { throw new Error("Down."); };
  await open();
  await vi.waitFor(() => expect(host.textContent).toContain("Tags unavailable"));
  expect(host.textContent).not.toContain("No tags yet");
  expect(button("Create")).toBeUndefined();
});

it("treats a workflow that was deleted but not unpublished as deleted, and warns", async () => {
  const notify = vi.fn<StudioNotificationApi["notify"]>(() => ({ id: "", update() {}, dismiss() {} }));
  setNotifications({ notify, track: work => work });
  deleteJson.mockImplementation(async () => {
    markDeleted("invoice", true);
    throw new StudioHttpError(500, "New runs can still start.", null, { errorCode: "deleted-still-published" });
  });
  await open();
  click(row("Invoice evaluator")!.querySelector("input[type=checkbox]")!);
  click(button("Delete"));
  await vi.waitFor(() => expect(row("Invoice evaluator")).toBeUndefined());
  expect(notify).toHaveBeenCalledWith(expect.objectContaining({ level: "warning", title: "Deleted Invoice evaluator, but unpublishing failed", message: "New runs can still start." }));
  expect(host.textContent).not.toContain("could not be deleted");
});

it("deletes the chosen workflows, and keeps the ones that the server refuses with the reason", async () => {
  deleteJson.mockImplementation(async url => { if (url.endsWith("/order")) throw new Error("It is in use."); markDeleted("invoice", true); });
  await open();
  for (const name of ["Invoice evaluator", "Order intake"]) click(row(name)!.querySelector("input[type=checkbox]")!);
  click(button("Delete"));
  await vi.waitFor(() => expect(host.textContent).toContain("1 workflow could not be deleted."));
  expect(host.textContent).toContain("Order intake: It is in use.");
  expect(row("Invoice evaluator")).toBeUndefined();
  expect(row("Order intake")!.querySelector<HTMLInputElement>("input[type=checkbox]")!.checked).toBe(true);
  click(tab("Recycle bin"));
  expect(host.textContent).not.toContain("could not be deleted");
});

it("moves and tags no more workflows at once than the server accepts", async () => {
  definitions = Array.from({ length: 101 }, (_, index) => ({ id: `w${index}`, name: `Workflow ${index}` }));
  await open("", "Workflow 100");
  click(host.querySelector("thead input[type=checkbox]")!);
  await vi.waitFor(() => expect(host.textContent).toContain("Select at most 100 workflows to move or tag them."));
  expect([button("Move to folder"), button("Edit tags"), button("Delete")].map(item => (item as HTMLButtonElement).disabled)).toEqual([true, true, false]);
  click(row("Workflow 100")!.querySelector("input[type=checkbox]")!);
  expect((button("Move to folder") as HTMLButtonElement).disabled).toBe(false);
});

it("brings a deleted workflow back from the notification", async () => {
  const notify = vi.fn<StudioNotificationApi["notify"]>(() => ({ id: "", update() {}, dismiss() {} }));
  setNotifications({ notify, track: work => work });
  await open();
  await choose("Order intake", "Delete");
  await vi.waitFor(() => expect(row("Order intake")).toBeUndefined());
  await notify.mock.calls[0][0].action!.run();
  expect(postJson.mock.calls[0][0]).toContain("/definitions/order/restore");
  await vi.waitFor(() => expect(row("Order intake")).toBeDefined());
});

it("shows a deleted workflow again once it was restored elsewhere", async () => {
  await open();
  await choose("Order intake", "Delete");
  await vi.waitFor(() => expect(row("Order intake")).toBeUndefined());
  markDeleted("order", false);
  click(host.querySelector("[aria-label^='Refresh']")!);
  await vi.waitFor(() => expect(row("Order intake")).toBeDefined());
});

it("takes a deleted workflow off the list although the list can't be loaded again", async () => {
  await open();
  answers["/definitions/page"] = async () => { throw new Error("Server busy."); };
  await choose("Order intake", "Delete");
  await vi.waitFor(() => expect(host.textContent).toContain("Server busy."));
  expect(row("Order intake")).toBeUndefined();
  expect(row("Invoice evaluator")).toBeDefined();
  expect(host.textContent).toContain("1 workflow");
  // It is still gone after a look at another view.
  click(tab("Recycle bin"));
  await vi.waitFor(() => expect(lastList().searchParams.get("state")).toBe("deleted"));
  click(tab("All"));
  await vi.waitFor(() => expect(row("Invoice evaluator")).toBeDefined());
  expect(row("Order intake")).toBeUndefined();
});

it("shows a workflow in the Recycle bin when its deletion ends after the user went there", async () => {
  let finish!: () => void;
  deleteJson.mockImplementation(() => new Promise<void>(resolve => { finish = () => { markDeleted("order", true); resolve(); }; }));
  await open();
  await choose("Order intake", "Delete");
  await vi.waitFor(() => expect(deleteJson).toHaveBeenCalled());
  click(tab("Recycle bin"));
  await vi.waitFor(() => expect(lastList().searchParams.get("state")).toBe("deleted"));
  finish();
  await vi.waitFor(() => expect(row("Order intake")).toBeDefined());
});

it("doesn't take over what the Recycle bin read from before a deletion", async () => {
  let finish!: () => void, answer!: () => void;
  deleteJson.mockImplementation(() => new Promise<void>(resolve => { finish = () => { markDeleted("order", true); resolve(); }; }));
  await open();
  await choose("Order intake", "Delete");
  await vi.waitFor(() => expect(finish).toBeDefined());
  answers["/definitions/page"] = () => { delete answers["/definitions/page"]; return new Promise(resolve => { answer = () => resolve({ items: [], totalCount: 0 }); }); };
  click(tab("Recycle bin"));
  await vi.waitFor(() => expect(answer).toBeDefined());
  finish();
  // The list is read again before the answer from before the deletion arrives.
  const binReads = () => requested.filter(url => url.searchParams.get("state") === "deleted").length;
  await vi.waitFor(() => expect(binReads()).toBe(2));
  await vi.waitFor(() => expect(row("Order intake")).toBeDefined());
  answer();
  await new Promise(resolve => setTimeout(resolve, 20));
  await vi.waitFor(() => expect(row("Order intake")).toBeDefined());
});

it("saves over a view that another session changed, on the second try", async () => {
  let revision = "1";
  answers["/views"] = async () => ({ items: [{ ...savedView, canEdit: true, revision }], permissions });
  const save = vi.fn(async (_url: string, body?: unknown) => {
    if ((body as { revision: string }).revision !== "2") { revision = "2"; throw new StudioHttpError(409, "This item changed."); }
    return savedView;
  });
  postJson.mockImplementation(save); putJson.mockImplementation(save);
  await open("?view=mine");
  click(await vi.waitFor(() => { const found = button("Save view"); expect(found).toBeDefined(); return found; }));
  const update = () => [...document.querySelectorAll<HTMLButtonElement>("button")].find(item => item.textContent === "Update Recent invoices")!;
  const updateButton = await vi.waitFor(() => { expect(update()).toBeDefined(); return update(); });
  updateButton.focus();
  click(updateButton);
  await vi.waitFor(() => expect(document.body.textContent).toContain("Someone else changed this view."));
  expect(document.activeElement).toBe(document.querySelector("form input[required]"));
  await vi.waitFor(() => expect(requested.filter(url => url.pathname === "/views")).toHaveLength(2));
  await new Promise(resolve => setTimeout(resolve));
  click(update());
  await vi.waitFor(() => expect(update()).toBeUndefined());
});

it("keeps showing a condition that its tag no longer supports", async () => {
  await open(`?tagFilters=${encodeURIComponent(JSON.stringify([{ tagId: "team", operator: "all", valueIds: ["sales"] }]))}`);
  await vi.waitFor(() => expect(field("Condition").textContent).toContain("Has none of the values"));
  expect(field("Condition").selectedOptions[0].textContent).toBe("Has all of the values");
});

it("applies a condition on tag values once a value is chosen, and forgets the values with the condition", async () => {
  await open(`?tagFilters=${encodeURIComponent(JSON.stringify([{ tagId: "team", operator: "exists" }]))}`);
  const condition = await vi.waitFor(() => { const found = field("Condition"); expect(found.options.length).toBeGreaterThan(2); return found; });
  expect([...condition.options].map(option => option.value)).not.toContain("all");
  const sent = () => JSON.parse(lastList().searchParams.get("tagFilters") ?? "[]");
  select(condition, "any");
  await vi.waitFor(() => expect(sent()).toEqual([]));
  expect(host.textContent).toContain("Choose a value to apply this condition.");
  click([...host.querySelectorAll("label")].find(label => label.textContent === "Sales")!.querySelector("input") ?? host);
  await vi.waitFor(() => expect(sent()).toEqual([{ tagId: "team", operator: "any", valueIds: ["sales"] }]));
  select(field("Condition"), "exists");
  await vi.waitFor(() => expect(sent()).toEqual([{ tagId: "team", operator: "exists", valueIds: [] }]));
});

it("keeps its own filters when a view is saved while another workspace tab is in front", async () => {
  let finish!: () => void;
  postJson.mockImplementation(() => new Promise(resolve => { finish = () => resolve(savedView); }));
  const { show } = workspaceTab("?folderId=finance&search=in");
  show(true);
  click(await vi.waitFor(() => { const found = button("Save view"); expect(found).toBeDefined(); return found; }));
  const name = document.querySelector<HTMLInputElement>('[role="dialog"] input[required], dialog input[required]')!;
  flushSync(() => { Object.getOwnPropertyDescriptor(HTMLInputElement.prototype, "value")!.set!.call(name, "Mine"); name.dispatchEvent(new Event("input", { bubbles: true })); });
  flushSync(() => name.form!.requestSubmit());
  await vi.waitFor(() => expect(postJson).toHaveBeenCalled());
  show(false);
  window.history.replaceState({}, "", "/workflows/runs?search=other");
  finish();
  await new Promise(resolve => setTimeout(resolve, 20));
  expect(window.location.search).toBe("?search=other");
  window.history.replaceState({}, "", "/workflows/definitions?folderId=finance&search=in");
  show(true);
  await vi.waitFor(() => expect(Object.fromEntries(new URLSearchParams(window.location.search))).toEqual({ folderId: "finance", search: "in", view: "mine" }));
});

it("follows an address that changed while another workspace tab was in front", async () => {
  const tab = workspaceTab("?folderId=finance&search=in");
  tab.show(true);
  await vi.waitFor(() => expect(lastList().searchParams.get("folderId")).toBe("finance"));
  click(await vi.waitFor(() => { const found = row("Order intake")?.querySelector("input[type=checkbox]"); expect(found).toBeTruthy(); return found!; }));
  tab.show(false);
  window.history.replaceState({}, "", "/workflows/definitions?search=order");
  tab.show(true);
  const asked = () => requested.find(url => url.searchParams.get("searchTerm") === "order");
  await vi.waitFor(() => expect(asked()).toBeDefined());
  expect(asked()!.searchParams.has("folderId")).toBe(false);
  await vi.waitFor(() => expect(host.querySelector<HTMLInputElement>("input[type=search]")!.value).toBe("order"));
  await vi.waitFor(() => expect(row("Order intake")!.querySelector<HTMLInputElement>("input[type=checkbox]")!.checked).toBe(false));
});

it("says before the deletion of a published workflow that it stops, and after the restore that it isn't published", async () => {
  const confirm = vi.fn<(request: { message?: string }) => Promise<boolean>>(async () => true);
  const notify = vi.fn<StudioNotificationApi["notify"]>(() => ({ id: "", update() {}, dismiss() {} }));
  setDialogs({ confirm, prompt: async () => null, alert: async () => {} });
  setNotifications({ notify, track: work => work });
  await open();
  await choose("Order intake", "Delete");
  await vi.waitFor(() => expect(row("Order intake")).toBeUndefined());
  await choose("Invoice evaluator", "Delete");
  await vi.waitFor(() => expect(row("Invoice evaluator")).toBeUndefined());
  expect(confirm.mock.calls[0][0].message).not.toContain("published");
  expect(confirm.mock.calls[1][0].message).toContain("This workflow is published. Deleting also unpublishes");
  await notify.mock.calls[1][0].action!.run();
  expect(notify.mock.lastCall![0].message).toBe("Publish it to start new runs again.");
});

it("sends nothing when the user doesn't confirm", async () => {
  setDialogs({ confirm: async () => false, prompt: async () => null, alert: async () => {} });
  await open();
  await choose("Order intake", "Delete");
  await new Promise(resolve => setTimeout(resolve));
  expect(deleteJson).not.toHaveBeenCalled();
});

it("restores from the Recycle bin, where nothing can be created", async () => {
  definitions = [{ id: "old", name: "Old flow", deletedAt: "2026-01-01T00:00:00Z" }];
  await open("?state=deleted", "Old flow");
  expect(host.textContent).not.toContain("New workflow");
  expect(await openMenu("Old flow")).toEqual(["Restore", "Delete permanently"]);
  [...document.querySelectorAll<HTMLElement>("[role=menuitem]")][0].click();
  await vi.waitFor(() => expect(row("Old flow")).toBeUndefined());
  expect(postJson.mock.calls[0][0]).toContain("/definitions/old/restore");
});

it("marks a favorite", async () => {
  putJson.mockImplementation(async () => { definitions[1].favorite = true; });
  await open();
  await choose("Order intake", "Add to favorites");
  await vi.waitFor(() => expect(row("Order intake")!.querySelector('[aria-label="Favorite"]')).not.toBeNull());
});

it("tells the assistant about the list only once its permissions are read, so that reading them doesn't make a proposed change stale", async () => {
  let release!: () => void;
  const read = new Promise<void>(resolve => { release = resolve; });
  answers["/tags"] = async () => { await read; return { items: [], permissions }; };
  const { disclosed } = await openWithAssistant();
  await vi.waitFor(() => expect(requested.some(url => url.pathname === "/tags")).toBe(true));
  expect(disclosed()).toBeUndefined();
  release();
  await vi.waitFor(() => expect(disclosed()).toMatchObject({ content: { permissions } }));
});

it("tells the assistant about the list without permissions or a view when they can't be read", async () => {
  answers["/tags"] = answers["/views"] = async () => { throw new Error("Unavailable"); };
  const { disclosed } = await openWithAssistant("?view=mine");
  await vi.waitFor(() => expect(disclosed()).toMatchObject({
    content: { view: null, permissions: { canAssignTags: false, canManageFolders: false, canManageTags: false, canShareViews: false } }
  }));
});

it("shows the list that the assistant proposes, and reverts it", async () => {
  const { registry, assistant, disclosed } = await openWithAssistant();
  const { client, target } = await vi.waitFor(() => { const snapshot = disclosed(); expect(snapshot).toBeDefined(); return snapshot!; });
  const tool = registry.toolContracts.list().find(contract => contract.id === "workflow_library_set_list_state")!;
  const result = await tool.executeClient!({
    invocationId: "i-1", client, target, expiresAt: new Date(Date.now() + 60_000).toISOString(), arguments: { baseRevision: target!.revision, change: { search: "order" } }
  } as unknown as StudioAssistantPreparedInvocation);
  expect(result.outcome).toBe("applied");
  await vi.waitFor(() => expect(lastList().searchParams.get("searchTerm")).toBe("order"));
  flushSync(() => { assistant.library!.revert!((result.result!.data as { undoToken: string }).undoToken); });
  expect(window.location.search).toBe("");
});

async function open(search = "", expected = "Order intake", assistant?: ReturnType<typeof registerWorkflowAssistant>, ai = createAssistantRegistry()) {
  window.history.replaceState({}, "", `/workflows/definitions${search}`);
  flushSync(() => root.render(<QueryClientProvider client={new QueryClient()}>
    <WorkflowDefinitions context={context} ai={ai} assistant={assistant} onOpen={onOpen} />
  </QueryClientProvider>));
  await vi.waitFor(() => expect(row(expected)).toBeDefined());
}

/** The page in a workspace tab, which the shell keeps while another tab is in front. */
function workspaceTab(search: string) {
  const client = new QueryClient(), ai = createAssistantRegistry(), location = `/workflows/definitions${search}`;
  let active = true;
  window.history.replaceState({}, "", location);
  return { show: (visible: boolean) => {
    active = visible;
    flushSync(() => root.render(<QueryClientProvider client={client}><React.Activity mode={visible ? "visible" : "hidden"}>
      <StudioWorkspaceTabProvider value={{ id: "tab", active: visible, location, isActive: () => active, holdWork: () => () => {}, setTitle: () => {} }}>
        <WorkflowDefinitions context={context} ai={ai} onOpen={onOpen} />
      </StudioWorkspaceTabProvider></React.Activity></QueryClientProvider>));
  } };
}

async function openWithAssistant(search = "") {
  const registry = createAssistantRegistry();
  const assistant = registerWorkflowAssistant(registry);
  await open(search, "Order intake", assistant, registry);
  return { registry, assistant, disclosed: () => [...assistant.library!.snapshots].find(([key]) => key.startsWith("workflows.library:"))?.[1] };
}

const lastList = () => requested.filter(url => url.pathname === "/definitions/page").at(-1)!;
const row = (name: string) => [...host.querySelectorAll<HTMLElement>("tbody tr")].find(item => item.textContent!.includes(name));
const tab = (label: string) => [...host.querySelectorAll<HTMLElement>("[role=tab]")].find(item => item.textContent === label)!;
const button = (label: string) => [...host.querySelectorAll<HTMLElement>("button")].find(item => item.textContent === label)!;
const viewsTrigger = () => host.querySelector<HTMLButtonElement>('button[aria-label^="Views:"]');
const field = (label: string) => [...host.querySelectorAll<HTMLSelectElement>("select")].find(item => item.closest("label, .studio-form-field, .studio-toolbar-select")?.textContent?.startsWith(label))!;

function click(element: Element) { flushSync(() => (element as HTMLElement).click()); }

function select(element: HTMLSelectElement, value: string) {
  flushSync(() => { element.value = value; element.dispatchEvent(new Event("change", { bubbles: true })); });
}

async function openMenu(name: string) {
  click(host.querySelector(`[aria-label="Actions for ${name}"]`)!);
  return await vi.waitFor(() => {
    const items = [...document.querySelectorAll<HTMLElement>("[role=menuitem]")];
    expect(items.length).toBeGreaterThan(0);
    return items.map(item => item.textContent);
  });
}

async function choose(name: string, action: string) {
  await openMenu(name);
  click([...document.querySelectorAll("[role=menuitem]")].find(item => item.textContent === action)!);
}
