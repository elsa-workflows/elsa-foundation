import React from "react";
import { createRoot, type Root } from "react-dom/client";
import { flushSync } from "react-dom";
import { afterEach, describe, expect, it, vi } from "vitest";
import { AnonymousAuthProvider } from "@elsa-workflows/studio-sdk";
import { NeedsAttentionWidget, QuickActionsWidget, RecentRunsWidget, RecentWorkflowsWidget } from "../HomeListWidget";
import { navigateStudioPath } from "../homeData";

vi.mock("../homeData", async importOriginal => ({
  ...await importOriginal<typeof import("../homeData")>(),
  navigateStudioPath: vi.fn()
}));

const mounted: Array<{ root: Root; container: HTMLDivElement }> = [];
afterEach(() => {
  for (const { root, container } of mounted.splice(0)) {
    flushSync(() => root.unmount());
    container.remove();
  }
  vi.clearAllMocks();
  window.history.replaceState({},"","/");
});

function render(content: React.ReactNode) {
  const container = document.createElement("div");
  document.body.append(container);
  const root = createRoot(container);
  mounted.push({ root, container });
  flushSync(() => root.render(<AnonymousAuthProvider>{content}</AnonymousAuthProvider>));
  return container;
}

const props = { settings: undefined, size: "medium" as const };

describe("Home widget content", () => {
  it("opens a recent definition through the supported query route", () => {
    const host = render(<RecentWorkflowsWidget {...props} snapshot={[{ id: "definition / 1", name: "Order intake", description: "Receive and acknowledge an order", lastModifiedAt: "2026-10-17T12:00:00Z" }]} />);
    const link = host.querySelector<HTMLAnchorElement>(".home-record")!;
    expect(link.getAttribute("href")).toBe("/workflows/definitions?definition=definition%20%2F%201");
    expect(link.textContent).toContain("Order intake");
    expect(link.textContent).toContain("Receive and acknowledge an order");
    expect(link.querySelector("time")?.dateTime).toBe("2026-10-17T12:00:00Z");
    link.click();
    expect(navigateStudioPath).toHaveBeenCalledWith(link.getAttribute("href"));
  });

  it("keeps unknown metadata out of a workflow row and bounds the preview list", () => {
    const host = render(<RecentWorkflowsWidget {...props} snapshot={Array.from({ length: 12 }, (_, index) => ({ id: String(index), name: `Workflow ${index}`, createdAt: "invalid date" }))} />);
    expect(host.querySelectorAll(".home-record")).toHaveLength(4);
    expect(host.querySelector("time")).toBeNull();
    expect(host.querySelector(".home-browse-link")?.getAttribute("href")).toBe("/workflows/definitions");
    expect(host.textContent).not.toContain("Invalid Date");
  });

  it("separates technical run identity from its name and retains the run link and status", () => {
    const host = render(<RecentRunsWidget {...props} snapshot={[{ id: "run-1", name: "Order intake", status: "Completed", startedAt: "2026-10-17T12:00:00Z" }, { id: "run-2", name: "run-2", status: "Running" }]} />);
    expect(host.querySelectorAll(".home-record-title")[0]?.textContent).toBe("Order intake");
    expect(host.querySelectorAll(".home-record-title")[1]?.textContent).toBe("Workflow run");
    expect(host.querySelector(".home-record-id")?.textContent).toBe("run-1");
    expect(host.querySelector(".home-record")?.getAttribute("href")).toBe("/workflows/instances/run-1");
    expect(host.querySelector('[data-tone="success"]')).not.toBeNull();
    expect(host.textContent).toContain("Completed");
  });

  it("says what a run that is still running needs", () => {
    const host = render(<NeedsAttentionWidget {...props} snapshot={[{ id: "run-1", name: "Order intake", status: "Running" }]} />);
    expect(host.textContent).toContain("Retry needed");
    expect(host.textContent).toContain("Running");
    expect(host.textContent).not.toContain("All clear");
  });

  it("leads to every run that needs attention", () => {
    const host = render(<NeedsAttentionWidget {...props} snapshot={[{ id: "run-1", name: "Order intake", status: "Faulted", completedAt: "2026-10-17T12:00:00Z" }]} />);
    expect(host.querySelector(".home-browse-link")?.getAttribute("href")).toBe("/workflows/instances?needsAttention=true");
    expect(host.querySelector("time")?.textContent).toMatch(/^Ended /);
  });

  it("offers a clear empty state and actionable shortcuts", () => {
    const host = render(<><NeedsAttentionWidget {...props} snapshot={[]} /><QuickActionsWidget /></>);
    expect(host.querySelector('[role="status"]')?.textContent).toContain("All clear");
    expect(host.querySelectorAll(".home-action")).toHaveLength(2);
    expect(host.querySelector(".home-action-shortcut")?.getAttribute("href")).toBe("/workflows/instances");
  });
  it("omits the runtime shortcut when only authoring is supported",() => {
    const host=render(<QuickActionsWidget runtimeAvailable={false} />);
    expect(host.querySelectorAll(".home-action")).toHaveLength(2);expect(host.querySelector(".home-action-shortcut")).toBeNull();
  });
  it("omits the activities card when the server has no reusable activities", () => {
    const host = render(<QuickActionsWidget activitiesAvailable={false} />);
    expect([...host.querySelectorAll(".home-action")].map(card => card.getAttribute("href"))).toEqual(["/workflows/definitions"]);
  });
  it("qualifies resource hrefs for copy and modified-click navigation",() => {
    window.history.replaceState({},"","/?backend=runtime");
    const host=render(<RecentRunsWidget {...props} snapshot={[{id:"shared-id",name:"Runtime only",status:"Running"}]} />);
    expect(host.querySelector(".home-record")?.getAttribute("href")).toBe("/workflows/instances/shared-id?backend=runtime");
  });

});
