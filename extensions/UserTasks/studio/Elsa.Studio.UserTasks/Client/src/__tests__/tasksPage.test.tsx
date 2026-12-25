// @vitest-environment jsdom
import { flushSync } from "react-dom";
import { createRoot, type Root } from "react-dom/client";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { afterEach, beforeEach, expect, it, vi } from "vitest";
import { StudioHttpError, type ElsaStudioModuleApi } from "@elsa-workflows/studio-sdk";
import { TasksPage } from "../TasksPage";
import type { TaskActor, TaskItem } from "../taskApi";
import { readTaskBrowseLocation, replaceTaskBrowseLocation, taskCollectionPath, taskDetailPath } from "../taskNavigation";

const alice: TaskActor = { userId: "alice", canRead: true, canAct: true, canManage: false, canManageForms: false, canReadForms: false };
const task = (change: Partial<TaskItem> = {}): TaskItem => ({ id: "task", title: "Purchase", assigneeId: "alice", actions: [], optionalFormActions: [], prefill: {}, status: "Open", revision: 1, history: [], ...change });
let host: HTMLDivElement;
let root: Root;
const navigate = vi.fn();
beforeEach(() => { window.history.replaceState(null, "", "/user-tasks"); host = document.body.appendChild(document.createElement("div")); root = createRoot(host); });
afterEach(() => { flushSync(() => root.unmount()); host.remove(); navigate.mockClear(); });

type TaskPart = { items: TaskItem[]; next?: string };

/** Renders the page on a backend that answers a list request with what `list` returns for its query. Returns the queries. */
function render(list: (query: URLSearchParams) => TaskPart | Promise<TaskPart>, user = alice, client = new QueryClient()) {
  const queries: URLSearchParams[] = [];
  const getJson = async (path: string) => {
    if (path.endsWith("identity")) return user;
    const url = new URL(path, location.origin);
    if (url.pathname !== "/tasks") return { items: [] };
    queries.push(url.searchParams);
    return list(url.searchParams);
  };
  const links = ["identity", "tasks", "task", "forms", "claim"].map(rel => ({ rel, href: rel }));
  const api = { backend: { baseUrl: "backend", http: { getJson } }, backendSession: { capabilities: { capabilities: [{ id: "elsa.api.user-tasks", contractVersion: "1", links }] } } } as unknown as ElsaStudioModuleApi;
  flushSync(() => root.render(<QueryClientProvider client={client}><TasksPage api={api} navigate={navigate} /></QueryClientProvider>));
  return queries;
}
const shows = (text: string) => vi.waitFor(() => expect(host.textContent).toContain(text));
const click = (name: string) => flushSync(() => [...host.querySelectorAll("button")].find(button => (button.getAttribute("aria-label") ?? button.textContent) === name)!.click());
const cells = (column: number) => [...host.querySelectorAll(`tbody tr td:nth-child(${column})`)].map(cell => cell.textContent);

it("loads further tasks with the server's cursor and starts over in another view", async () => {
  const queries = render(query => query.get("view") === "queue" ? { items: [task({ title: "Group work" })] }
    : query.has("after") ? { items: [task({ id: "second", title: "Travel" })] } : { items: [task()], next: "opaque+/=" });
  await shows("Purchase");
  click("Load more");
  await vi.waitFor(() => expect(cells(1)).toEqual(["Purchase", "Travel"]));
  expect(queries.at(-1)!.get("after")).toBe("opaque+/=");
  click("Group queue");
  await shows("Group work");
  expect(queries.at(-1)!.has("after")).toBe(false);
  expect(new URL(location.href).searchParams.get("view")).toBe("queue");
});

it("doesn't show the tasks of the previous view after another view fails to load", async () => {
  render(query => { if (query.get("view") === "queue") throw new Error("Queue unavailable"); return { items: [task()] }; });
  await shows("Purchase");
  click("Group queue");
  await shows("Queue unavailable");
  expect(host.textContent).not.toContain("Purchase");
});

it("names who holds each task", async () => {
  render(() => ({ items: [
    task({ id: "a", assigneeName: "Alice" }), task({ id: "b", assigneeId: "bob", assigneeName: "Bob Builder" }),
    task({ id: "c", assigneeId: undefined, groupId: "finance", groupName: "Finance team" }),
    task({ id: "d", assigneeId: undefined, groupId: "finance", claimantId: "dana", claimantName: "Dana" }),
    task({ id: "e", assigneeId: "carol", assigneeName: null }), task({ id: "f", assigneeId: undefined })
  ] }));
  await vi.waitFor(() => expect(cells(2)).toEqual(["You", "Bob Builder", "Finance team", "Dana", "carol", "Unassigned"]));
});

it("shows forms to a user who may only work with forms, and nothing to a user who may do neither", async () => {
  const none = { ...alice, canRead: false };
  let queries = render(() => ({ items: [] }), none);
  await shows("You don't have permission to view tasks.");
  expect(queries).toEqual([]);
  flushSync(() => root.render(null));
  queries = render(() => ({ items: [] }), { ...none, canReadForms: true });
  await shows("Task forms");
  expect(queries).toEqual([]);
});

