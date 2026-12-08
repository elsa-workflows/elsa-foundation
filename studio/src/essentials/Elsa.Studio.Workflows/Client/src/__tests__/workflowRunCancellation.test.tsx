import React from "react";
import { flushSync } from "react-dom";
import { createRoot, type Root } from "react-dom/client";
import { StudioHttpError, type StudioEndpointContext } from "@elsa-workflows/studio-sdk";
import { afterEach, describe, expect, it, vi } from "vitest";
import { clearApiCapabilityCache } from "../api/capabilities";
import { WorkflowInstances } from "../workflow-editor/WorkflowInstances";
import { setDialogs } from "../workflow-editor/dialogs";

const confirmRuns = vi.fn(async (_options: { title?: string; message: string; confirmLabel?: string; cancelLabel?: string; tone?: string }) => false);
setDialogs({ confirm: confirmRuns, prompt: async () => null, alert: async () => {} });

let mounted: { root: Root; container: HTMLDivElement } | null = null;

afterEach(() => {
  clearApiCapabilityCache();
  confirmRuns.mockReset().mockResolvedValue(false);
  vi.restoreAllMocks();
  if (mounted) {
    flushSync(() => mounted!.root.unmount());
    mounted.container.remove();
    mounted = null;
  }
  document.body.querySelectorAll("[role='menu']").forEach(menu => menu.remove());
  window.history.replaceState({}, "", "/");
});

