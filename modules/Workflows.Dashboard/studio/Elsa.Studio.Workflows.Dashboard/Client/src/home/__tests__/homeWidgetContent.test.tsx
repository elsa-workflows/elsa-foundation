import React from "react";
import { createRoot, type Root } from "react-dom/client";
import { flushSync } from "react-dom";
import { afterEach, describe, expect, it, vi } from "vitest";
import { AnonymousAuthProvider } from "@elsa-workflows/studio-sdk";
import { NeedsAttentionWidget, RecentRunsWidget, RecentWorkflowsWidget } from "../HomeListWidget";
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
    const host = render(<RecentWorkflowsWidget {...props} snapshot={[{ id: "definition / 1", name: "Order intake", lastModifiedAt: "2026-10-17T12:00:00Z" }]} />);
    const link = host.querySelector("a")!;
    expect(link.getAttribute("href")).toBe("/workflows/definitions?definition=definition%20%2F%201");
    expect(link.querySelector("time")?.dateTime).toBe("2026-10-17T12:00:00Z");
    link.click();
    expect(navigateStudioPath).toHaveBeenCalledWith(link.getAttribute("href"));
  });

  it("names a workflow's state only when it isn't published, and leaves an unreadable time out", () => {
    const host = render(<RecentWorkflowsWidget {...props} snapshot={[
      { id: "1", name: "Orders", publicationState: "Published", createdAt: "invalid date" },
      { id: "2", name: "Invoices", publicationState: "Draft" }
    ]} />);
    expect([...host.querySelectorAll("a")].map(link => link.textContent)).toEqual(["Orders", "InvoicesDraft"]);
  });

  it("separates technical run identity from its name and retains the run link and status", () => {
    const host = render(<RecentRunsWidget {...props} snapshot={[{ id: "run-1", name: "Order intake", status: "Completed", startedAt: "2026-10-17T12:00:00Z" }, { id: "run-2", name: "run-2", status: "Running" }]} />);
    expect([...host.querySelectorAll("strong")].map(name => name.textContent)).toEqual(["Order intake", "Workflow run"]);
    expect(host.querySelector("code")?.textContent).toBe("run-1");
    expect(host.querySelector("a")?.getAttribute("href")).toBe("/workflows/instances/run-1");
    expect(host.querySelector('[data-tone="success"]')?.textContent).toBe("Completed");
  });

  it("counts the runs that need attention, says what each needs and leads to all of them", () => {
    const runs = [{ id: "run-1", name: "Order intake", status: "Running" }, ...Array.from({ length: 4 }, (_, index) => ({ id: `failed-${index}`, name: "Invoices", status: "Faulted" }))];
    const host = render(<NeedsAttentionWidget {...props} snapshot={{ hasRuns: true, runs }} />);
    expect(host.querySelector("h3")?.textContent).toBe("5 runs need attention");
    expect([...host.querySelectorAll("li .studio-status-chip")].map(chip => chip.textContent)).toEqual(["Retry needed", "Faulted", "Faulted"]);
    expect(host.querySelector("header a")?.getAttribute("href")).toBe("/workflows/instances?needsAttention=true");
  });

  it.each([[1, "1 run needs attention"], [8, "8 or more runs need attention"]])("words the number of runs that need attention: %i", (count, title) => {
    const runs = Array.from({ length: count }, (_, index) => ({ id: String(index), name: "Orders", status: "Faulted" }));
    expect(render(<NeedsAttentionWidget {...props} snapshot={{ hasRuns: true, runs }} />).querySelector("h3")?.textContent).toBe(title);
  });

  it("is one line when no run needs attention, and nothing before the first run", () => {
    expect(render(<NeedsAttentionWidget {...props} snapshot={{ hasRuns: true, runs: [] }} />).textContent).toBe("No runs need attention");
    expect(render(<NeedsAttentionWidget {...props} snapshot={{ hasRuns: false, runs: [] }} />).childElementCount).toBe(0);
  });

  it("qualifies resource hrefs for copy and modified-click navigation", () => {
    window.history.replaceState({}, "", "/?backend=runtime");
    const host = render(<RecentRunsWidget {...props} snapshot={[{ id: "shared-id", name: "Runtime only", status: "Running" }]} />);
    expect(host.querySelector("a")?.getAttribute("href")).toBe("/workflows/instances/shared-id?backend=runtime");
  });
});