it("offers all tasks to a manager only", async () => {
  render(() => ({ items: [] }));
  await shows("No tasks yet");
  expect(host.textContent).not.toContain("All tasks");
  flushSync(() => root.render(null));
  render(() => ({ items: [] }), { ...alice, canManage: true });
  await shows("All tasks");
});

it("opens a task and remembers in the history entry where to come back to", async () => {
  window.history.replaceState({ retained: "host history" }, "", "/user-tasks?view=queue&search=Purchase");
  render(() => ({ items: [task({ id: "opaque/id" })] }));
  await shows("1 task");
  flushSync(() => host.querySelector<HTMLAnchorElement>("tbody a")!.click());
  expect(navigate.mock.calls).toEqual([["/user-tasks/opaque%2Fid?view=queue&search=Purchase"]]);
  expect(new URL(location.href).search).toBe("?view=queue&search=Purchase&focusTask=opaque%2Fid");
  expect(window.history.state).toEqual({ retained: "host history" });
});

it("continues at the task the user comes back from, or at the search once it left the list", async () => {
  for (const [id, focused] of [["task", "A"], ["gone", "INPUT"]]) {
    window.history.replaceState(null, "", `/user-tasks?focusTask=${id}`);
    flushSync(() => root.render(null));
    render(() => ({ items: [task()] }));
    await vi.waitFor(() => expect(document.activeElement?.tagName).toBe(focused));
  }
});

it("comes back to a task beyond the first part of the list", async () => {
  const list = (query: URLSearchParams) => query.has("after") ? { items: [task({ id: "second", title: "Travel" })] } : { items: [task()], next: "more" };
  // The host's client takes an answer for fresh for a while.
  const client = new QueryClient({ defaultOptions: { queries: { staleTime: 30_000 } } });
  render(list, alice, client);
  await shows("Purchase");
  click("Load more");
  await shows("Travel");
  flushSync(() => root.render(null));

  window.history.replaceState(null, "", "/user-tasks?focusTask=second");
  const queries = render(list, alice, client);
  await vi.waitFor(() => expect(document.activeElement?.textContent).toBe("Travel"));
  await vi.waitFor(() => expect(queries.map(query => query.get("after"))).toEqual([null, "more"]));
});

it("hides the tasks once the server denies them", async () => {
  let denied = false;
  render(() => { if (denied) throw new StudioHttpError(403, "Forbidden"); return { items: [task()] }; });
  await shows("Purchase");
  denied = true;
  click("Refresh tasks");
  await shows("You don't have permission to view this list.");
  expect(host.textContent).not.toContain("Purchase");
});

it("doesn't bring back denied tasks when the user returns while the server fails", async () => {
  const client = new QueryClient();
  let failure: Error | undefined;
  const list = (query: URLSearchParams) => {
    if (failure) throw failure;
    return { items: [task({ title: query.get("view") === "queue" ? "Group work" : "Purchase" })] };
  };
  render(list, alice, client);
  await shows("Purchase");
  click("Group queue");
  await shows("Group work");
  failure = new StudioHttpError(403, "Forbidden");
  click("Refresh tasks");
  await shows("You don't have permission to view this list.");
  failure = new Error("Temporarily offline");
  click("Refresh tasks");
  await shows("Temporarily offline");
  expect(host.textContent).not.toContain("Group work");
  click("My tasks");
  expect(host.textContent).not.toContain("Purchase");
  flushSync(() => root.render(null));
  render(list, alice, client);
  expect(host.textContent).not.toContain("Purchase");
  await shows("Temporarily offline");
  expect(host.textContent).not.toContain("Purchase");
});

it("doesn't show earlier tasks while another view loads, once the server denies one view", async () => {
  let answer = async (): Promise<TaskPart> => ({ items: [task()] });
  render(() => answer());
  await shows("Purchase");
  answer = async () => { throw new StudioHttpError(403, "Forbidden"); };
  click("Group queue");
  await shows("You don't have permission to view this list.");
  answer = () => new Promise(() => {});
  click("History");
  expect(host.textContent).not.toContain("Purchase");
});

it("keeps the selected backend in the addresses of tasks and the inbox", () => {
  window.history.replaceState(null, "", "/user-tasks?backend=production&view=queue&search=Purchase");
  const browse = readTaskBrowseLocation(location.search);
  for (const path of [taskDetailPath("opaque/id", browse), taskCollectionPath(browse, "opaque/id")]) {
    const query = new URL(path, location.origin).searchParams;
    expect([query.get("backend"), query.get("view"), query.get("search")]).toEqual(["production", "queue", "Purchase"]);
  }
  replaceTaskBrowseLocation({ view: "mine", search: "" });
  expect(new URL(location.href).search).toBe("?backend=production");
});
