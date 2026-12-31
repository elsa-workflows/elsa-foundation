import React from "react";
import { flushSync } from "react-dom";
import { createRoot, type Root } from "react-dom/client";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { StudioHttpError, type StudioEndpointContext } from "@elsa-workflows/studio-sdk";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { clearApiCapabilityCache } from "../../shared/capabilities";
import { setDialogs } from "../../shared/dialogs";
import { getRunListBackLocation } from "../runListLocation";
import { WorkflowRuns } from "../WorkflowRuns";

const confirm = vi.fn(async (_options: { title?: string; message: string }) => true);
const navigate = vi.fn();
const getJson = vi.fn<(url: string) => Promise<unknown>>();
const postJson = vi.fn<(url: string, body?: unknown) => Promise<unknown>>();
const deleteJson = vi.fn<(url: string) => Promise<unknown>>();
let links: { rel: string; href: string; templated?: boolean }[];
let answer: (query: URLSearchParams) => unknown;
let host: HTMLDivElement;
let root: Root;

beforeEach(() => {
  setDialogs({ confirm, prompt: async () => null, alert: async () => {} });
  links = [pageLink, deleteLink, cancelLink];
  answer = () => page([run("run-1")]);
  getJson.mockImplementation(async url => {
    if (url === "/capabilities") return { capabilities: [
      { id: "elsa.api.runtime", contractVersion: "1", links },
      { id: "elsa.api.workflow-design", contractVersion: "1", links: [
        { rel: "workflow-definitions", href: "design/workflows/definitions" },
        { rel: "workflow-definition", href: "design/workflows/definitions/{definitionId}", templated: true }
      ] }
    ] };
    if (url === "/design/workflows/definitions/definition-1") return { definition: { id: "definition-1", name: "Order intake" } };
    if (url.startsWith("/design/")) return { items: [{ id: "definition-1", name: "Order intake" }] };
    return answer(new URLSearchParams(url.split("?")[1]));
  });
  Element.prototype.scrollIntoView = vi.fn();
  host = document.body.appendChild(document.createElement("div"));
  root = createRoot(host);
});

afterEach(() => {
  flushSync(() => root.unmount());
  host.remove();
  clearApiCapabilityCache();
  vi.resetAllMocks();
  confirm.mockResolvedValue(true);
  window.history.replaceState({}, "", "/");
});