describe("Runs list Cancel (#6212)", () => {
  it("offers Cancel run for running and suspended rows only, beside Delete", async () => {
    const getJson = vi.fn(async (url: string) => url === "/capabilities" ? allCapabilities : runs(["running-run", "Running"], ["suspended-run", "Suspended"], ["done-run", "Completed"]));
    const container = render(context(getJson));
    await waitFor(() => expect(container.textContent).toContain("done-run"));

    expect(await menuItems(container, "running-run")).toEqual(["Cancel run", "Delete"]);
    expect(await menuItems(container, "suspended-run")).toEqual(["Cancel run", "Delete"]);
    expect(await menuItems(container, "done-run")).toEqual(["Delete"]);
  });

  it("confirms the exact run, cancels it, reports the outcome and shows it Cancelled", async () => {
    let status = "Running";
    const getJson = vi.fn(async (url: string) => url === "/capabilities" ? allCapabilities : runs(["running-run", status]));
    const postJson = vi.fn(async () => {
      status = "Cancelled";
      return { workflowExecutionId: "running-run", status: "Cancelled" };
    });
    confirmRuns.mockResolvedValue(true);
    const container = render(context(getJson, postJson));
    await waitFor(() => expect(container.textContent).toContain("running-run"));

    await selectMenuItem(container, "running-run", "Cancel run");

    await waitFor(() => expect(container.querySelector(".wf-run-cancellation-feedback")?.textContent).toBe("Workflow run running-run was cancelled."));
    expect(confirmRuns).toHaveBeenCalledWith({
      title: "Cancel workflow run running-run?",
      message: "The run stops now and is marked Cancelled. Activities that have not finished will not run. This cannot be undone.",
      confirmLabel: "Cancel run",
      cancelLabel: "Keep running",
      tone: "danger"
    });
    expect(postJson).toHaveBeenCalledWith("/runtime/workflows/instances/running-run/cancel", {}, expect.objectContaining({ signal: expect.any(AbortSignal) }));
    expect(container.querySelector(".wf-run-cancellation-feedback")?.getAttribute("role")).toBe("status");
    await waitFor(() => expect(container.querySelector(".wf-grid-row")?.getAttribute("aria-label")).toContain("· Cancelled"));
    expect(await menuItems(container, "running-run")).toEqual(["Delete"]);
  });

  it("sends nothing when the confirmation is declined", async () => {
    const getJson = vi.fn(async (url: string) => url === "/capabilities" ? allCapabilities : runs(["running-run", "Running"]));
    const postJson = vi.fn(async () => ({ workflowExecutionId: "running-run", status: "Cancelled" }));
    const container = render(context(getJson, postJson));
    await waitFor(() => expect(container.textContent).toContain("running-run"));

    await selectMenuItem(container, "running-run", "Cancel run");
    await waitFor(() => expect(confirmRuns).toHaveBeenCalledTimes(1));
    await new Promise(resolve => setTimeout(resolve, 0));

    expect(postJson).not.toHaveBeenCalled();
    expect(container.querySelector(".wf-run-cancellation-feedback")).toBeNull();
    expect(await menuItems(container, "running-run")).toEqual(["Cancel run", "Delete"]);
  });

  it("shows the server's reason when Runtime refuses, and reloads the runs to show their status", async () => {
    const getJson = vi.fn(async (url: string) => url === "/capabilities" ? allCapabilities : runs(["running-run", "Running"]));
    const postJson = vi.fn(async () => {
      throw new StudioHttpError(409, "This run has already ended. Only running or suspended runs can be cancelled.");
    });
    confirmRuns.mockResolvedValue(true);
    const container = render(context(getJson, postJson));
    await waitFor(() => expect(container.textContent).toContain("running-run"));

    await selectMenuItem(container, "running-run", "Cancel run");

    await waitFor(() => expect(container.querySelector(".wf-run-cancellation-feedback")).not.toBeNull());
    const feedback = container.querySelector(".wf-run-cancellation-feedback")!;
    expect(feedback.getAttribute("role")).toBe("alert");
    expect(feedback.textContent).toBe("Workflow run running-run was not cancelled. This run has already ended. Only running or suspended runs can be cancelled.");
    await waitFor(() => expect(getJson.mock.calls.filter(([url]) => url.includes("instances/page"))).toHaveLength(2));
  });

  it("keeps focus on the page when the cancelled row has nothing left to offer", async () => {
    let status = "Running";
    const getJson = vi.fn(async (url: string) => url === "/capabilities" ? cancellationCapabilities : runs(["running-run", status]));
    const postJson = vi.fn(async () => {
      status = "Cancelled";
      return { workflowExecutionId: "running-run", status: "Cancelled" };
    });
    confirmRuns.mockResolvedValue(true);
    const container = render(context(getJson, postJson));
    await waitFor(() => expect(container.textContent).toContain("running-run"));
    const trigger = container.querySelector<HTMLButtonElement>("button[aria-label='Actions for workflow run running-run']")!;
    trigger.focus();

    await selectMenuItem(container, "running-run", "Cancel run");

    await waitFor(() => expect(container.querySelector("button[aria-label='Actions for workflow run running-run']")).toBeNull());
    await waitFor(() => expect(document.activeElement?.getAttribute("aria-label")).toBe("Refresh workflow runs"));
  });

  it("holds Delete while a cancellation is being sent", async () => {
    let finish!: () => void;
    const getJson = vi.fn(async (url: string) => url === "/capabilities" ? allCapabilities : runs(["running-run", "Running"], ["other-run", "Running"]));
    const postJson = vi.fn(() => new Promise(resolve => { finish = () => resolve({ workflowExecutionId: "running-run", status: "Cancelled" }); }));
    confirmRuns.mockResolvedValue(true);
    const container = render(context(getJson, postJson));
    await waitFor(() => expect(container.textContent).toContain("other-run"));

    await selectMenuItem(container, "running-run", "Cancel run");
    await waitFor(() => expect(postJson).toHaveBeenCalledTimes(1));

    const menu = await openMenu(container, "other-run");
    const items = [...menu.querySelectorAll<HTMLElement>("[role='menuitem']")];
    expect(items.map(item => [item.textContent?.trim(), item.getAttribute("aria-disabled") === "true" || item.hasAttribute("disabled") || item.hasAttribute("data-disabled")]))
      .toEqual([["Cancel run", true], ["Delete", true]]);
    flushSync(() => menu.dispatchEvent(new KeyboardEvent("keydown", { key: "Escape", bubbles: true })));
    finish();
    await waitFor(() => expect(container.querySelector(".wf-run-cancellation-feedback")?.textContent).toBe("Workflow run running-run was cancelled."));
  });

  it("offers no Cancel when the host does not advertise it", async () => {
    const getJson = vi.fn(async (url: string) => url === "/capabilities" ? deletionCapabilities : runs(["running-run", "Running"]));
    const container = render(context(getJson));
    await waitFor(() => expect(container.textContent).toContain("running-run"));

    expect(await menuItems(container, "running-run")).toEqual(["Delete"]);
  });

  it("shows an Actions column for Cancel alone, with a menu only on rows it applies to", async () => {
    const getJson = vi.fn(async (url: string) => url === "/capabilities" ? cancellationCapabilities : runs(["running-run", "Running"], ["done-run", "Completed"]));
    const container = render(context(getJson));
    await waitFor(() => expect(container.textContent).toContain("done-run"));

    expect([...container.querySelectorAll("[role='columnheader']")].map(header => header.textContent)).toContain("Actions");
    expect(container.querySelector(".wf-instance-grid")?.classList.contains("wf-instance-grid--actions")).toBe(true);
    expect(await menuItems(container, "running-run")).toEqual(["Cancel run"]);
    expect(container.querySelector("button[aria-label='Actions for workflow run done-run']")).toBeNull();
    expect(container.querySelector("input[type='checkbox']")).toBeNull();
  });
});