describe("Runs", () => {
  it("names the workflow and opens the run with the way back to the same list", async () => {
    show("?status=Completed");
    await settled("Order intake");

    host.querySelector<HTMLElement>("tbody tr")!.click();

    expect(navigate).toHaveBeenCalledWith(`/workflows/instances/run-1?${new URLSearchParams({ returnTo: "/workflows/instances?status=Completed" })}`);
  });

  it("reads its filters from the address, sends them to the server and keeps the address in step", async () => {
    show("?status=Faulted&correlationId=order-7");
    await settled("run-1");
    expect(lastRequest()).toMatchObject({ status: "Faulted", correlationId: "order-7" });

    choose("Status", "Running");
    button("Needs attention").click();

    await vi.waitFor(() => expect(lastRequest()).toMatchObject({ status: "Running", needsAttention: "true", correlationId: "order-7" }));
    expect(window.location.search).toBe("?needsAttention=true&status=Running&correlationId=order-7");
  });

  it("shows every run for an address that does not ask for the ones that need attention", async () => {
    show("?needsAttention=false");
    await settled("run-1");
    expect(lastRequest()).toEqual({ take: "50" });
    expect(button("All").getAttribute("aria-selected")).toBe("true");
  });

  it("clears every filter at once", async () => {
    show("?status=Faulted&correlationId=order-7");
    await settled("run-1");
    button("Clear filters").click();
    await vi.waitFor(() => expect(lastRequest()).toEqual({ take: "50" }));
    expect(window.location.search).toBe("");
  });

  it("shows a human-readable Workflow filter chip and removes it cleanly", async () => {
    show("?definitionId=definition-1");
    await settled("Order intake");
    await vi.waitFor(() => expect(host.querySelector(".studio-active-filters")?.textContent).toContain("Workflow: Order intake"));
    host.querySelector<HTMLButtonElement>('button[aria-label="Remove Workflow: Order intake"]')!.click();
    await vi.waitFor(() => expect(lastRequest().definitionId).toBeUndefined());
    expect(window.location.search).toBe("");
  });

  it("follows the browser back to an earlier list", async () => {
    show("?status=Faulted");
    await settled("run-1");

    window.history.replaceState({}, "", "/workflows/instances");
    flushSync(() => { window.dispatchEvent(new PopStateEvent("popstate")); });

    await vi.waitFor(() => expect(lastRequest().status).toBeUndefined());
  });

  it("searches on past parts in which the server found no match yet", async () => {
    answer = query => query.get("cursor") ? page([run("late-match")]) : page([], "further");
    show();
    await settled("late-match");
  });

  it("says of a running run that somebody can retry a failed activity", async () => {
    answer = () => page([run("waiting", { status: "Running", needsAttention: true }), run("busy", { status: "Running", needsAttention: false }), run("failed", { status: "Faulted", needsAttention: true })]);
    show("?needsAttention=true");
    await vi.waitFor(() => expect(["waiting", "busy", "failed"].map(id => row(id).children[2].textContent)).toEqual(["Running Retry needed", "Running", "Faulted"]));
  });

  it("hides what it loaded once the server denies access", async () => {
    show();
    await settled("run-1");
    answer = () => { throw new StudioHttpError(403, "Forbidden"); };
    button("Refresh runs").click();
    await settled("You don't have permission to view this list.");
    expect(host.querySelector("table")).toBeNull();
  });

  it("offers only the actions that the server and the run allow", async () => {
    answer = () => page([run("running", { status: "Running" }), run("done"), run("others", { status: "Running", canManage: false })]);
    show();
    await settled("others");
    await vi.waitFor(async () => expect(await menu("running")).toEqual(["Open executable", "Cancel run", "Delete"]));
    expect(await menu("done")).toEqual(["Open executable", "Delete"]);
    expect(await menu("others")).toEqual(["Open executable"]);
    expect(checkbox("others")).toBeNull();
  });

  it("offers neither deletion nor cancellation when the server supports neither", async () => {
    links = [pageLink];
    answer = () => page([run("running", { status: "Running" })]);
    show();
    await settled("running");
    expect(await menu("running")).toEqual(["Open executable"]);
    expect(host.querySelector("input[type=checkbox]")).toBeNull();
  });

  it("deletes the selected runs and keeps those selected that the server refused", async () => {
    answer = () => page([run("first"), run("second"), run("third")]);
    deleteJson.mockImplementation(async url => {
      if (url.endsWith("second")) throw new Error("The run is locked.");
      answer = () => page([run("second"), run("third")]);
      return { workflowExecutionId: "first", status: "Deleted" };
    });
    show();
    await vi.waitFor(() => expect(checkbox("first")).not.toBeNull());
    checkbox("first")!.click();
    checkbox("second")!.click();
    expect(host.textContent).toContain("2 runs selected");

    button("Delete").click();

    await settled("1 run deleted. 1 run could not be deleted.");
    expect(confirm.mock.calls[0][0].message).toContain("Order intake (first)\nOrder intake (second)\n\n");
    expect(host.textContent).toContain("Order intake (second): The run is locked.");
    expect(row("first")).toBeUndefined();
    expect(checkbox("second")!.checked).toBe(true);
    expect(checkbox("third")!.checked).toBe(false);

    button("Needs attention").click();
    await vi.waitFor(() => expect(host.textContent).not.toContain("could not be deleted"));
  });

  it("retries the selected runs that wait for it and tells which ones the server refused", async () => {
    links = [pageLink, deleteLink, retryLink];
    answer = () => page([run("first", { status: "Running", needsAttention: true }), run("second", { status: "Running", needsAttention: true }), run("done")]);
    postJson.mockResolvedValue([{ workflowExecutionId: "first", status: "Requested" }, { workflowExecutionId: "second", status: "NothingToRetry" }]);
    show();
    await vi.waitFor(() => expect(checkbox("done")).not.toBeNull());
    for (const id of ["first", "second", "done"]) checkbox(id)!.click();
    await vi.waitFor(() => expect(button("Retry failed activities (2 of 3 runs)")).toBeDefined());

    button("Retry failed activities (2 of 3 runs)").click();

    await settled('Retry requested for 1 run. Refresh the list to see how it went. 1 run could not be retried.');
    expect(postJson).toHaveBeenCalledTimes(1);
    expect(postJson).toHaveBeenCalledWith("/runtime/workflows/instances/retry",
      { workflowExecutionIds: ["first", "second"], operationId: expect.any(String), reason: "Retried from Studio" });
    expect(host.textContent).toContain("Order intake (second): No failed activity waits for a retry anymore.");
    expect(["first", "second", "done"].map(id => checkbox(id)!.checked)).toEqual([false, true, true]);
  });

  it("shows a retried run as requested until the list had time to catch up", async () => {
    links = [pageLink, retryLink];
    answer = () => page([run("fixed", { status: "Running", needsAttention: true }), run("broken", { status: "Running", needsAttention: true })]);
    postJson.mockResolvedValue(["fixed", "broken"].map(workflowExecutionId => ({ workflowExecutionId, status: "Requested" })));
    show();
    await vi.waitFor(() => expect(checkbox("broken")).not.toBeNull());
    for (const id of ["fixed", "broken"]) checkbox(id)!.click();
    await vi.waitFor(() => expect(button("Retry failed activities")).toBeDefined());

    button("Retry failed activities").click();

    await vi.waitFor(() => expect(row("fixed")!.textContent).toContain("Retry requested"));
    expect(row("broken")!.textContent).toContain("Retry requested");
    expect(await menu("broken")).toEqual(["Open executable"]);
    answer = () => page([run("fixed", { status: "Completed" }), run("broken", { status: "Running", needsAttention: true })]);
    await vi.waitFor(() => expect(row("broken")!.textContent).toContain("Retry needed"), 4000);
    expect(row("fixed")!.textContent).toContain("Completed");
    expect(row("fixed")!.textContent).not.toContain("Retry");
  });

  it("keeps a retried run as requested when another one is retried meanwhile", async () => {
    links = [pageLink, retryLink];
    const waiting = () => page([run("first", { status: "Running", needsAttention: true }), run("second", { status: "Running", needsAttention: true })]);
    answer = waiting;
    postJson.mockImplementation(async (_, body) =>
      (body as { workflowExecutionIds: string[] }).workflowExecutionIds.map(workflowExecutionId => ({ workflowExecutionId, status: "Requested" })));
    show();
    await vi.waitFor(async () => expect(await menu("first")).toContain("Retry failed activities"));
    await pick("first", "Retry failed activities");
    await vi.waitFor(() => expect(row("first")!.textContent).toContain("Retry requested"));

    // The second retry is answered while the list refreshes for the first one.
    let refreshed: (() => void) | undefined;
    answer = () => new Promise(resolve => { refreshed = () => resolve(waiting()); });
    await vi.waitFor(() => expect(refreshed).toBeDefined(), 4000);
    await pick("second", "Retry failed activities");
    await vi.waitFor(() => expect(row("second")!.textContent).toContain("Retry requested"));
    answer = waiting;
    refreshed!();

    await settled("Retry requested for 1 run.");
    // The refresh for the first retry has ended by now, and the one for the second is still to come.
    await new Promise(resolve => setTimeout(resolve, 500));
    expect(["first", "second"].map(id => row(id)!.textContent!.includes("Retry requested"))).toEqual([true, true]);
    await vi.waitFor(() => expect(row("second")!.textContent).toContain("Retry needed"), 4000);
  });

  it("asks again, for the same operation, for the runs that got no answer or came too late", async () => {
    links = [pageLink, retryLink];
    answer = () => page([run("first", { status: "Running", needsAttention: true }), run("second", { status: "Running", needsAttention: true })]);
    postJson.mockRejectedValueOnce(new StudioHttpError(503, "Unavailable"))
      .mockResolvedValueOnce([{ workflowExecutionId: "first", status: "Requested" }, { workflowExecutionId: "second", status: "Busy" }])
      .mockRejectedValueOnce(new TypeError("Failed to fetch"));
    show();
    await vi.waitFor(() => expect(checkbox("second")).not.toBeNull());
    for (const id of ["first", "second"]) checkbox(id)!.click();
    await vi.waitFor(() => expect(button("Retry failed activities")).toBeDefined());

    button("Retry failed activities").click();

    await vi.waitFor(() => expect(host.textContent).toContain("1 run could not be confirmed as retried."), 4000);
    expect(host.textContent).toContain("Order intake (second): The server didn't answer. Check the run before you try again.");
    const bodies = postJson.mock.calls.map(([, body]) => body as { workflowExecutionIds: string[]; operationId: string });
    expect(bodies.map(body => body.workflowExecutionIds)).toEqual([["first", "second"], ["first", "second"], ["second"]]);
    expect(new Set(bodies.map(body => body.operationId)).size).toBe(1);
  });

  it("stops at a refusal and says so, and gives the actions back", async () => {
    links = [pageLink, retryLink];
    const ids = Array.from({ length: 26 }, (_, index) => `run-${index}`);
    answer = () => page(ids.map(id => run(id, { status: "Running", needsAttention: true })));
    postJson.mockRejectedValue(new StudioHttpError(403, "Forbidden"));
    show();
    await vi.waitFor(() => expect(checkbox("run-25")).not.toBeNull());
    for (const id of ids) checkbox(id)!.click();
    await vi.waitFor(() => expect(button("Retry failed activities")).toBeDefined());

    button("Retry failed activities").click();

    await settled("26 runs could not be retried.");
    expect(host.textContent).toContain("Order intake (run-25): Not sent. ");
    expect(postJson).toHaveBeenCalledTimes(1);
    await vi.waitFor(() => expect(button("Retry failed activities").hasAttribute("disabled")).toBe(false));
  });

  it("gives the actions back when the server no longer offers the retry", async () => {
    links = [pageLink, retryLink];
    answer = () => page([run("waiting", { status: "Running", needsAttention: true })]);
    show();
    await vi.waitFor(async () => expect(await menu("waiting")).toContain("Retry failed activities"));
    links = [pageLink];
    clearApiCapabilityCache();

    await pick("waiting", "Retry failed activities");

    await settled("1 run could not be retried.");
    await vi.waitFor(async () => expect(await disabledItems("waiting")).toEqual([]));
    expect(postJson).not.toHaveBeenCalled();
  });

  it("offers a retry only for runs that wait for one, also when runs can't be deleted", async () => {
    links = [pageLink, retryLink];
    answer = () => page([run("waiting", { status: "Running", needsAttention: true }), run("failed", { status: "Faulted", needsAttention: true }), run("others", { status: "Running", needsAttention: true, canManage: false })]);
    show();
    await vi.waitFor(() => expect(checkbox("waiting")).not.toBeNull());
    expect([checkbox("failed"), checkbox("others")]).toEqual([null, null]);
    expect(await menu("waiting")).toEqual(["Open executable", "Retry failed activities"]);
    expect(await menu("failed")).toEqual(["Open executable"]);
  });

  it("drops the selection when the list changes", async () => {
    show();
    await vi.waitFor(() => expect(checkbox("run-1")).not.toBeNull());
    checkbox("run-1")!.click();
    choose("Status", "Completed");
    await vi.waitFor(() => expect(host.textContent).not.toContain("selected"));
  });

  it("deletes nothing when the confirmation is declined", async () => {
    confirm.mockResolvedValue(false);
    show();
    await vi.waitFor(async () => expect(await menu("run-1")).toContain("Delete"));
    await pick("run-1", "Delete");
    await vi.waitFor(() => expect(confirm).toHaveBeenCalled());
    expect(deleteJson).not.toHaveBeenCalled();
  });

  it("cancels a run and shows its new status", async () => {
    answer = () => page([run("run-1", { status: "Running" })]);
    postJson.mockImplementation(async () => { answer = () => page([run("run-1", { status: "Cancelled" })]); return { workflowExecutionId: "run-1", status: "Cancelled" }; });
    show();
    await vi.waitFor(async () => expect(await menu("run-1")).toContain("Cancel run"));
    await pick("run-1", "Cancel run");
    await settled("Workflow run run-1 was cancelled.");
    await vi.waitFor(() => expect(row("run-1").textContent).toContain("Cancelled"));
  });

  it.each([
    [new StudioHttpError(409, "This run has already ended."), "Workflow run run-1 was not cancelled. This run has already ended."],
    [new TypeError("Failed to fetch"), "Studio could not confirm that workflow run run-1 was cancelled. Failed to fetch"]
  ])("tells a refused cancellation from one without an answer, and reloads the runs", async (failure, message) => {
    answer = () => page([run("run-1", { status: "Running" })]);
    postJson.mockRejectedValue(failure);
    show();
    await vi.waitFor(async () => expect(await menu("run-1")).toContain("Cancel run"));
    const before = requests().length;
    await pick("run-1", "Cancel run");
    await settled(message);
    await vi.waitFor(() => expect(requests().length).toBeGreaterThan(before));
  });

  it("holds Cancel and Delete while a cancellation is sent, but not after the tab was hidden meanwhile", async () => {
    answer = () => page([run("run-1", { status: "Running" }), run("run-2", { status: "Running" })]);
    postJson.mockReturnValue(new Promise(() => {}));
    show();
    await vi.waitFor(async () => expect(await menu("run-1")).toContain("Cancel run"));
    await pick("run-1", "Cancel run");
    await vi.waitFor(() => expect(postJson).toHaveBeenCalled());
    expect(await disabledItems("run-2")).toEqual(["Cancel run", "Delete"]);

    render("hidden");
    render("visible");
    await vi.waitFor(async () => expect(await disabledItems("run-2")).toEqual([]));
  });

  it("returns from a run only to the Runs list", () => {
    expect(getRunListBackLocation("/workflows/instances?status=Faulted&unknown=1")).toBe("/workflows/instances?status=Faulted");
    for (const other of [null, "/workflows/instances/run-1", "//evil.example/workflows/instances", "https://evil.example", "/workflows/instances?status=Faulted#x"])
      expect(getRunListBackLocation(other)).toBe("/workflows/instances");
  });
});

const pageLink = { rel: "workflow-instances-page", href: "runtime/workflows/instances/page" };
const deleteLink = { rel: "workflow-instance-delete", href: "runtime/workflows/instances/{workflowExecutionId}", templated: true };
const retryLink = { rel: "workflow-instances-retry", href: "runtime/workflows/instances/retry" };
const cancelLink = { rel: "workflow-instance-cancel", href: "runtime/workflows/instances/{workflowExecutionId}/cancel", templated: true };

function run(workflowExecutionId: string, overrides: Record<string, unknown> = {}) {
  return {
    workflowExecutionId, artifactId: "artifact-1", definitionId: "definition-1", definitionVersionId: "version-1", artifactVersion: "1.0.0",
    status: "Completed", createdAt: "2026-07-01T00:00:00Z", activityCount: 1, incidentCount: 0, ...overrides
  };
}

function page(items: unknown[], nextCursor: string | null = null) {
  return { items, nextCursor };
}

let queries: QueryClient;
let context: StudioEndpointContext;

function show(search = "") {
  window.history.replaceState({}, "", `/workflows/instances${search}`);
  queries = new QueryClient();
  context = { baseUrl: "test://runs", http: { getJson, postJson, deleteJson } } as unknown as StudioEndpointContext;
  render("visible");
}