function render(contextValue: StudioEndpointContext) {
  const container = document.createElement("div");
  document.body.appendChild(container);
  const root = createRoot(container);
  mounted = { root, container };
  flushSync(() => root.render(<WorkflowInstances context={contextValue} navigate={() => {}} />));
  return container;
}

function context(getJson: (url: string) => Promise<unknown>, postJson: (url: string, body: unknown, init?: unknown) => Promise<unknown> = async () => ({})) {
  return {
    baseUrl: `test://run-cancellation-${Math.random()}`,
    http: { getJson, postJson: vi.fn(postJson), deleteJson: vi.fn(async () => ({})) }
  } as unknown as StudioEndpointContext;
}

function runs(...rows: Array<[string, string]>) {
  const items = rows.map(([workflowExecutionId, status]) => ({
    workflowExecutionId,
    artifactId: "artifact-1",
    definitionId: "definition-1",
    definitionVersionId: "version-1",
    artifactVersion: "1.0.0",
    artifactHash: "sha256:test",
    status,
    createdAt: "2026-07-01T00:00:00Z",
    activityCount: 1,
    incidentCount: 0
  }));
  return { items, previousCursor: null, nextCursor: null, hasPrevious: false, hasNext: false, count: items.length, totalCount: items.length };
}

async function openMenu(container: HTMLElement, run: string) {
  const trigger = container.querySelector<HTMLButtonElement>(`button[aria-label='Actions for workflow run ${run}']`);
  if (!trigger) throw new Error(`No actions for ${run}`);
  flushSync(() => trigger.click());
  await waitFor(() => expect(document.body.querySelector("[role='menu']")).not.toBeNull());
  return document.body.querySelector<HTMLElement>("[role='menu']")!;
}

async function menuItems(container: HTMLElement, run: string) {
  const menu = await openMenu(container, run);
  const labels = [...menu.querySelectorAll("[role='menuitem']")].map(item => item.textContent?.trim());
  flushSync(() => menu.dispatchEvent(new KeyboardEvent("keydown", { key: "Escape", bubbles: true })));
  await waitFor(() => expect(document.body.querySelector("[role='menu']")).toBeNull());
  return labels;
}

async function selectMenuItem(container: HTMLElement, run: string, label: string) {
  const menu = await openMenu(container, run);
  const item = [...menu.querySelectorAll<HTMLElement>("[role='menuitem']")].find(candidate => candidate.textContent?.trim() === label);
  if (!item) throw new Error(`No ${label} for ${run}`);
  flushSync(() => item.click());
}

async function waitFor(assertion: () => void) {
  let lastError: unknown;
  for (let attempt = 0; attempt < 60; attempt++) {
    try {
      assertion();
      return;
    } catch (error) {
      lastError = error;
      await new Promise(resolve => setTimeout(resolve, 0));
    }
  }
  throw lastError;
}

const listLinks = [
  { rel: "workflow-instances", href: "runtime/workflows/instances" },
  { rel: "workflow-instances-page", href: "runtime/workflows/instances/page" }
];
const deleteLink = { rel: "workflow-instance-delete", href: "runtime/workflows/instances/{workflowExecutionId}", templated: true };
const cancelLink = { rel: "workflow-instance-cancel", href: "runtime/workflows/instances/{workflowExecutionId}/cancel", templated: true };
const runtime = (links: unknown[]) => ({ capabilities: [{ id: "elsa.api.runtime", contractVersion: "1", links }] });
const allCapabilities = runtime([...listLinks, deleteLink, cancelLink]);
const deletionCapabilities = runtime([...listLinks, deleteLink]);
const cancellationCapabilities = runtime([...listLinks, cancelLink]);