function render(mode: "visible" | "hidden") {
  flushSync(() => root.render(<QueryClientProvider client={queries}>
    <React.Activity mode={mode}><WorkflowRuns context={context} navigate={navigate} /></React.Activity>
  </QueryClientProvider>));
}

const settled = (text: string) => vi.waitFor(() => expect(host.textContent).toContain(text));
const requests = () => getJson.mock.calls.map(([url]) => url).filter(url => url.includes("instances/page"));
const lastRequest = () => Object.fromEntries(new URLSearchParams(requests().at(-1)!.split("?")[1]));
const row = (id: string) => [...host.querySelectorAll<HTMLElement>("tbody tr")].find(item => item.querySelector(`[aria-label$="(${id})"]`))!;
const checkbox = (id: string) => host.querySelector<HTMLInputElement>(`input[aria-label="Select Order intake (${id})"]`);
const button = (name: string) => [...host.querySelectorAll<HTMLElement>("button, [role=tab], [role=radio]")].find(item => (item.getAttribute("aria-label") ?? item.textContent!.trim()) === name)!;

function choose(label: string, value: string) {
  const select = [...host.querySelectorAll("select")].find(item => item.labels![0]?.textContent === label)!;
  flushSync(() => { select.value = value; select.dispatchEvent(new Event("change", { bubbles: true })); });
}

async function openMenu(id: string) {
  row(id).querySelector<HTMLElement>("button[aria-haspopup=menu]")!.click();
  return vi.waitFor(() => { const items = [...document.querySelectorAll<HTMLElement>("[role=menuitem]")]; expect(items.length).toBeGreaterThan(0); return items; });
}

async function menu(id: string, include: (item: HTMLElement) => boolean = () => true) {
  const names = (await openMenu(id)).filter(include).map(item => item.textContent!.trim());
  document.querySelector("[role=menu]")!.dispatchEvent(new KeyboardEvent("keydown", { key: "Escape", bubbles: true }));
  await vi.waitFor(() => expect(document.querySelector("[role=menu]")).toBeNull());
  return names;
}

const disabledItems = (id: string) => menu(id, item => item.getAttribute("aria-disabled") === "true" || (item as HTMLButtonElement).disabled);

async function pick(id: string, name: string) {
  (await openMenu(id)).find(item => item.textContent!.trim() === name)!.click();
}
