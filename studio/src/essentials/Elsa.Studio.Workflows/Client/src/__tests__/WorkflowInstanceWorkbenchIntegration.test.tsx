import React from "react";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { flushSync } from "react-dom";
import { createRoot, type Root } from "react-dom/client";
import type { ReactFlowInstance } from "@xyflow/react";
import { authSessionEndedEvent, type StudioWeaverRegistry, type StudioEndpointContext } from "@elsa-workflows/studio-sdk";
import { rememberAcceptedPublishedRun, resetAcceptedPublishedRuns } from "../workflow-editor/acceptedPublishedRun";
import { getIncidentRootCause, WorkflowInstanceDetailsWorkbench } from "../workflow-editor/WorkflowInstances";
import type { ActivityExecutionBrowsePage } from "../api/runtime";
import type {
  ActivityExecutionInspection,
  ActivityExecutionStateSummary,
  ActivityCatalogItem,
  IncidentStateSummary,
  WorkflowExecutableDetails,
  WorkflowExecutableNode,
  WorkflowInstanceDetails,
  WorkflowInstanceSummary
} from "../workflowTypes";
import { historyBookmark, historyCoverage, historyEvent, historyPage } from "./runtimeHistoryFixtures";
import { readRunHistoryLocation } from "../workflow-editor/run-history/historyLocation";
import { ApiCapabilityUnavailableError, ApiCapabilityVersionMismatchError, capabilityIds, invalidateApiCapabilityCache } from "../api/capabilities";
import { bpmnActivity, flowchartActivity, sequenceActivity, writeLine } from "./fixtures";

const api = vi.hoisted(() => ({
  getActivityExecutionInspection: vi.fn(),
  getExecutable: vi.fn(),
  getExecutableInputSources: vi.fn(),
  getWorkflowInstance: vi.fn(),
  listWorkflowInstances: vi.fn(),
  runExecutable: vi.fn(),
  supportsActivityExecutionInspection: vi.fn(),
  supportsActivityExecutionBrowsing: vi.fn(),
  browseActivityExecutions: vi.fn(),
  getActivityExecutionLayout: vi.fn(),
  supportsWorkflowInstanceHealthFilter: vi.fn(),
  listActivities: vi.fn()
}));
const historyApi = vi.hoisted(() => ({ supportsWorkflowHistory: vi.fn(), getWorkflowHistoryPage: vi.fn(), getWorkflowHistoryEvent: vi.fn(), getWorkflowHistoryBookmark: vi.fn(), listWorkflowHistoryBookmarks: vi.fn() }));
const playbackApi = vi.hoisted(() => ({ readActivityPlayback: vi.fn() }));
vi.mock("../api/activityPlayback", async importOriginal => ({ ...await importOriginal<typeof import("../api/activityPlayback")>(), ...playbackApi }));
vi.mock("../api/runtimeHistory", async importOriginal => ({ ...await importOriginal<typeof import("../api/runtimeHistory")>(), ...historyApi }));
const designApi = vi.hoisted(() => ({
  listDefinitions: vi.fn(),
  getDefinition: vi.fn()
}));
const valueApi = vi.hoisted(() => ({ getActivityExecutionValuePayload: vi.fn() }));
const mockFlowInstance = vi.hoisted(() => ({
  fitView: vi.fn(),
  setCenter: vi.fn(),
  getViewport: vi.fn(() => ({ x: 0, y: 0, zoom: 0.8 })),
  getNode: vi.fn<(id: string) => { id: string; position: { x: number; y: number }; measured?: { width: number; height: number } } | undefined>(() => undefined)
}));
const useActualReactFlow = vi.hoisted(() => ({ enabled: false }));

vi.mock("../api/runtime", () => ({
  ...api,
  // Native fetch rejects an already-aborted read. Keep a retired workbench's delayed
  // import continuation from entering the next test's replacement inspection mock.
  getActivityExecutionInspection: async (...args: Parameters<typeof import("../api/runtime").getActivityExecutionInspection>) => {
    args[3]?.throwIfAborted();
    return api.getActivityExecutionInspection(...args);
  },
  WorkflowInstanceHealthFilterUnavailableError: class extends Error {}
}));
vi.mock("../api/activityDesign", () => ({ listActivities: api.listActivities }));
vi.mock("../api/workflowDesign", () => designApi);
vi.mock("../api/activityExecutionValuePayload", () => valueApi);
vi.mock("@xyflow/react", async importOriginal => {
  const actual = await importOriginal<typeof import("@xyflow/react")>();
  return {
    ...actual,
    ReactFlow: (props: {
      nodes: Array<{ id: string; selected?: boolean; data: Record<string, unknown> }>;
      edges?: unknown[];
      onInit?: (instance: ReactFlowInstance) => void;
      onNodeClick?: (event: React.MouseEvent, node: { id: string; selected?: boolean; data: Record<string, unknown> }) => void;
      children?: React.ReactNode;
      [key: string]: unknown;
    }) => {
      const { nodes, onInit, onNodeClick, children } = props;
      React.useEffect(() => {
        if (!useActualReactFlow.enabled) onInit?.(mockFlowInstance as unknown as ReactFlowInstance);
      }, [onInit]);
      if (useActualReactFlow.enabled) {
        return React.createElement(actual.ReactFlow as React.ComponentType<Record<string, unknown>>, props);
      }
      const focusControls = React.Children.toArray(children).filter(
        child => React.isValidElement<{ onFocusModeChange?: unknown }>(child) && typeof child.props.onFocusModeChange === "function"
      );
      return (
        <div className="wf-mock-react-flow">
          {nodes.map(node => {
            const runtimeNodeId = String(node.data.runtimeNodeId ?? node.id);
            return (
              <button
                type="button"
                key={node.id}
                tabIndex={-1}
                data-id={node.id}
                data-runtime-node-id={runtimeNodeId}
                data-flow-node-id={runtimeNodeId}
                data-selected={String(!!node.selected)}
                onClick={event => onNodeClick?.(event, node)}
              >
                {String(node.data.label ?? "")}
              </button>
            );
          })}
          {focusControls}
        </div>
      );
    },
    Background: () => null,
    Controls: ({ children }: { children?: React.ReactNode }) => children ? <div className="react-flow__controls">{children}</div> : null,
    MiniMap: () => null
  };
});

let container: HTMLDivElement;
let root: Root;
let observedWidth = 1100;
const scrollIntoView = vi.fn();
const originalScrollIntoView = HTMLElement.prototype.scrollIntoView;

beforeEach(() => {
  window.history.replaceState(null, "", "/workflows/instances/run-1");
  HTMLElement.prototype.scrollIntoView = scrollIntoView;
  window.localStorage.clear();
  window.localStorage.setItem("elsa-studio-run-detail-inspector-maximized", "true");
  mockFlowInstance.getViewport.mockReturnValue({ x: 0, y: 0, zoom: 0.8 });
  mockFlowInstance.getNode.mockReturnValue(undefined);
  useActualReactFlow.enabled = false;
  container = document.createElement("div");
  document.body.appendChild(container);
  root = createRoot(container);
  observedWidth = 1100;
  vi.stubGlobal("ResizeObserver", class {
    private readonly callback: ResizeObserverCallback;
    private readonly observed = new WeakSet<Element>();
    private active = true;
    constructor(callback: ResizeObserverCallback) { this.callback = callback; }
    observe(target: Element) {
      if (this.observed.has(target)) return;
      this.observed.add(target);
      const isFlowNode = target.classList.contains("react-flow__node");
      setTimeout(() => {
        if (!this.active) return;
        this.callback([{
          target,
          contentRect: { width: isFlowNode ? 220 : observedWidth, height: isFlowNode ? 110 : 800 }
        } as ResizeObserverEntry], this as unknown as ResizeObserver);
      });
    }
    unobserve() {}
    disconnect() { this.active = false; }
  });

  const catalog = [sequenceActivity, { ...writeLine, inputs: [{
    referenceKey: "text",
    name: "Text",
    typeName: "string",
    displayName: "Text"
  }] } satisfies ActivityCatalogItem];
  api.listActivities.mockResolvedValue({ activities: catalog });
  api.getWorkflowInstance.mockResolvedValue(workflowDetails());
  api.getExecutable.mockResolvedValue(executable());
  api.getExecutableInputSources.mockResolvedValue({ authoredInputs: [], compiledInputs: [], access: "allowed" });
  api.supportsActivityExecutionInspection.mockResolvedValue(false);
  api.supportsActivityExecutionBrowsing.mockResolvedValue(false);
  playbackApi.readActivityPlayback.mockRejectedValue(new ApiCapabilityUnavailableError(capabilityIds.runtime, "workflow-history-occurrences"));
  api.getActivityExecutionInspection.mockResolvedValue(activityInspection());
  historyApi.supportsWorkflowHistory.mockResolvedValue(true);
  historyApi.getWorkflowHistoryPage.mockImplementation(async (_context, _run, request) => {
    const snapshot = await api.getWorkflowInstance.mock.results.at(-1)?.value as WorkflowInstanceDetails;
    const items = (snapshot?.activities ?? []).map((activity, index) => historyEvent(index + 1, { workflowExecutionId: "run-1", historyEventId: `event-${activity.activityExecutionId}`, activityExecutionId: activity.activityExecutionId, executableNodeId: activity.executableNodeId, name: activity.status === "Completed" ? "ActivityCompleted" : "ActivityFaulted" }));
    return historyPage(request.continuationToken ? [] : items, { upperSequence: items.length, scannedCount: items.length, catchUpToken: "catchup" });
  });
  historyApi.getWorkflowHistoryEvent.mockImplementation(async (_context, _run, id: string) => {
    const snapshot = await api.getWorkflowInstance.mock.results.at(-1)?.value as WorkflowInstanceDetails;
    const index = snapshot?.activities.findIndex(activity => `event-${activity.activityExecutionId}` === id) ?? -1;
    const activity = snapshot?.activities[index];
    return { coverage: historyCoverage, event: historyEvent(Math.max(1, index + 1), { workflowExecutionId: "run-1", historyEventId: id,
      ...(activity ? { activityExecutionId: activity.activityExecutionId, executableNodeId: activity.executableNodeId,
        name: activity.status === "Completed" ? "ActivityCompleted" : "ActivityFaulted" } : {}) }), readAt: "2026-10-01T12:02:00Z" };
  });
  historyApi.listWorkflowHistoryBookmarks.mockResolvedValue({ coverage: historyCoverage, items: [], totalCount: null, activeCount: null, scopeComplete: true, readAt: "2026-10-01T12:02:00Z" });
  designApi.listDefinitions.mockResolvedValue({ definitions: [], page: 1, pageSize: 100, totalCount: 0 });
  designApi.getDefinition.mockRejectedValue(new Error("not found"));
});

afterEach(() => {
  flushSync(() => root.unmount());
  container.remove();
  HTMLElement.prototype.scrollIntoView = originalScrollIntoView;
  window.localStorage.clear();
  window.history.replaceState(null, "", "/");
  resetAcceptedPublishedRuns();
  vi.unstubAllGlobals();
  vi.useRealTimers();
  vi.resetAllMocks();
});

describe("workflow run workbench incident navigation", () => {
  it("keeps failed ancestry blocked instead of falling back to wider run data", async () => {
    api.supportsActivityExecutionBrowsing.mockResolvedValue(true);
    api.browseActivityExecutions.mockResolvedValue({ items: [{ execution: activityExecution(), position: 1 }], totalCount: 1, previousCursor: null, nextCursor: null });
    api.getActivityExecutionInspection.mockImplementation(async (_context, _run, id: string) => {
      if (id === "missing-parent") throw new Error("not found");
      return activityInspection({ provenance: { parentActivityExecutionId: "missing-parent" } as ActivityExecutionInspection["provenance"] });
    });
    renderWorkbench("activity", "execution-target");
    await vi.waitFor(() => expect(container.textContent).toContain("Execution context could not be resolved"));
    expect(buttonByText(container, "Retry execution scope")).toBeTruthy();
    click(container.querySelector<HTMLButtonElement>(".wf-sequence-step[data-id='target-node']"));
    await new Promise(resolve => setTimeout(resolve, 0));
    expect(container.querySelector(".wf-activity-overview")).toBeNull();
    expect(container.textContent).toContain("Execution context could not be resolved");
  });

  it("finishes a terminal instance load when Refresh supersedes pending metadata", async () => {
    const pending = deferred<WorkflowExecutableDetails>();
    api.getExecutable.mockImplementationOnce(() => pending.promise);
    renderWorkbench();
    await vi.waitFor(() => expect(api.getExecutable).toHaveBeenCalledTimes(1));
    click(container.querySelector<HTMLButtonElement>('button[aria-label="Refresh execution"]')!);
    await vi.waitFor(() => expect(api.getWorkflowInstance).toHaveBeenCalledTimes(2));
    // Let the refreshed observation commit while the first metadata load still owns its slot.
    await new Promise<void>(resolve => requestAnimationFrame(() => resolve()));
    flushSync(() => {});
    pending.resolve(executable());
    await vi.waitFor(() => expect(container.querySelector(".wf-instance-detail-workbench")).toBeTruthy());
    expect(container.textContent).not.toContain("Loading workflow run");
  });

  it("does not repeatedly retry failed static metadata without a requested retry", async () => {
    const pending = deferred<{ activities: ActivityCatalogItem[] }>();
    api.listActivities.mockRejectedValueOnce(new Error("catalog unavailable")).mockImplementation(() => pending.promise);
    renderWorkbench();
    await vi.waitFor(() => expect(container.textContent).toContain("catalog unavailable"));
    expect(api.listActivities).toHaveBeenCalledTimes(1);
    click(container.querySelector<HTMLButtonElement>('button[aria-label="Refresh execution"]')!);
    await vi.waitFor(() => expect(api.listActivities).toHaveBeenCalledTimes(2));
    pending.resolve({ activities: [sequenceActivity, writeLine] });
    await vi.waitFor(() => expect(container.querySelector(".wf-instance-detail-workbench")).toBeTruthy());
  });

  it.each([
    ["forbidden", { status: 403 }, "with your permissions"],
    ["not found", { status: 404 }, "on this backend"],
    ["missing capability", new ApiCapabilityUnavailableError(capabilityIds.activityDesign, "activity-catalog"), "on this backend"],
    ["unsupported capability", new ApiCapabilityVersionMismatchError(capabilityIds.activityDesign, "1", "2"), "on this backend"]
  ] as const)("keeps authorized runtime history available without optional activity definitions (%s)", async (_kind, error, limitation) => {
    api.listActivities.mockRejectedValue(error);
    api.getExecutableInputSources.mockRejectedValue({ status: 403 });
    api.getWorkflowInstance.mockResolvedValue(workflowDetails({ incidents: [] }));
    const historySearch = "?historyEvent=retained-event&keep=unchanged";
    window.history.replaceState(null, "", `/workflows/instances/run-1${historySearch}`);
    renderWorkbench("timeline", null, "timeline", historySearch);

    await vi.waitFor(() => expect(container.querySelector(".wf-instance-detail-workbench")).toBeTruthy());
    await vi.waitFor(() => expect(container.querySelector("[aria-label='History event details']")).toBeTruthy());
    expect(container.querySelector(".wf-run-history-view")?.hasAttribute("hidden")).toBe(false);
    expect(container.textContent).toContain(`Activity definitions are not available ${limitation}`);
    expect(container.textContent).toContain("Activity labels and input descriptions may be limited.");
    expect(container.textContent).not.toContain("Something went wrong");
    await vi.waitFor(() => expect(historyApi.getWorkflowHistoryEvent).toHaveBeenCalledWith(expect.anything(), "run-1", "retained-event", expect.anything()));
    expect(new URLSearchParams(window.location.search).get("historyEvent")).toBe("retained-event");
    expect(new URLSearchParams(window.location.search).get("keep")).toBe("unchanged");
    expect(valueApi.getActivityExecutionValuePayload).not.toHaveBeenCalled();
  });

  it.each([401, 503])("keeps authentication and transient activity-definition failures explicit (%s)", async status => {
    api.listActivities.mockRejectedValue({ status });
    renderWorkbench("timeline", null, "timeline");

    await vi.waitFor(() => expect(container.textContent).toContain("Something went wrong"));
    expect(container.querySelector(".wf-instance-detail-workbench")).toBeNull();
    expect(historyApi.getWorkflowHistoryEvent).not.toHaveBeenCalled();
    expect(historyApi.getWorkflowHistoryPage).not.toHaveBeenCalled();
    expect(valueApi.getActivityExecutionValuePayload).not.toHaveBeenCalled();
  });

  it("makes an interrupted ancestry read retryable after refresh", async () => {
    api.supportsActivityExecutionBrowsing.mockResolvedValue(true);
    api.browseActivityExecutions.mockResolvedValue({ items: [{ execution: activityExecution(), position: 1 }], totalCount: 1, previousCursor: null, nextCursor: null });
    const pending = deferred<ActivityExecutionInspection>();
    api.getActivityExecutionInspection.mockImplementation(async (_context, _run, id: string) => id === "slow-parent" ? pending.promise
      : activityInspection({ provenance: { parentActivityExecutionId: "slow-parent" } as ActivityExecutionInspection["provenance"] }));
    renderWorkbench("activity", "execution-target");
    await vi.waitFor(() => expect(container.textContent).toContain("Resolving execution scope"));
    click(container.querySelector<HTMLButtonElement>('button[aria-label="Refresh execution"]')!);
    await vi.waitFor(() => expect(container.textContent).toContain("interrupted by refresh"));
    expect(buttonByText(container, "Retry execution scope")).toBeTruthy();
    pending.resolve(activityInspection({ activityExecutionId: "slow-parent", provenance: {} as ActivityExecutionInspection["provenance"] }));
    await pending.promise;
    await new Promise(resolve => setTimeout(resolve, 0));
    expect(container.textContent).toContain("interrupted by refresh");
    expect(container.querySelector(".wf-activity-overview")).toBeNull();
  });

  it.each(["activity", "timeline"] as const)("keeps pending exact-execution ancestry when the active Activity tab is activated again (%s)", async initialTab => {
    api.supportsActivityExecutionBrowsing.mockResolvedValue(true);
    api.browseActivityExecutions.mockImplementation(async (_context, _run, request: { anchorActivityExecutionId?: string }) => ({
      items: [{ execution: request.anchorActivityExecutionId === "slow-parent" ? { ...activityExecution(), activityExecutionId: "slow-parent" } : activityExecution(), position: 1 }],
      totalCount: 1, previousCursor: null, nextCursor: null
    }));
    const pending = deferred<ActivityExecutionInspection>();
    api.getActivityExecutionInspection.mockImplementation(async (_context, _run, id: string) => id === "slow-parent" ? pending.promise
      : activityInspection({ provenance: { parentActivityExecutionId: "slow-parent" } as ActivityExecutionInspection["provenance"] }));
    renderWorkbench(initialTab, "execution-target");
    await vi.waitFor(() => expect(container.textContent).toContain("Resolving execution scope"));
    const activeTab = container.querySelector<HTMLButtonElement>("[data-tab-id='activity']");
    expect(activeTab?.getAttribute("aria-selected")).toBe("true");
    click(activeTab);
    expect(container.textContent).toContain("Resolving execution scope");
    expect(buttonByText(container, "Retry execution scope")).toBeFalsy();
    pending.resolve(activityInspection({ activityExecutionId: "slow-parent", provenance: {} as ActivityExecutionInspection["provenance"] }));
    await vi.waitFor(() => expect(container.querySelector(".wf-activity-overview")).toBeTruthy());
    await vi.waitFor(() => expect(container.querySelector("[data-tab-id='overview']")?.getAttribute("aria-selected")).toBe("true"));
    expect(container.textContent).not.toContain("interrupted");
    expect(container.textContent).not.toContain("Resolving execution scope");
    expect(container.querySelector("[data-tab-id='activity']")?.getAttribute("aria-selected")).toBe("true");
  });

  it("retains accepted workflow changes on the current run timeline without inventing history events", async () => {
    const effects = { workflowStateEffects: ["outputs", "correlationId"], workflowStateEffectReceipts: [{
      attemptId: "accepted-attempt", acceptedAt: "2026-07-09T10:00:01Z", transition: "Completion" as const, kinds: ["outputs", "correlationId"]
    }] };
    api.getWorkflowInstance.mockResolvedValue(workflowDetails({ activities: [{ ...activityExecution(), ...effects }], incidents: [] }));
    api.getActivityExecutionInspection.mockResolvedValue({ ...activityInspection(), ...effects });
    renderWorkbench("activity", "execution-target", "timeline");
    await vi.waitFor(() => expect(container.querySelector('[aria-label="Accepted workflow changes"]')).toBeTruthy());
    const accepted = container.querySelector('[aria-label="Accepted workflow changes"]')!;
    expect(accepted.textContent).toContain("Committed changes: workflow outputs, correlation");
    expect(accepted.textContent).toContain("Completion accepted");
    expect(accepted.textContent).toContain("Current values may differ");
    expect(accepted.querySelectorAll(".wf-history-event")).toHaveLength(0);
  });

  it.each(["Timeline", "Collapse run details panel", "Restore run details panel", "Back to workflow run canvas"])("makes pending ancestry retryable after %s", async action => {
    api.supportsActivityExecutionBrowsing.mockResolvedValue(true);
    api.browseActivityExecutions.mockResolvedValue({ items: [{ execution: activityExecution(), position: 1 }], totalCount: 1, previousCursor: null, nextCursor: null });
    const pending = deferred<ActivityExecutionInspection>();
    api.getActivityExecutionInspection.mockImplementation(async (_context, _run, id: string) => id === "slow-parent" ? pending.promise
      : activityInspection({ provenance: { parentActivityExecutionId: "slow-parent" } as ActivityExecutionInspection["provenance"] }));
    if (action === "Back to workflow run canvas") observedWidth = 390;
    renderWorkbench("activity", "execution-target");
    await vi.waitFor(() => expect(container.textContent).toContain("Resolving execution scope"));
    await vi.waitFor(() => expect(action === "Timeline" ? buttonByText(container, action) : container.querySelector<HTMLButtonElement>(`[aria-label="${action}"]`)).toBeTruthy());
    click(action === "Timeline" ? buttonByText(container, action) : container.querySelector<HTMLButtonElement>(`[aria-label="${action}"]`));
    await vi.waitFor(() => expect(buttonByText(container, "Retry execution scope")).toBeTruthy());
    pending.resolve(activityInspection({ activityExecutionId: "slow-parent", provenance: {} as ActivityExecutionInspection["provenance"] }));
    await pending.promise;
    await new Promise(resolve => setTimeout(resolve, 0));
    expect(buttonByText(container, "Retry execution scope")).toBeTruthy();
    expect(container.querySelector(".wf-activity-overview")).toBeNull();
  });

  it("browses internal executions absent from the outer graph using their pinned boundary layout", async () => {
    api.supportsActivityExecutionBrowsing.mockResolvedValue(true);
    const internal = { ...activityExecution(), activityExecutionId: "internal", executableNodeId: "internal-node", authoredActivityId: "historical-child" };
    api.getWorkflowInstance.mockResolvedValue(workflowDetails({ activities: [internal], incidents: [] }));
    api.browseActivityExecutions.mockImplementation(async (_context, _run, request) => ({ items: [{ execution: {
      ...internal, activityExecutionId: request.anchorActivityExecutionId ?? "internal", executableNodeId: request.executableNodeId ?? "internal-node"
    }, position: 1 }], totalCount: 1, previousCursor: null, nextCursor: null }));
    api.getActivityExecutionInspection.mockImplementation(async (_context, _run, id: string) => id === "boundary"
      ? activityInspection({ activityExecutionId: "boundary", provenance: {} as ActivityExecutionInspection["provenance"], boundary: { layoutAvailable: true } as ActivityExecutionInspection["boundary"] })
      : activityInspection({ ...internal, outcomeNames: internal.outcomeNames ?? [], executionSequence: 2, provenance: { parentActivityExecutionId: "boundary" } as ActivityExecutionInspection["provenance"] }));
    api.getActivityExecutionLayout.mockResolvedValue({ workflowExecutionId: "run-1", activityExecutionId: "boundary", nodes: [{
      executableNodeId: "internal-node", authoredActivityId: "historical-child", templateNodeId: "template-child", activityType: writeLine.activityTypeKey,
      activityTypeVersion: "1", hasPinnedGeometry: false, x: 0, y: 0
    }], connections: [], nestedBoundaries: [] });
    renderWorkbench("activity", "internal");
    await vi.waitFor(() => expect(container.querySelector(".wf-boundary-layout-list")).toBeTruthy());
    await vi.waitFor(() => expect(container.querySelector(".wf-activity-overview")).toBeTruthy());
    expect(container.querySelector(".wf-execution-browser")).toBeNull();
    expect(api.getActivityExecutionLayout).toHaveBeenCalledWith(expect.anything(), "run-1", "boundary", expect.any(AbortSignal));
    expect(container.querySelector(".wf-boundary-layout-list button")?.textContent).toContain("Write Line");
  });

  it("keeps the diagram view when selecting a reusable activity or inlined child present in the outer graph", async () => {
    api.supportsActivityExecutionBrowsing.mockResolvedValue(true);
    const rootExec = { ...activityExecution(), activityExecutionId: "root-exec", executableNodeId: "compiled-root-sequence", authoredActivityId: "root-sequence", parentActivityExecutionId: null };
    const nestedExec = { ...activityExecution(), activityExecutionId: "nested-exec", executableNodeId: "compiled-nested-sequence", authoredActivityId: "nested-sequence", parentActivityExecutionId: "root-exec" };
    const targetExec = { ...activityExecution(), activityExecutionId: "target-exec", executableNodeId: "compiled-target", authoredActivityId: "target-node", parentActivityExecutionId: "nested-exec" };
    const executions = [rootExec, nestedExec, targetExec];
    api.getWorkflowInstance.mockResolvedValue(workflowDetails({ activities: executions, incidents: [] }));
    api.browseActivityExecutions.mockImplementation(async (_context, _run, request) => {
      const matches = executions.filter(item =>
        (!request.executableNodeId || item.executableNodeId === request.executableNodeId)
        && (!request.parentActivityExecutionId || item.parentActivityExecutionId === request.parentActivityExecutionId)
        && (!request.anchorActivityExecutionId || item.activityExecutionId === request.anchorActivityExecutionId));
      return { items: matches.map((execution, index) => ({ execution, position: index + 1 })), totalCount: matches.length, previousCursor: null, nextCursor: null };
    });
    api.getActivityExecutionInspection.mockImplementation(async (_context, _run, id: string) => {
      if (id === "nested-exec") {
        return activityInspection({
          ...nestedExec,
          outcomeNames: [],
          executionSequence: 2,
          provenance: { parentActivityExecutionId: "root-exec" } as ActivityExecutionInspection["provenance"],
          boundary: { layoutAvailable: true } as ActivityExecutionInspection["boundary"]
        });
      }
      if (id === "target-exec") {
        return activityInspection({
          ...targetExec,
          outcomeNames: [],
          executionSequence: 3,
          provenance: { parentActivityExecutionId: "nested-exec" } as ActivityExecutionInspection["provenance"]
        });
      }
      return activityInspection({
        ...rootExec,
        outcomeNames: [],
        executionSequence: 1,
        provenance: {} as ActivityExecutionInspection["provenance"]
      });
    });
    renderWorkbench("activity", "nested-exec");
    await vi.waitFor(() => expect(container.querySelector('.wf-sequence-step[data-id="nested-sequence"]')).toBeTruthy());
    await vi.waitFor(() => expect(container.querySelector(".wf-activity-overview")).toBeTruthy());
    click(container.querySelector<HTMLButtonElement>('.wf-sequence-step[data-id="nested-sequence"]'));
    await new Promise(resolve => setTimeout(resolve, 0));
    expect(container.querySelector('.wf-sequence-step[data-id="nested-sequence"]')).toBeTruthy();
    expect(container.querySelector(".wf-boundary-layout-list")).toBeNull();
    expect(api.getActivityExecutionLayout).not.toHaveBeenCalled();

    // Navigating into the inlined child slot and selecting the child also stays in the diagram view.
    click(container.querySelector<HTMLButtonElement>(".wf-sequence-slot"));
    await vi.waitFor(() => expect(container.querySelector('.wf-sequence-step[data-id="target-node"]')).toBeTruthy());
    click(container.querySelector<HTMLButtonElement>('.wf-sequence-step[data-id="target-node"]'));
    await new Promise(resolve => setTimeout(resolve, 0));
    expect(container.querySelector('.wf-sequence-step[data-id="target-node"]')).toBeTruthy();
    expect(container.querySelector(".wf-boundary-layout-list")).toBeNull();
    expect(api.getActivityExecutionLayout).not.toHaveBeenCalled();
  });

  it.each(["leaf", "scope"])("keeps a newer canvas selection when an earlier %s scope-step lookup completes late", async selected => {
    api.supportsActivityExecutionBrowsing.mockResolvedValue(true);
    const pinned = executable();
    const nested = pinned.rootActivity.childSlots![0].activities[0];
    nested.childSlots![0].activities.push({ ...nested.childSlots![0].activities[0], executableNodeId: "compiled-other", authoredActivityId: "other-node" });
    api.getExecutable.mockResolvedValue(pinned);
    const make = (id: string, node: string, authored: string, parent: string | null) => ({ ...activityExecution(), activityExecutionId: id,
      executableNodeId: node, authoredActivityId: authored, status: "Completed", incidentCount: 0, incidentIds: [],
      parentActivityExecutionId: parent, provenance: { parentActivityExecutionId: parent }, executionSequence: 1 });
    const rows = [make("root", "compiled-root-sequence", "root-sequence", null),
      make("scope4", "compiled-nested-sequence", "nested-sequence", "root"), make("scope5", "compiled-nested-sequence", "nested-sequence", "root"),
      make("write4", "compiled-target", "target-node", "scope4"), make("write5", "compiled-target", "target-node", "scope5"),
      make("other4", "compiled-other", "other-node", "scope4"), make("other5", "compiled-other", "other-node", "scope5")];
    api.getWorkflowInstance.mockResolvedValue(workflowDetails({ activities: rows, incidents: [] }));
    const pending = deferred<unknown>();
    let deferStep = false;
    let deferredOnce = false;
    api.getActivityExecutionInspection.mockImplementation(async (_context, _run, id: string) => {
      if (selected === "scope" && deferStep && !deferredOnce && id === "scope5") { deferredOnce = true; return pending.promise; }
      const row = rows.find(item => item.activityExecutionId === id)!;
      return activityInspection({ ...row, outcomeNames: [], incidents: [], provenance: row.provenance as ActivityExecutionInspection["provenance"] });
    });
    const result = (request: Record<string, string | number | undefined>) => {
      const matches = rows.filter(item => (!request.executableNodeId || item.executableNodeId === request.executableNodeId) &&
        (!request.parentActivityExecutionId || item.parentActivityExecutionId === request.parentActivityExecutionId) &&
        (!request.ancestorActivityExecutionId || item.parentActivityExecutionId === request.ancestorActivityExecutionId));
      const entries = matches.map((execution, index) => ({ execution, position: index + 1,
        previousActivityExecutionId: matches[index - 1]?.activityExecutionId ?? null, nextActivityExecutionId: matches[index + 1]?.activityExecutionId ?? null }));
      return { items: request.anchorActivityExecutionId ? entries.filter(item => item.execution.activityExecutionId === request.anchorActivityExecutionId) : entries.slice(-Number(request.limit ?? 50)), totalCount: entries.length, previousCursor: null, nextCursor: null };
    };
    api.browseActivityExecutions.mockImplementation(async (_context, _run, request) => {
      if (selected === "leaf" && deferStep && !deferredOnce && request.executableNodeId === "compiled-target" && request.ancestorActivityExecutionId === "scope5" && !request.anchorActivityExecutionId) {
        deferredOnce = true; return pending.promise;
      }
      return result(request);
    });
    renderWorkbench("activity", "write4");
    await vi.waitFor(() => expect(container.querySelector<HTMLButtonElement>(".wf-execution-scope-occurrence [aria-label^='Next occurrence of ']")?.disabled).toBe(false));
    if (selected === "scope") {
      click(Array.from(container.querySelectorAll<HTMLButtonElement>(".wf-execution-scope > button")).at(-1));
      await vi.waitFor(() => expect(window.location.search).toContain("scope4"));
      await new Promise(resolve => setTimeout(resolve, 0));
      await vi.waitFor(() => expect(container.querySelector<HTMLButtonElement>(".wf-execution-scope-occurrence [aria-label^='Next occurrence of ']")?.disabled).toBe(false));
    }
    deferStep = true;
    click(container.querySelector<HTMLButtonElement>(".wf-execution-scope-occurrence [aria-label^='Next occurrence of ']"));
    await vi.waitFor(() => expect(deferredOnce).toBe(true));
    const node = selected === "leaf" ? "other-node" : "nested-sequence";
    await vi.waitFor(() => expect(container.querySelector(`.wf-sequence-step[data-id="${node}"]`)).toBeTruthy());
    click(container.querySelector<HTMLButtonElement>(`.wf-sequence-step[data-id="${node}"]`));
    // The pending destination is not committed: a newer canvas choice belongs to the confirmed scope.
    const newerId = selected === "leaf" ? "other4" : "scope4";
    await vi.waitFor(() => expect(window.location.search).toContain(newerId));
    pending.resolve(selected === "leaf" ? result({ executableNodeId: "compiled-target", ancestorActivityExecutionId: "scope5", limit: 1 })
      : activityInspection({ ...rows[2], outcomeNames: [], incidents: [], provenance: rows[2].provenance as ActivityExecutionInspection["provenance"] }));
    await pending.promise;
    await new Promise(resolve => setTimeout(resolve, 0));
    expect(window.location.search).toContain(newerId);
    if (selected === "scope") {
      expect(api.browseActivityExecutions).not.toHaveBeenCalledWith(expect.anything(), "run-1", expect.objectContaining({ executableNodeId: "compiled-other", ancestorActivityExecutionId: "scope5" }), expect.anything());
      expect(container.textContent).not.toContain("Execution scope navigation was interrupted");
    }
  });

  it("keeps event selection in Timeline and opens its exact occurrence only through the owner action", async () => {
    const first = activityExecution();
    const second = { ...first, activityExecutionId: "execution-second", scheduledAt: "2026-10-01T12:01:00Z" };
    api.getWorkflowInstance.mockResolvedValue(workflowDetails({ activities: [first, second], incidents: [] }));
    renderWorkbench("activity", null, "timeline");
    await switchToEventsMode();

    await vi.waitFor(() => expect(container.querySelectorAll(".wf-run-history-view .wf-history-event")).toHaveLength(2));
    const entries = container.querySelectorAll<HTMLButtonElement>(".wf-run-history-view .wf-history-event");
    const readsBeforeSelection = api.getActivityExecutionInspection.mock.calls.length;
    entries[0].focus(); click(entries[0]);
    await vi.waitFor(() => expect(entries[0]?.getAttribute("aria-pressed")).toBe("true"));
    expect(buttonByText(container, "Timeline")?.getAttribute("aria-selected")).toBe("true");
    expect(document.activeElement).toBe(entries[0]);
    expect(entries[0]?.isConnected).toBe(true);

    entries[1].focus(); click(entries[1]);
    await vi.waitFor(() => expect(entries[1]?.getAttribute("aria-pressed")).toBe("true"));
    expect(entries[0]?.getAttribute("aria-pressed")).toBe("false");
    expect(buttonByText(container, "Timeline")?.getAttribute("aria-selected")).toBe("true");
    expect(document.activeElement).toBe(entries[1]);
    expect(api.getActivityExecutionInspection).toHaveBeenCalledTimes(readsBeforeSelection);

    await vi.waitFor(() => expect(buttonByText(container, "Inspect owning execution →")).toBeTruthy());
    click(buttonByText(container, "Inspect owning execution →"));
    await vi.waitFor(() => expect(container.textContent).toContain(second.activityExecutionId));
    expect(container.querySelector("[data-tab-id='activity']")?.getAttribute("aria-selected")).toBe("true");
    expect(buttonByText(container, "Timeline")?.getAttribute("aria-selected")).toBe("true");
  });

  it("uses the pinned Sequence canvas without authoring controls", async () => {
    api.getWorkflowInstance.mockResolvedValue(workflowDetails({ activities: [], incidents: [] }));
    designApi.getDefinition.mockResolvedValue({
      definition: { id: "definition-1", name: "Current renamed Flowchart" },
      draft: { state: { rootActivity: { activityVersionId: flowchartActivity.activityVersionId } } }
    });
    renderWorkbench("timeline");

    await vi.waitFor(() => expect(container.querySelector(".wf-sequence-designer")).toBeTruthy());
    expect(container.querySelector(".wf-mock-react-flow")).toBeNull();
    expect(container.querySelector(".wf-sequence-insert, .wf-sequence-actions")).toBeNull();
    expect(container.querySelector(".wf-sequence-step")?.getAttribute("draggable")).toBe("false");
    expect(api.getExecutable).toHaveBeenCalledWith(expect.anything(), "artifact-1", "reference-1");
    await vi.waitFor(() => expect(container.querySelector(".wf-detail-header h2")?.textContent).toContain("Current renamed Flowchart"));
    expect(container.querySelector(".wf-sequence-designer")).toBeTruthy();
  });

  it("selects unvisited Sequence steps and clears selection from the canvas background", async () => {
    api.getWorkflowInstance.mockResolvedValue(workflowDetails({ activities: [], incidents: [] }));
    renderWorkbench("timeline");
    await vi.waitFor(() => expect(container.querySelector(".wf-sequence-step")).toBeTruthy());
    const step = container.querySelector<HTMLButtonElement>(".wf-sequence-step")!;
    expect(step.getAttribute("aria-pressed")).toBe("false");
    click(step);
    await vi.waitFor(() => expect(step.getAttribute("aria-pressed")).toBe("true"));
    expect(container.querySelector(".wf-sequence-runtime-strip")).toBeNull();
    click(container.querySelector<HTMLElement>(".wf-sequence-content"));
    await vi.waitFor(() => expect(step.getAttribute("aria-pressed")).toBe("false"));
  });

  it("keeps Flowchart mode at the pinned root and switches to Sequence for a nested scope", async () => {
    api.listActivities.mockResolvedValue({ activities: [sequenceActivity, flowchartActivity, writeLine] });
    api.getExecutable.mockResolvedValue(flowchartExecutable());
    renderWorkbench();

    await vi.waitFor(() => expect(container.querySelector(".wf-mock-react-flow")).toBeTruthy());
    expect(container.querySelector(".wf-instance-breadcrumb")).toBeNull();
    expect(container.querySelector(".wf-execution-scope")).toBeNull();
    expect(container.querySelector(".wf-sequence-designer")).toBeNull();
    click(buttonByText(container, "Show affected activity"));
    await vi.waitFor(() => expect(container.querySelector(".wf-sequence-step[data-runtime-node-id='target-node']")).toBeTruthy());
    expect(container.querySelector(".wf-instance-breadcrumb button")?.textContent).toBe("Root");
    click(buttonByText(container.querySelector(".wf-instance-breadcrumb")!, "Root"));
    await vi.waitFor(() => expect(container.querySelector(".wf-mock-react-flow")).toBeTruthy());
    expect(container.querySelector(".wf-instance-breadcrumb")).toBeNull();
    expect(container.querySelector(".wf-sequence-designer")).toBeNull();
  });

  it("keeps measured BPMN runtime nodes and incident cues visible when incident navigation rebuilds overlays", async () => {
    useActualReactFlow.enabled = true;
    vi.stubGlobal("DOMMatrixReadOnly", class { readonly m22 = 1; });
    api.listActivities.mockResolvedValue({ activities: [sequenceActivity, bpmnActivity, writeLine] });
    api.getExecutable.mockResolvedValue(bpmnExecutable());
    const originalGetBoundingClientRect = HTMLElement.prototype.getBoundingClientRect;
    const nodeBounds = { x: 0, y: 0, width: 220, height: 110, top: 0, right: 220, bottom: 110, left: 0, toJSON: () => ({}) } as DOMRect;
    const boundsSpy = vi.spyOn(HTMLElement.prototype, "getBoundingClientRect").mockImplementation(function (this: HTMLElement) {
      return this.classList.contains("react-flow__node") ? nodeBounds : originalGetBoundingClientRect.call(this);
    });
    const widthSpy = vi.spyOn(HTMLElement.prototype, "offsetWidth", "get").mockImplementation(function (this: HTMLElement) {
      return this.classList.contains("react-flow__node") ? 220 : 0;
    });
    const heightSpy = vi.spyOn(HTMLElement.prototype, "offsetHeight", "get").mockImplementation(function (this: HTMLElement) {
      return this.classList.contains("react-flow__node") ? 110 : 0;
    });
    try {
      renderWorkbench();

      const task = () => container.querySelector<HTMLElement>(".react-flow__node[data-id='bpmn-task']");
      await vi.waitFor(() => expect(task()).toBeTruthy());
      await vi.waitFor(() => {
        expect(task()).toBeTruthy();
        expect(getComputedStyle(task()!).visibility).toBe("visible");
        expect(task()?.querySelector(".wf-bpmn-incident-action")).toBeTruthy();
      });

      click(buttonByText(container, "Show affected activity"));
      await vi.waitFor(() => expect(container.querySelector("[data-tab-id='activity']")?.getAttribute("aria-selected")).toBe("true"));
      expect(getComputedStyle(task()!).visibility).toBe("visible");
      expect(task()?.querySelector(".wf-bpmn-incident-action")).toBeTruthy();

      click(container.querySelector<HTMLButtonElement>("[data-tab-id='issues']"));
      click(buttonByText(container, "Show affected activity"));
      await vi.waitFor(() => expect(container.querySelector("[data-tab-id='activity']")?.getAttribute("aria-selected")).toBe("true"));
      expect(getComputedStyle(task()!).visibility).toBe("visible");
      expect(task()?.querySelector(".wf-bpmn-incident-action")).toBeTruthy();
    } finally {
      boundsSpy.mockRestore();
      widthSpy.mockRestore();
      heightSpy.mockRestore();
    }
  });

  it("restores the nested canvas from a maximized Issues view and keeps input data navigation in Activity", async () => {
    renderWorkbench();

    await vi.waitFor(() => expect(container.querySelector(".wf-instance-detail-workbench.inspector-maximized")).toBeTruthy());
    expect(container.querySelector("[data-tab-id='issues']")?.getAttribute("aria-selected")).toBe("true");
    click(buttonByText(container, "Show affected activity"));

    await vi.waitFor(() => expect(container.querySelector(".wf-instance-detail-workbench.inspector-maximized")).toBeNull());
    await vi.waitFor(() => expect(container.querySelector("[data-runtime-node-id='target-node']")).toBeTruthy());
    expect(container.querySelector("[data-runtime-node-id='target-node']")?.getAttribute("data-selected")).toBe("true");
    expect(container.querySelector("[data-tab-id='activity']")?.getAttribute("aria-selected")).toBe("true");

    click(container.querySelector<HTMLButtonElement>("[data-tab-id='issues']"));
    click(buttonByText(container, "View input data"));
    await vi.waitFor(() => expect(container.querySelector("[data-tab-id='activity']")?.getAttribute("aria-selected")).toBe("true"));
    await vi.waitFor(() => expect(container.querySelector(".wf-input-inspection-info")?.getAttribute("aria-expanded")).toBe("true"));
  });

  it("reframes and refocuses the same affected activity on each explicit activation", async () => {
    renderWorkbench();

    await vi.waitFor(() => expect(container.querySelector(".wf-instance-detail-workbench.inspector-maximized")).toBeTruthy());
    click(buttonByText(container, "Show affected activity"));
    await vi.waitFor(() => expect(scrollIntoView).toHaveBeenCalledTimes(1));
    await vi.waitFor(() => expect(container.querySelector("[data-runtime-node-id='target-node']")).toBeTruthy());
    const targetNode = container.querySelector<HTMLButtonElement>("[data-runtime-node-id='target-node']")!;
    await vi.waitFor(() => expect(document.activeElement).toBe(targetNode));
    const focus = vi.spyOn(targetNode, "focus");

    targetNode.blur();
    expect(document.activeElement).not.toBe(targetNode);
    click(container.querySelector<HTMLButtonElement>("[data-tab-id='issues']"));
    const showAffectedActivityAgain = buttonByText(container, "Show affected activity");
    expect(showAffectedActivityAgain).toBeTruthy();
    click(showAffectedActivityAgain);
    await vi.waitFor(() => expect(scrollIntoView).toHaveBeenCalledTimes(2));
    await vi.waitFor(() => expect(focus).toHaveBeenCalledTimes(1));
    expect(document.activeElement).toBe(targetNode);
    expect(scrollIntoView).toHaveBeenLastCalledWith({ block: "nearest", inline: "nearest", behavior: "auto" });
    expect(mockFlowInstance.fitView).not.toHaveBeenCalled();
  });

  it("opens a direct Issues tab query after the workbench measures at phone width", async () => {
    observedWidth = 390;
    renderWorkbench();

    await vi.waitFor(() => expect(container.querySelector(".wf-instance-detail-workbench.narrow-inspector-view")).toBeTruthy());
    click(container.querySelector<HTMLButtonElement>("[aria-label='Back to workflow run canvas']"));
    await vi.waitFor(() => expect(container.querySelector(".wf-instance-detail-workbench.narrow-canvas-view")).toBeTruthy());
  });

  it("opens and focuses an exact activity execution deep link even when it is absent from the run summary", async () => {
    api.getWorkflowInstance.mockResolvedValue(workflowDetails({ activities: [], incidents: [] }));
    api.supportsActivityExecutionInspection.mockResolvedValue(true);
    api.getActivityExecutionInspection.mockResolvedValue(activityInspection({ incidents: [] }));

    renderWorkbench("activity", "execution-target");

    await vi.waitFor(() => expect(container.querySelector(".wf-instance-inspector [data-tab-id='activity']")?.getAttribute("aria-selected")).toBe("true"));
    await vi.waitFor(() => expect(api.getActivityExecutionInspection).toHaveBeenCalledWith(
      expect.anything(), "run-1", "execution-target", expect.anything()));
    await vi.waitFor(() => expect(container.querySelector(".wf-activity-overview")?.textContent).toContain("Selected activity"));
    await vi.waitFor(() => expect(container.querySelector("[data-runtime-node-id='target-node']")?.getAttribute("data-selected")).toBe("true"));
    await vi.waitFor(() => expect(document.activeElement).toBe(container.querySelector(".wf-sequence-step[data-id='target-node']")));
    expect(scrollIntoView).toHaveBeenCalled();
  });

  it.each([true, false])("opens an activity-only phone link only when its exact execution resolves (%s)", async found => {
    observedWidth = 320;
    api.getWorkflowInstance.mockResolvedValue(workflowDetails({ activities: [], incidents: [] }));
    api.supportsActivityExecutionInspection.mockResolvedValue(true);
    if (found) api.getActivityExecutionInspection.mockResolvedValue(activityInspection({ incidents: [] }));
    else api.getActivityExecutionInspection.mockRejectedValue({ status: 404 });
    renderWorkbench("activity", "execution-target");

    await vi.waitFor(() => expect(container.querySelector(".run-layout-narrow")).toBeTruthy());
    await vi.waitFor(() => expect(api.getActivityExecutionInspection.mock.calls.map(call => call.slice(0, 3))).toContainEqual([
      expect.anything(), "run-1", "execution-target"]));
    await vi.waitFor(() => expect(container.querySelector(".narrow-inspector-view") !== null).toBe(found));
    expect(container.querySelector(".narrow-canvas-view") !== null).toBe(!found);
    await vi.waitFor(() => expect(container.querySelector(".wf-activity-overview") !== null).toBe(found));
    expect(container.querySelector(".wf-run-diagram-view")?.hasAttribute("hidden")).toBe(false);
    expect(historyApi.getWorkflowHistoryEvent).not.toHaveBeenCalled();
    expect(historyApi.getWorkflowHistoryBookmark).not.toHaveBeenCalled();
    expect(valueApi.getActivityExecutionValuePayload).not.toHaveBeenCalled();
  });

  it.each(["event", "bookmark"] as const)("opens unavailable exact %s details on a phone without requiring an activity owner", async kind => {
    observedWidth = 320;
    api.getWorkflowInstance.mockResolvedValue(workflowDetails({ activities: [], incidents: [] }));
    const id = kind === "event" ? "purged-event" : "missing-bookmark";
    const parameter = kind === "event" ? "historyEvent" : "bookmark";
    const historySearch = `?${parameter}=${id}&returnTo=%2Fuser-tasks&keep=unchanged`;
    window.history.replaceState(null, "", `/workflows/instances/run-1${historySearch}`);
    historyApi.getWorkflowHistoryEvent.mockRejectedValue({ status: 404 });
    historyApi.getWorkflowHistoryBookmark.mockRejectedValue({ status: 404 });
    renderWorkbench("timeline", null, "timeline", historySearch);

    await vi.waitFor(() => expect(container.querySelector(".run-layout-narrow.narrow-inspector-view")).toBeTruthy());
    const inspector = container.querySelector<HTMLElement>("[aria-label='Run details panel']")!;
    await vi.waitFor(() => expect(inspector.textContent).toContain("This recorded target is unavailable or no longer retained."));
    expect(inspector.closest("[hidden]")).toBeNull();
    expect(inspector.querySelector("[data-tab-id='activity']")?.getAttribute("aria-selected")).toBe("true");
    expect(container.querySelector(".wf-run-history-view")?.hasAttribute("hidden")).toBe(false);
    expect(container.querySelector(".wf-run-diagram-view")?.hasAttribute("hidden")).toBe(true);
    const exactRead = kind === "event" ? historyApi.getWorkflowHistoryEvent : historyApi.getWorkflowHistoryBookmark;
    const otherRead = kind === "event" ? historyApi.getWorkflowHistoryBookmark : historyApi.getWorkflowHistoryEvent;
    expect(exactRead).toHaveBeenCalledTimes(1);
    expect(exactRead).toHaveBeenCalledWith(expect.anything(), "run-1", id, expect.anything());
    expect(otherRead).not.toHaveBeenCalled();
    expect(api.getActivityExecutionInspection).not.toHaveBeenCalled();
    expect(valueApi.getActivityExecutionValuePayload).not.toHaveBeenCalled();
    expect(new URLSearchParams(window.location.search).get(parameter)).toBe(id);
    expect(new URLSearchParams(window.location.search).get("returnTo")).toBe("/user-tasks");
    expect(new URLSearchParams(window.location.search).get("keep")).toBe("unchanged");
  });

  it.each(["issues", "details"] as const)("preserves an explicit %s phone startup tab with a retained history target", async tab => {
    observedWidth = 320;
    api.getWorkflowInstance.mockResolvedValue(workflowDetails({ activities: [], incidents: [] }));
    const historySearch = `?historyEvent=retained-event&tab=${tab}`;
    window.history.replaceState(null, "", `/workflows/instances/run-1${historySearch}`);
    renderWorkbench(tab, null, "timeline", historySearch);

    await vi.waitFor(() => expect(container.querySelector(".run-layout-narrow.narrow-inspector-view")).toBeTruthy());
    const inspector = container.querySelector<HTMLElement>("[aria-label='Run details panel']")!;
    expect(inspector.querySelector(`[data-tab-id='${tab}']`)?.getAttribute("aria-selected")).toBe("true");
    if (tab === "issues") expect(inspector.textContent).toContain("No incidents recorded.");
    else expect(inspector.querySelector(".wf-instance-meta")?.textContent).toContain("Run Kind");
    expect(historyApi.getWorkflowHistoryEvent).not.toHaveBeenCalled();
    expect(new URLSearchParams(window.location.search).get("historyEvent")).toBe("retained-event");
    await vi.waitFor(() => expect(container.querySelector(".wf-run-history-view")?.hasAttribute("hidden")).toBe(false));

    click(inspector.querySelector<HTMLButtonElement>("[data-tab-id='activity']"));
    await vi.waitFor(() => expect(inspector.querySelector("[aria-label='History event details']")).toBeTruthy());
    expect(historyApi.getWorkflowHistoryEvent).toHaveBeenCalledWith(expect.anything(), "run-1", "retained-event", expect.anything());
    expect(new URLSearchParams(window.location.search).get("historyEvent")).toBe("retained-event");
    expect(valueApi.getActivityExecutionValuePayload).not.toHaveBeenCalled();
  });

  it("expands journal event details inline without switching away from the activity tab, and supports cross-navigation back to Journal", async () => {
    api.getWorkflowInstance.mockResolvedValue(workflowDetails({ incidents: [] }));
    historyApi.getWorkflowHistoryEvent.mockResolvedValue({
      coverage: historyCoverage,
      event: historyEvent(1, {
        historyEventId: "event-1",
        activityExecutionId: "execution-target",
        bookmarkId: "bookmark-1"
      }),
      readAt: "2026-11-05T09:00:05Z"
    });
    renderWorkbench("activity", "execution-target", "timeline");
    await showActivityEventsTab();
    await vi.waitFor(() => expect(container.querySelector(".wf-activity-history .wf-history-event")).toBeTruthy());
    expect(container.querySelector(".wf-run-history-view")?.hasAttribute("hidden")).toBe(false);
    expect(container.querySelector(".wf-run-diagram-view")?.hasAttribute("hidden")).toBe(true);
    expect(container.querySelector("[data-tab-id='events']")?.getAttribute("aria-selected")).toBe("true");

    const journalEvent = container.querySelector<HTMLButtonElement>(".wf-activity-history .wf-history-event")!;
    expect(journalEvent.getAttribute("aria-expanded")).toBe("false");
    journalEvent.focus();
    click(journalEvent);

    await vi.waitFor(() => expect(buttonByText(container, "Inspect bookmark →")).toBeTruthy());
    expect(container.querySelector(".wf-activity-history [aria-label='History event details']")).toBeTruthy();
    expect(journalEvent.getAttribute("aria-expanded")).toBe("true");
    // Activity header, tabs, and journal list stay visible in place.
    expect(container.querySelector(".wf-activity-history")?.closest("[hidden]")).toBeNull();
    expect(container.querySelector(".wf-activity-overview")?.closest("[hidden]")).toBeNull();
    expect(container.querySelector("[data-tab-id='events']")?.getAttribute("aria-selected")).toBe("true");
    expect(buttonByText(container, "Back to activity inspection")).toBeUndefined();
    expect(container.querySelector(".wf-history-inspection-inline")?.textContent).not.toContain("Inspect owning execution");
    expect(document.activeElement).toBe(journalEvent);

    // Cross-navigating to a bookmark opens the full inspection view and Back returns to the Events tab.
    const bookmarkBtn = buttonByText(container, "Inspect bookmark →")!;
    click(bookmarkBtn);
    await vi.waitFor(() => expect(container.querySelector("[aria-label='Bookmark lifecycle']")).toBeTruthy());
    expect(container.querySelector(".wf-activity-history")?.closest("[hidden]")).toBeTruthy();
    click(buttonByText(container, "Back to activity inspection"));
    await vi.waitFor(() => expect(container.querySelector("[aria-label='Bookmark lifecycle']")).toBeNull());
    expect(container.querySelector("[data-tab-id='events']")?.getAttribute("aria-selected")).toBe("true");
    expect(container.querySelector(".wf-activity-overview")?.closest("[hidden]")).toBeNull();

    // Clicking the expanded journal row again collapses it cleanly.
    click(journalEvent);
    await vi.waitFor(() => expect(container.querySelector(".wf-activity-history [aria-label='History event details']")).toBeNull());
    expect(journalEvent.getAttribute("aria-expanded")).toBe("false");
  });

  it("opens Diagram itself when leaving the stacked Timeline on a phone", async () => {
    observedWidth = 320;
    renderWorkbench("activity", "execution-target", "timeline");
    await vi.waitFor(() => expect(container.querySelector(".run-layout-narrow.wf-run-history-workspace")).toBeTruthy());
    click(buttonByText(container, "Diagram"));
    await vi.waitFor(() => expect(container.querySelector(".run-layout-narrow.narrow-canvas-view")).toBeTruthy());
    expect(container.querySelector(".wf-run-diagram-view")?.hasAttribute("hidden")).toBe(false);
    expect(container.querySelector(".wf-run-history-view")?.hasAttribute("hidden")).toBe(true);
  });

  it("leaves another retained workspace's URL and selection untouched", async () => {
    window.history.replaceState({ workspace: "other" }, "", "/workflows/instances/other?selected=other-owner&bookmark=other-bookmark&returnTo=%2Fuser-tasks");
    renderWorkbench("activity", "execution-target", "timeline");
    await vi.waitFor(() => expect(container.querySelector(".wf-instance-detail-workbench")).toBeTruthy());
    click(buttonByText(container, "Diagram"));
    expect(window.location.pathname).toBe("/workflows/instances/other");
    expect(new URLSearchParams(window.location.search).get("selected")).toBe("other-owner");
    expect(new URLSearchParams(window.location.search).get("bookmark")).toBe("other-bookmark");
    expect(new URLSearchParams(window.location.search).get("view")).toBeNull();
    expect(window.history.state).toEqual({ workspace: "other" });
    window.history.replaceState(null, "", "/");
  });

  it("keeps the selected occurrence in the URL so a reload reopens it (spec 260 FR-423)", async () => {
    window.history.replaceState(null, "", "/workflows/instances/run-1?activityExecutionId=execution-target&tab=activity");
    api.getWorkflowInstance.mockResolvedValue(workflowDetails({ incidents: [] }));
    api.supportsActivityExecutionInspection.mockResolvedValue(true);
    api.getActivityExecutionInspection.mockResolvedValue(activityInspection({ incidents: [] }));

    renderWorkbench("activity", "execution-target");

    await vi.waitFor(() => expect(new URLSearchParams(window.location.search).get("selected")).toBe("execution-target"));
    click(container.querySelector<HTMLButtonElement>(".wf-sequence-step[data-id='target-node']"));
    // A design node is not an occurrence, so the URL no longer names one.
    await vi.waitFor(() => expect(new URLSearchParams(window.location.search).get("selected")).toBeNull());
    window.history.replaceState(null, "", "/");
  });

  it("does not restore Activity or reopen the drawer after a user changes tab and closes during lookup", async () => {
    observedWidth = 600;
    api.getWorkflowInstance.mockResolvedValue(workflowDetails({ activities: [] }));
    api.supportsActivityExecutionInspection.mockReset().mockResolvedValueOnce(false).mockResolvedValue(true);
    const lookup = deferred<ActivityExecutionInspection>();
    api.getActivityExecutionInspection.mockReturnValue(lookup.promise);

    renderWorkbench();
    await vi.waitFor(() => expect(container.querySelector(".wf-instance-detail-workbench.inspector-drawer-open")).toBeTruthy());
    click(buttonByText(container, "View input data"));
    await vi.waitFor(() => expect(api.getActivityExecutionInspection).toHaveBeenCalledTimes(1));
    click(container.querySelector<HTMLButtonElement>("[data-tab-id='details']"));
    click(container.querySelector<HTMLButtonElement>("[aria-label='Close run details panel']"));
    await vi.waitFor(() => expect(container.querySelector(".wf-instance-detail-workbench.inspector-drawer-open")).toBeNull());

    lookup.resolve(activityInspection());
    await vi.waitFor(() => expect(container.querySelector("[data-tab-id='details']")?.getAttribute("aria-selected")).toBe("true"));
    expect(container.querySelector(".wf-instance-detail-workbench.inspector-drawer-open")).toBeNull();
  });

  it("clears stale incident state on refresh and ignores an exact lookup that completes afterward", async () => {
    api.getWorkflowInstance.mockResolvedValue(workflowDetails({ activities: [] }));
    api.supportsActivityExecutionInspection.mockReset()
      .mockResolvedValueOnce(false)
      .mockResolvedValueOnce(true)
      .mockResolvedValueOnce(false)
      .mockResolvedValueOnce(true)
      .mockResolvedValueOnce(false);
    const lateLookup = deferred<ActivityExecutionInspection>();
    let lookupCount = 0;
    api.getActivityExecutionInspection.mockImplementation(() => {
      lookupCount++;
      if (lookupCount === 1) return Promise.reject(Object.assign(new Error("Forbidden"), { status: 403 }));
      return lateLookup.promise;
    });

    renderWorkbench();
    await vi.waitFor(() => expect(container.querySelector(".wf-instance-detail-workbench")).toBeTruthy());
    click(buttonByText(container, "View input data"));
    await vi.waitFor(() => expect(container.textContent).toContain("You do not have permission to inspect this activity execution"));
    expect(container.querySelector(".wf-instance-incident[data-selected='true']")).toBeTruthy();

    click(container.querySelector<HTMLButtonElement>('button[aria-label="Refresh execution"]')!);
    await vi.waitFor(() => expect(api.getWorkflowInstance).toHaveBeenCalledTimes(2));
    await vi.waitFor(() => expect(container.textContent).not.toContain("You do not have permission to inspect this activity execution"));
    await vi.waitFor(() => expect(container.querySelector(".wf-instance-incident-summary")).toBeTruthy());
    expect(container.querySelector(".wf-instance-incident[data-selected='true']")).toBeNull();

    click(buttonByText(container, "View input data"));
    await vi.waitFor(() => expect(api.supportsActivityExecutionInspection).toHaveBeenCalledTimes(4));
    await vi.waitFor(() => expect(api.getActivityExecutionInspection).toHaveBeenCalledTimes(2));
    click(container.querySelector<HTMLButtonElement>('button[aria-label="Refresh execution"]')!);
    await vi.waitFor(() => expect(api.getWorkflowInstance).toHaveBeenCalledTimes(3));
    await vi.waitFor(() => expect(container.querySelector(".wf-instance-incident-summary")).toBeTruthy());
    expect(container.querySelector(".wf-instance-incident[data-selected='true']")).toBeNull();

    lateLookup.resolve(activityInspection());
    await lateLookup.promise;
    await new Promise(resolve => setTimeout(resolve, 0));
    expect(container.querySelector(".wf-instance-incident[data-selected='true']")).toBeNull();
    expect(container.querySelector("[data-tab-id='issues']")?.getAttribute("aria-selected")).toBe("true");
  });

  it("keeps denied and mismatched activity data unavailable while retrying only transient failures", async () => {
    const incidents = [
      incident({ incidentId: "denied-incident", activityExecutionId: "denied-execution" }),
      incident({ incidentId: "mismatch-incident", activityExecutionId: "mismatch-execution" }),
      incident({ incidentId: "transient-incident", activityExecutionId: "transient-execution" })
    ];
    api.getWorkflowInstance.mockResolvedValue(workflowDetails({ activities: [], incidents }));
    api.supportsActivityExecutionInspection.mockResolvedValue(true);
    let transientAttempt = 0;
    let phase = "initial";
    const inspectionTrace: unknown[] = [];
    api.getActivityExecutionInspection.mockImplementation(async (_context, workflowExecutionId: string, activityExecutionId: string) => {
      if (inspectionTrace.length < 12) inspectionTrace.push({ workflowExecutionId, activityExecutionId, phase, transientAttempt,
        stack: new Error().stack?.split("\n").slice(1, 7) });
      if (activityExecutionId === "denied-execution") throw Object.assign(new Error("Forbidden"), { status: 403 });
      if (activityExecutionId === "mismatch-execution") return activityInspection({ activityExecutionId: "different-execution", workflowExecutionId });
      transientAttempt++;
      if (transientAttempt === 1) throw new Error("Runtime unavailable");
      return activityInspection({ activityExecutionId, workflowExecutionId });
    });

    renderWorkbench();
    try {
      await vi.waitFor(() => expect(container.textContent).toContain("You do not have permission to inspect 1 exact activity execution"));
      expect(container.textContent).toContain("Runtime returned a different run or activity execution for 1 association");
      expect(api.getActivityExecutionInspection.mock.calls.map(([, , id]) => id)).toEqual([
        "denied-execution", "mismatch-execution", "transient-execution"
      ]);
      expect(container.textContent).toContain("Some affected activities are not shown yet (1 remaining)");
    } catch (error) {
      console.error("Initial incident association diagnostic", JSON.stringify({ inspectionTrace,
        runReads: api.getWorkflowInstance.mock.calls.length, executableReads: api.getExecutable.mock.calls.length,
        inspectionSupportReads: api.supportsActivityExecutionInspection.mock.calls.length }));
      throw error;
    }
    phase = "manual-retry";
    click(buttonByText(container, "Load more affected activities (1)"));

    await vi.waitFor(() => expect(transientAttempt).toBe(2));
    await vi.waitFor(() => expect(container.textContent).not.toContain("Loading affected activities..."));
    expect(api.getActivityExecutionInspection.mock.calls.map(([, , activityExecutionId]) => activityExecutionId)).toEqual([
      "denied-execution",
      "mismatch-execution",
      "transient-execution",
      "transient-execution"
    ]);
    expect(buttonByText(container, "Load more affected activities (1)")).toBeUndefined();
    expect(container.textContent).toContain("You do not have permission to inspect 1 exact activity execution");
    expect(container.textContent).toContain("Runtime returned a different run or activity execution for 1 association");
    expect(container.textContent).not.toContain("Some affected activities are not shown yet");
  });

  it("uses the pinned graph to label node-only incidents when exact execution inspection is absent", async () => {
    const nodeOnlyIncident = incident({
      activityExecutionId: null,
      executableNodeId: "compiled-target",
      metadata: { "runtime.inputKey": "text" }
    });
    api.getWorkflowInstance.mockResolvedValue(workflowDetails({ activities: [], incidents: [nodeOnlyIncident] }));
    const pinnedExecutable = executable();
    const nestedActivity = pinnedExecutable.rootActivity.childSlots[0]!.activities[0]!.childSlots[0]!.activities[0]!;
    nestedActivity.activityTypeVersion = "0.9.0";
    pinnedExecutable.chosenReference = {
      ...pinnedExecutable.chosenReference!,
      activityPresentation: [{ executableNodeId: "compiled-target", displayName: "Frozen Write Line" }]
    };
    api.getExecutable.mockResolvedValue(pinnedExecutable);

    renderWorkbench();

    await vi.waitFor(() => expect(container.querySelector(".wf-instance-incident-summary strong")?.textContent)
      .toBe("Frozen Write Line · Text input"));
    expect(api.getActivityExecutionInspection).not.toHaveBeenCalled();
  });

  it("keeps the visible incident summary in the selection button's accessible name", async () => {
    renderWorkbench();
    await vi.waitFor(() => expect(container.querySelector(".wf-instance-incident-summary")).toBeTruthy());

    const summary = container.querySelector<HTMLButtonElement>(".wf-instance-incident-summary")!;
    expect(summary.hasAttribute("aria-label")).toBe(false);
    expect(summary.textContent).toContain("Write Line · Text input");
    expect(summary.textContent).toContain("The Text input failed.");
    expect(summary.textContent).toContain("Needs intervention · Open");
  });

  it("clears input focus when a different incident is selected", async () => {
    const firstActivity = {
      ...activityExecution(),
      activityExecutionId: "execution-first",
      executableNodeId: "compiled-first",
      authoredActivityId: "target-first",
      incidentIds: ["incident-first"]
    };
    const secondActivity = {
      ...activityExecution(),
      activityExecutionId: "execution-second",
      executableNodeId: "compiled-second",
      authoredActivityId: "target-second",
      incidentIds: ["incident-second"]
    };
    const firstIncident = incident({ incidentId: "incident-first", activityExecutionId: "execution-first", executableNodeId: "compiled-first", failureType: "FirstFailure", message: "First failure." });
    const secondIncident = incident({ incidentId: "incident-second", activityExecutionId: "execution-second", executableNodeId: "compiled-second", failureType: "SecondFailure", message: "Second failure." });
    api.getWorkflowInstance.mockResolvedValue(workflowDetails({ activities: [firstActivity, secondActivity], incidents: [firstIncident, secondIncident] }));
    api.getActivityExecutionInspection.mockImplementation((_context, workflowExecutionId: string, activityExecutionId: string) =>
      Promise.resolve(activityInspection({ activityExecutionId, workflowExecutionId })));

    renderWorkbench();
    await vi.waitFor(() => expect(container.querySelector(".wf-instance-detail-workbench")).toBeTruthy());
    click(buttonByText(container, "View input data"));
    await vi.waitFor(() => expect(container.querySelector(".wf-input-inspection-info")?.getAttribute("aria-expanded")).toBe("true"));

    click(container.querySelector<HTMLButtonElement>("[data-tab-id='issues']"));
    click([...container.querySelectorAll<HTMLButtonElement>(".wf-instance-incident-summary")]
      .find(button => button.textContent?.includes("Second failure.")));
    click(container.querySelector<HTMLButtonElement>("[data-tab-id='activity']"));

    await vi.waitFor(() => expect(container.textContent).toContain("execution-second"));
    await vi.waitFor(() => expect(container.querySelector(".wf-input-inspection-info")).toBeTruthy());
    expect(container.querySelector(".wf-input-inspection-info")?.getAttribute("aria-expanded")).toBe("false");
  });

  it("clears a denied incident lookup message when a healthy activity is selected", async () => {
    const deniedIncident = incident({
      incidentId: "incident-denied",
      activityExecutionId: "execution-denied",
      executableNodeId: "compiled-denied",
      failureType: "DeniedFailure"
    });
    const healthyActivity = {
      ...activityExecution(),
      activityExecutionId: "execution-healthy",
      executableNodeId: "compiled-healthy",
      authoredActivityId: "healthy-node",
      incidentCount: 0,
      incidentIds: []
    };
    api.getWorkflowInstance.mockResolvedValue(workflowDetails({ activities: [healthyActivity], incidents: [deniedIncident] }));
    api.supportsActivityExecutionInspection.mockReset().mockResolvedValueOnce(false).mockResolvedValue(true);
    api.getActivityExecutionInspection.mockImplementation((_context, workflowExecutionId: string, activityExecutionId: string) =>
      activityExecutionId === "execution-denied"
        ? Promise.reject(Object.assign(new Error("Forbidden"), { status: 403 }))
        : Promise.resolve(activityInspection({ activityExecutionId, workflowExecutionId })));

    renderWorkbench();
    await vi.waitFor(() => expect(container.querySelector(".wf-instance-detail-workbench")).toBeTruthy());
    click(buttonByText(container, "View input data"));
    await vi.waitFor(() => expect(container.textContent).toContain("You do not have permission to inspect this activity execution"));

    click(buttonByText(container, "Timeline"));
    await switchToEventsMode();
    await vi.waitFor(() => expect(container.querySelector(".wf-history-event")).toBeTruthy());
    click(container.querySelector<HTMLButtonElement>(".wf-history-event"));
    expect(buttonByText(container, "Timeline")?.getAttribute("aria-selected")).toBe("true");
    await vi.waitFor(() => expect(container.querySelector("[aria-label='History event details']")).toBeTruthy());
    await vi.waitFor(() => expect(buttonByText(container, "Inspect owning execution →")).toBeTruthy());
    click(buttonByText(container, "Inspect owning execution →"));
    await vi.waitFor(() => expect(container.querySelector("[data-tab-id='activity']")?.getAttribute("aria-selected")).toBe("true"));
    await vi.waitFor(() => expect(container.textContent).toContain("execution-healthy"));
    click(container.querySelector<HTMLButtonElement>("[data-tab-id='issues']"));

    expect(container.textContent).not.toContain("You do not have permission to inspect this activity execution");
  });

  it("does not cache an on-demand association after Refresh replaces the run snapshot", async () => {
    const oldIncident = incident({ incidentId: "incident-old", failureType: "OldFailure" });
    const refreshedIncident = incident({
      incidentId: "incident-current",
      failureType: "RefreshedFailure",
      status: "Resolved",
      isBlocking: false
    });
    const refreshedActivity = {
      ...activityExecution(),
      status: "Completed",
      completedAt: "2026-10-01T12:01:00Z",
      incidentCount: 0,
      incidentIds: []
    };
    api.getWorkflowInstance
      .mockResolvedValueOnce(workflowDetails({ activities: [], incidents: [oldIncident] }))
      .mockResolvedValueOnce(workflowDetails({ activities: [refreshedActivity], incidents: [refreshedIncident] }));
    api.supportsActivityExecutionInspection.mockReset()
      .mockResolvedValueOnce(false)
      .mockResolvedValueOnce(true)
      .mockResolvedValueOnce(false);
    const lateLookup = deferred<ActivityExecutionInspection>();
    api.getActivityExecutionInspection.mockReturnValue(lateLookup.promise);

    renderWorkbench();
    await vi.waitFor(() => expect(container.querySelector(".wf-instance-detail-workbench")).toBeTruthy());
    click(buttonByText(container, "View input data"));
    await vi.waitFor(() => expect(api.getActivityExecutionInspection).toHaveBeenCalledTimes(1));

    click(container.querySelector<HTMLButtonElement>('button[aria-label="Refresh execution"]')!);
    await vi.waitFor(() => expect(api.getWorkflowInstance).toHaveBeenCalledTimes(2));
    await vi.waitFor(() => expect(container.textContent).toContain("RefreshedFailure"));
    click(buttonByText(container, "Timeline"));
    await switchToEventsMode();
    await vi.waitFor(() => expect(container.querySelector(".wf-history-event")).toBeTruthy());
    click(container.querySelector<HTMLButtonElement>(".wf-history-event"));
    expect(buttonByText(container, "Timeline")?.getAttribute("aria-selected")).toBe("true");
    await vi.waitFor(() => expect(container.querySelector("[aria-label='History event details']")).toBeTruthy());
    await vi.waitFor(() => expect(buttonByText(container, "Inspect owning execution →")).toBeTruthy());
    click(buttonByText(container, "Inspect owning execution →"));
    await vi.waitFor(() => expect(container.querySelector("[data-tab-id='activity']")?.getAttribute("aria-selected")).toBe("true"));
    await vi.waitFor(() => expect(container.querySelector(".wf-activity-overview-status")?.textContent).toContain("Completed"));

    lateLookup.resolve(activityInspection({
      activityExecutionId: "execution-target",
      status: "Faulted",
      incidents: [oldIncident]
    }));
    await lateLookup.promise;
    await new Promise(resolve => setTimeout(resolve, 0));

    expect(container.querySelector(".wf-activity-overview-status")?.textContent).toContain("Completed");
    const incidentCount = [...container.querySelectorAll(".wf-activity-summary-grid dt")]
      .find(label => label.textContent === "Incidents")?.nextElementSibling?.textContent;
    expect(incidentCount).toBe("0");
  });

  it("does not cache a Load more response after Refresh replaces activity statuses", async () => {
    const lastIndex = 50;
    const executionId = (index: number) => `execution-${index}`;
    const activityAt = (index: number, status: "Faulted" | "Completed") => ({
      ...activityExecution(),
      activityExecutionId: executionId(index),
      executableNodeId: `compiled-${index}`,
      authoredActivityId: `target-${index}`,
      status,
      scheduledAt: new Date(Date.UTC(2026, 9, 1, 12, 0, index)).toISOString(),
      completedAt: status === "Completed" ? "2026-10-01T12:01:00Z" : null,
      incidentCount: status === "Completed" ? 0 : 1,
      incidentIds: status === "Completed" ? [] : [`incident-${index}`]
    });
    const incidentAt = (index: number, status: "Open" | "Resolved") => incident({
      incidentId: `incident-${index}`,
      activityExecutionId: executionId(index),
      executableNodeId: `compiled-${index}`,
      failureType: `${status}Failure-${index}`,
      status,
      isBlocking: status === "Open"
    });
    const initialIncidents = Array.from({ length: lastIndex + 1 }, (_, index) => incidentAt(index, "Open"));
    const refreshedIncidents = Array.from({ length: lastIndex + 1 }, (_, index) => incidentAt(index, "Resolved"));
    const refreshedActivities = Array.from({ length: lastIndex + 1 }, (_, index) => activityAt(index, "Completed"));
    const lateLookup = deferred<ActivityExecutionInspection>();
    api.getWorkflowInstance
      .mockResolvedValueOnce(workflowDetails({ activities: [], incidents: initialIncidents }))
      .mockResolvedValueOnce(workflowDetails({ activities: refreshedActivities, incidents: refreshedIncidents }));
    api.supportsActivityExecutionInspection.mockResolvedValue(true);
    api.getActivityExecutionInspection.mockImplementation((_context, workflowExecutionId: string, activityExecutionId: string) => {
      const index = Number(activityExecutionId.replace("execution-", ""));
      if (index === lastIndex) return lateLookup.promise;
      return Promise.resolve(activityInspection({
        activityExecutionId,
        workflowExecutionId,
        executableNodeId: `compiled-${index}`,
        authoredActivityId: `target-${index}`,
        incidents: [initialIncidents[index]!]
      }));
    });

    renderWorkbench();
    await vi.waitFor(() => expect(buttonByText(container, "Load more affected activities (1)")).toBeTruthy());
    click(buttonByText(container, "Load more affected activities (1)"));
    await vi.waitFor(() => expect(api.getActivityExecutionInspection).toHaveBeenCalledTimes(lastIndex + 1));

    click(container.querySelector<HTMLButtonElement>('button[aria-label="Refresh execution"]')!);
    await vi.waitFor(() => expect(api.getWorkflowInstance).toHaveBeenCalledTimes(2));
    await vi.waitFor(() => expect(container.textContent).toContain("ResolvedFailure-50"));
    click(buttonByText(container, "Timeline"));
    await switchToEventsMode();
    await vi.waitFor(() => expect(container.querySelectorAll(".wf-history-event")).toHaveLength(lastIndex + 1));
    const timelineEntries = container.querySelectorAll<HTMLButtonElement>(".wf-history-event");
    expect(timelineEntries).toHaveLength(lastIndex + 1);
    click(timelineEntries[lastIndex]);
    await vi.waitFor(() => expect(buttonByText(container, "Inspect owning execution →")).toBeTruthy());
    click(buttonByText(container, "Inspect owning execution →"));
    await vi.waitFor(() => expect(container.querySelector("[data-tab-id='activity']")?.getAttribute("aria-selected")).toBe("true"));
    await vi.waitFor(() => expect(container.textContent).toContain(executionId(lastIndex)));

    lateLookup.resolve(activityInspection({
      activityExecutionId: executionId(lastIndex),
      executableNodeId: `compiled-${lastIndex}`,
      authoredActivityId: `target-${lastIndex}`,
      status: "Faulted",
      incidents: [initialIncidents[lastIndex]!]
    }));
    await lateLookup.promise;
    await new Promise(resolve => setTimeout(resolve, 0));

    expect(container.querySelector(".wf-activity-overview-status")?.textContent).toContain("Completed");
    const incidentCount = [...container.querySelectorAll(".wf-activity-summary-grid dt")]
      .find(label => label.textContent === "Incidents")?.nextElementSibling?.textContent;
    expect(incidentCount).toBe("0");
  });

  it("removes a transiently failed association from Load more after exact on-demand inspection succeeds", async () => {
    api.getWorkflowInstance.mockResolvedValue(workflowDetails({ activities: [], incidents: [incident()] }));
    api.supportsActivityExecutionInspection.mockResolvedValue(true);
    let lookupAttempt = 0;
    api.getActivityExecutionInspection.mockImplementation(async (_context, workflowExecutionId: string, activityExecutionId: string) => {
      lookupAttempt++;
      if (lookupAttempt === 1) throw new Error("Runtime temporarily unavailable");
      return activityInspection({ workflowExecutionId, activityExecutionId });
    });

    renderWorkbench();
    await vi.waitFor(() => expect(buttonByText(container, "Load more affected activities (1)")).toBeTruthy());
    click(buttonByText(container, "View input data"));
    await vi.waitFor(() => expect(container.querySelector("[data-tab-id='activity']")?.getAttribute("aria-selected")).toBe("true"));
    click(container.querySelector<HTMLButtonElement>("[data-tab-id='issues']"));

    await vi.waitFor(() => expect(buttonByText(container, "Load more affected activities (1)")).toBeUndefined());
    expect(container.textContent).not.toContain("Some affected activities are not shown yet");
  });

  it("clears a denied association after on-demand success while preserving another pending activity", async () => {
    const deniedIncident = incident({ incidentId: "incident-denied", activityExecutionId: "execution-denied", failureType: "DeniedFailure" });
    const pendingIncident = incident({ incidentId: "incident-pending", activityExecutionId: "execution-pending", executableNodeId: "compiled-pending", failureType: "PendingFailure" });
    api.getWorkflowInstance.mockResolvedValue(workflowDetails({ activities: [], incidents: [deniedIncident, pendingIncident] }));
    api.supportsActivityExecutionInspection.mockResolvedValue(true);
    let deniedAttempts = 0;
    api.getActivityExecutionInspection.mockImplementation(async (_context, workflowExecutionId: string, activityExecutionId: string) => {
      if (activityExecutionId === "execution-denied") {
        deniedAttempts++;
        if (deniedAttempts === 1) throw Object.assign(new Error("Forbidden"), { status: 403 });
        return activityInspection({ workflowExecutionId, activityExecutionId });
      }
      throw new Error("Runtime temporarily unavailable");
    });

    renderWorkbench();
    await vi.waitFor(() => expect(container.textContent).toContain("You do not have permission to inspect 1 exact activity execution"));
    expect(container.textContent).toContain("Some affected activities are not shown yet (1 remaining)");
    click(buttonByText(container, "View input data"));
    await vi.waitFor(() => expect(container.querySelector("[data-tab-id='activity']")?.getAttribute("aria-selected")).toBe("true"));
    click(container.querySelector<HTMLButtonElement>("[data-tab-id='issues']"));

    await vi.waitFor(() => expect(container.textContent).not.toContain("You do not have permission to inspect 1 exact activity execution"));
    expect(container.textContent).toContain("Some affected activities are not shown yet (1 remaining)");
    expect(buttonByText(container, "Load more affected activities (1)")).toBeTruthy();
  });

  it("marks exact inspection supported after an on-demand success and keeps other unsupported associations pending", async () => {
    const firstIncident = incident({ incidentId: "incident-first", activityExecutionId: "execution-first", failureType: "FirstFailure" });
    const secondIncident = incident({ incidentId: "incident-second", activityExecutionId: "execution-second", executableNodeId: "compiled-second", failureType: "SecondFailure" });
    api.getWorkflowInstance.mockResolvedValue(workflowDetails({ activities: [], incidents: [firstIncident, secondIncident] }));
    api.supportsActivityExecutionInspection.mockReset().mockResolvedValueOnce(false).mockResolvedValue(true);
    api.getActivityExecutionInspection.mockImplementation((_context, workflowExecutionId: string, activityExecutionId: string) =>
      Promise.resolve(activityInspection({ workflowExecutionId, activityExecutionId })));

    renderWorkbench();
    await vi.waitFor(() => expect(container.textContent).toContain("Exact affected activity data is unavailable from this server."));
    click(buttonByText(container, "View input data"));
    await vi.waitFor(() => expect(container.querySelector("[data-tab-id='activity']")?.getAttribute("aria-selected")).toBe("true"));
    click(container.querySelector<HTMLButtonElement>("[data-tab-id='issues']"));

    await vi.waitFor(() => expect(buttonByText(container, "Load more affected activities (1)")).toBeTruthy());
    expect(container.textContent).not.toContain("Exact affected activity data is unavailable from this server.");
    expect(container.textContent).toContain("Some affected activities are not shown yet (1 remaining)");
  });

  it("keeps exact successes authoritative when an older Load more batch settles", async () => {
    const lastIndex = 52;
    const executionId = (index: number) => `execution-${index}`;
    const incidentAt = (index: number) => incident({
      incidentId: `incident-${index}`,
      activityExecutionId: executionId(index),
      executableNodeId: `compiled-${index}`,
      failureType: `Failure-${index}`
    });
    const incidents = Array.from({ length: lastIndex + 1 }, (_, index) => incidentAt(index));
    const pendingBatch = [deferred<ActivityExecutionInspection>(), deferred<ActivityExecutionInspection>(), deferred<ActivityExecutionInspection>()];
    const callsByExecutionId = new Map<string, number>();
    api.getWorkflowInstance.mockResolvedValue(workflowDetails({ activities: [], incidents }));
    api.supportsActivityExecutionInspection.mockResolvedValue(true);
    api.getActivityExecutionInspection.mockImplementation((_context, workflowExecutionId: string, activityExecutionId: string) => {
      const index = Number(activityExecutionId.replace("execution-", ""));
      if (index < 50) {
        return Promise.resolve(activityInspection({ activityExecutionId, workflowExecutionId, executableNodeId: `compiled-${index}`, incidents: [incidents[index]!] }));
      }
      const callCount = (callsByExecutionId.get(activityExecutionId) ?? 0) + 1;
      callsByExecutionId.set(activityExecutionId, callCount);
      if (callCount === 1) return pendingBatch[index - 50]!.promise;
      return Promise.resolve(activityInspection({
        activityExecutionId,
        workflowExecutionId,
        executableNodeId: `compiled-${index}`,
        status: "Completed",
        incidents: [incidents[index]!]
      }));
    });

    renderWorkbench();
    await vi.waitFor(() => expect(buttonByText(container, "Load more affected activities (3)")).toBeTruthy());
    click(buttonByText(container, "Load more affected activities (3)"));
    await vi.waitFor(() => expect(api.getActivityExecutionInspection).toHaveBeenCalledTimes(53));

    for (let index = 50; index <= lastIndex; index++) {
      const row = [...container.querySelectorAll<HTMLElement>(".wf-instance-incident")]
        .find(candidate => candidate.textContent?.includes(`Failure-${index}`));
      click(buttonByText(row!, "View input data"));
      await vi.waitFor(() => expect(container.querySelector("[data-tab-id='activity']")?.getAttribute("aria-selected")).toBe("true"));
      await vi.waitFor(() => expect(container.querySelector(".wf-activity-overview-status")?.textContent).toContain("Completed"));
      if (index < lastIndex) {
        click(container.querySelector<HTMLButtonElement>("[data-tab-id='issues']"));
        await vi.waitFor(() => expect(container.querySelector("[data-tab-id='issues']")?.getAttribute("aria-selected")).toBe("true"));
      }
    }

    click(container.querySelector<HTMLButtonElement>("[data-tab-id='issues']"));
    await vi.waitFor(() => expect(buttonByText(container, "Load more affected activities (3)")).toBeUndefined());
    expect(container.textContent).not.toContain("You do not have permission to inspect 1 exact activity execution");

    pendingBatch[0]!.reject(new Error("Runtime temporarily unavailable"));
    pendingBatch[1]!.reject(Object.assign(new Error("Forbidden"), { status: 403 }));
    pendingBatch[2]!.resolve(activityInspection({
      activityExecutionId: executionId(lastIndex),
      executableNodeId: `compiled-${lastIndex}`,
      status: "Faulted",
      incidents: [incidents[lastIndex]!]
    }));
    await pendingBatch[2]!.promise;
    await new Promise(resolve => setTimeout(resolve, 0));

    expect(container.textContent).not.toContain("Some affected activities are not shown yet");
    expect(container.textContent).not.toContain("You do not have permission to inspect 1 exact activity execution");
    click(buttonByText([...container.querySelectorAll<HTMLElement>(".wf-instance-incident")]
      .find(candidate => candidate.textContent?.includes(`Failure-${lastIndex}`))!, "View input data"));
    await vi.waitFor(() => expect(container.querySelector(".wf-activity-overview-status")?.textContent).toContain("Completed"));
    const incidentCount = [...container.querySelectorAll(".wf-activity-summary-grid dt")]
      .find(label => label.textContent === "Incidents")?.nextElementSibling?.textContent;
    expect(incidentCount).toBe("1");
  });

  it("keeps the newest incident selected when exact activity lookups finish out of order", async () => {
    const firstIncident = incident({ incidentId: "incident-first", activityExecutionId: "execution-first", executableNodeId: "compiled-first", failureType: "FirstFailure", metadata: {} });
    const secondIncident = incident({ incidentId: "incident-second", activityExecutionId: "execution-second", executableNodeId: "compiled-second", failureType: "SecondFailure", metadata: {} });
    api.getWorkflowInstance.mockResolvedValue(workflowDetails({ activities: [], incidents: [firstIncident, secondIncident] }));
    api.supportsActivityExecutionInspection.mockReset().mockResolvedValueOnce(false).mockResolvedValue(true);
    const firstLookup = deferred<ActivityExecutionInspection>();
    const secondLookup = deferred<ActivityExecutionInspection>();
    api.getActivityExecutionInspection.mockImplementation((_context, _workflowExecutionId, activityExecutionId: string) =>
      activityExecutionId === "execution-first" ? firstLookup.promise : secondLookup.promise);

    renderWorkbench();
    await vi.waitFor(() => expect(container.querySelector(".wf-instance-detail-workbench")).toBeTruthy());
    const incidentRows = [...container.querySelectorAll<HTMLElement>(".wf-instance-incident")];
    expect(incidentRows).toHaveLength(2);
    click(buttonByText(incidentRows[0]!, "Show affected activity"));
    click(buttonByText(incidentRows[1]!, "Show affected activity"));
    expect(container.querySelector(".wf-instance-incident[data-selected='true']")?.textContent).toContain("SecondFailure");
    expect(container.querySelector("[data-tab-id='issues']")?.getAttribute("aria-selected")).toBe("true");
    await vi.waitFor(() => expect(api.getActivityExecutionInspection).toHaveBeenCalledTimes(2));

    secondLookup.resolve(activityInspection({
      activityExecutionId: "execution-second",
      executableNodeId: "compiled-second",
      authoredActivityId: "target-second",
      incidents: [secondIncident]
    }));
    await vi.waitFor(() => expect(container.querySelector(".wf-instance-incident[data-selected='true']")?.textContent).toContain("SecondFailure"));
    firstLookup.resolve(activityInspection({
      activityExecutionId: "execution-first",
      executableNodeId: "compiled-first",
      authoredActivityId: "target-first",
      incidents: [firstIncident]
    }));
    await vi.waitFor(() => expect(container.querySelector(".wf-instance-incident[data-selected='true']")?.textContent).toContain("SecondFailure"));
  });

  it("keeps the newest exact summary when two incidents share one activity execution", async () => {
    const olderIncident = incident({
      incidentId: "incident-older",
      activityExecutionId: "execution-shared",
      executableNodeId: "compiled-target",
      failureType: "OlderFailure",
      message: "The earlier attempt failed."
    });
    const newerIncident = incident({
      incidentId: "incident-newer",
      activityExecutionId: "execution-shared",
      executableNodeId: "compiled-target",
      failureType: "NewerFailure",
      message: "The current attempt failed."
    });
    api.getWorkflowInstance.mockResolvedValue(workflowDetails({ activities: [], incidents: [olderIncident, newerIncident] }));
    api.supportsActivityExecutionInspection.mockReset().mockResolvedValueOnce(false).mockResolvedValue(true);
    const olderLookup = deferred<ActivityExecutionInspection>();
    const newerLookup = deferred<ActivityExecutionInspection>();
    let lookupCount = 0;
    api.getActivityExecutionInspection.mockImplementation(() =>
      ++lookupCount === 1 ? olderLookup.promise : newerLookup.promise);

    renderWorkbench();
    await vi.waitFor(() => expect(container.querySelectorAll(".wf-instance-incident")).toHaveLength(2));
    const incidentRow = (message: string) => [...container.querySelectorAll<HTMLElement>(".wf-instance-incident")]
      .find(row => row.textContent?.includes(message));
    const olderAction = buttonByText(incidentRow("The earlier attempt failed.")!, "View input data");
    expect(olderAction).toBeTruthy();
    click(olderAction);
    await vi.waitFor(() => expect(api.getActivityExecutionInspection).toHaveBeenCalledTimes(1));
    const newerAction = buttonByText(incidentRow("The current attempt failed.")!, "View input data");
    expect(newerAction).toBeTruthy();
    click(newerAction);
    await vi.waitFor(() => expect(api.getActivityExecutionInspection).toHaveBeenCalledTimes(2));

    newerLookup.resolve(activityInspection({
      activityExecutionId: "execution-shared",
      status: "Completed",
      incidents: [newerIncident],
      bookmarks: [bookmarkSummary("current-1"), bookmarkSummary("current-2")]
    }));
    await vi.waitFor(() => expect(container.querySelector(".wf-activity-overview-status")?.textContent).toContain("Completed"));
    const dataTabs = container.querySelector<HTMLElement>('[role="tablist"][aria-label="Activity execution details"]')!;
    expect(dataTabs.querySelector('[data-tab-id="inputs"]')?.getAttribute("aria-selected")).toBe("true");
    click(dataTabs.querySelector<HTMLButtonElement>('[data-tab-id="overview"]'));
    const metadataValue = (label: string) => [...container.querySelectorAll<HTMLElement>(".wf-activity-meta-item")]
      .find(item => item.querySelector("dt")?.textContent === label)
      ?.querySelector(".wf-activity-meta-value")?.textContent;
    expect(metadataValue("Incidents")).toBe("1");
    expect(metadataValue("Current bookmarks")).toBe("2");

    olderLookup.resolve(activityInspection({
      activityExecutionId: "execution-shared",
      status: "Faulted",
      incidents: [olderIncident, incident({ incidentId: "incident-older-extra", activityExecutionId: "execution-shared" })],
      bookmarks: [bookmarkSummary("stale-bookmark")]
    }));
    await olderLookup.promise;
    await new Promise(resolve => setTimeout(resolve, 0));

    expect(container.querySelector(".wf-activity-overview-status")?.textContent).toContain("Completed");
    expect(metadataValue("Incidents")).toBe("1");
    expect(metadataValue("Current bookmarks")).toBe("2");
  });
});

describe("workflow run workbench definition names", () => {
  it("renders the inspector immediately with the definition id and fills the name when it arrives", async () => {
    const lookup = deferred<{ definitions: Array<{ id: string; name: string }>; page: number; pageSize: number; totalCount: number }>();
    designApi.listDefinitions.mockReturnValue(lookup.promise);

    renderWorkbench();

    await vi.waitFor(() => expect(container.querySelector(".wf-detail-header h2")?.textContent).toContain("definition-1"));
    expect(container.textContent).not.toContain("Loading workflow run...");
    expect(container.textContent).not.toContain("Loading run details...");
    expect(container.textContent).not.toContain("Order fulfillment");

    lookup.resolve({
      definitions: [{ id: "definition-1", name: "Order fulfillment" }],
      page: 1,
      pageSize: 100,
      totalCount: 1
    });

    await vi.waitFor(() => expect(container.querySelector(".wf-detail-header h2")?.textContent).toBe("Run · Order fulfillment"));
  });

  it("keeps definition and version ids on the Details row before and after the name loads", async () => {
    const lookup = deferred<{ definitions: Array<{ id: string; name: string }>; page: number; pageSize: number; totalCount: number }>();
    designApi.listDefinitions.mockReturnValue(lookup.promise);

    renderWorkbench("details");

    await vi.waitFor(() => expect(container.querySelector(".wf-instance-inspector .wf-identity-cell")).toBeTruthy());
    const definitionCell = () => container.querySelector(".wf-instance-inspector .wf-identity-cell");
    expect(definitionCell()?.querySelector("strong")?.textContent).toBe("definition-1");
    expect(definitionCell()?.querySelector("small")?.textContent).toBe("version-1");
    expect(definitionCell()?.getAttribute("title")).toBe("definition-1 (version-1)");

    lookup.resolve({
      definitions: [{ id: "definition-1", name: "Order fulfillment" }],
      page: 1,
      pageSize: 100,
      totalCount: 1
    });

    await vi.waitFor(() => expect(definitionCell()?.querySelector("strong")?.textContent).toBe("Order fulfillment"));
    expect(definitionCell()?.querySelector("small")?.textContent).toBe("definition-1 · version-1");
    expect(definitionCell()?.getAttribute("title")).toBe("Order fulfillment (definition-1 · version-1)");
  });

  it("keeps a resolved workflow name when the pinned executable is unavailable", async () => {
    api.getExecutable.mockRejectedValue(new Error("executable unavailable"));
    const lookup = deferred<{ definitions: Array<{ id: string; name: string }>; page: number; pageSize: number; totalCount: number }>();
    designApi.listDefinitions.mockReturnValue(lookup.promise);

    renderWorkbench("details");

    await vi.waitFor(() => expect(container.querySelector(".wf-instance-inspector .wf-identity-cell")).toBeTruthy());
    expect(container.textContent).toContain("pinned executable graph could not be resolved");
    expect(container.querySelector(".wf-instance-inspector .wf-identity-cell")?.querySelector("strong")?.textContent)
      .toBe("definition-1");

    lookup.resolve({
      definitions: [{ id: "definition-1", name: "Order fulfillment" }],
      page: 1,
      pageSize: 100,
      totalCount: 1
    });

    await vi.waitFor(() => expect(container.querySelector(".wf-instance-inspector .wf-identity-cell")?.querySelector("strong")?.textContent)
      .toBe("Order fulfillment"));
    expect(container.querySelector(".wf-instance-inspector .wf-identity-cell")?.querySelector("small")?.textContent)
      .toBe("definition-1 · version-1");
    expect(container.querySelector(".studio-result-state[data-tone=\"danger\"]")).toBeNull();
  });

  it("keeps the inspector ready when the optional workflow-name lookup fails", async () => {
    designApi.listDefinitions.mockRejectedValue(new Error("Design is unavailable"));
    designApi.getDefinition.mockRejectedValue(new Error("Design is unavailable"));

    renderWorkbench();

    await vi.waitFor(() => expect(container.querySelector(".wf-detail-header h2")?.textContent).toContain("definition-1"));
    expect(container.textContent).not.toContain("Loading workflow run...");
    expect(container.textContent).not.toContain("Design is unavailable");
    expect(container.querySelector(".studio-result-state[data-tone=\"danger\"]")).toBeNull();
  });
});

it.each([1440, 320])("keeps Timeline row focus and reads only event evidence when selecting a recorded event at %spx", async width => {
  observedWidth = width;
  renderWorkbench("activity", null, "timeline");
  await switchToEventsMode();
  await vi.waitFor(() => expect(container.querySelector(".wf-run-history-view .wf-history-event")).toBeTruthy());
  const row = container.querySelector<HTMLButtonElement>(".wf-run-history-view .wf-history-event")!;
  const activityReads = api.getActivityExecutionInspection.mock.calls.length;
  valueApi.getActivityExecutionValuePayload.mockClear();
  row.focus(); click(row);
  await vi.waitFor(() => expect(container.querySelector("[aria-label='History event details']")).toBeTruthy());
  expect(document.activeElement).toBe(row);
  expect(container.querySelector(".wf-run-history-view")?.hasAttribute("hidden")).toBe(false);
  expect(api.getActivityExecutionInspection).toHaveBeenCalledTimes(activityReads);
  expect(valueApi.getActivityExecutionValuePayload).not.toHaveBeenCalled();
});

it("keeps the docked timeline and diagram visible while showing selected event details", async () => {
  observedWidth = 1400;
  renderWorkbench("activity", null, "timeline");
  await switchToEventsMode();

  await vi.waitFor(() => expect(container.querySelector(".wf-run-history-view .wf-history-event")).toBeTruthy());
  const workbench = container.querySelector(".wf-instance-detail-workbench")!;
  expect(workbench.classList.contains("timeline-docked")).toBe(true);
  expect(container.querySelector(".wf-run-primary-views")).toBeNull();
  expect(container.querySelector(".wf-run-history-view")?.hasAttribute("hidden")).toBe(false);
  expect(container.querySelector(".wf-run-diagram-view")?.hasAttribute("hidden")).toBe(false);

  click(container.querySelector<HTMLButtonElement>(".wf-run-history-view .wf-history-event"));
  await vi.waitFor(() => expect(container.querySelector("[aria-label='History event details']")).toBeTruthy());
  expect(container.querySelector(".wf-run-history-view")?.hasAttribute("hidden")).toBe(false);
  expect(container.querySelector(".wf-run-diagram-view")?.hasAttribute("hidden")).toBe(false);
  expect(container.querySelector(".wf-instance-inspector")?.hasAttribute("hidden")).toBe(false);
});

it("does not load history while collapsed or in Activities mode, and loads when switching to Events", async () => {
  observedWidth = 1400;
  window.localStorage.setItem("elsa-studio-run-detail-timeline-collapsed", "true");
  renderWorkbench("issues");

  await vi.waitFor(() => expect(container.querySelector(".wf-instance-detail-workbench.timeline-collapsed")).toBeTruthy());
  expect(container.querySelector(".wf-run-history-view")?.hasAttribute("hidden")).toBe(true);
  expect(container.querySelector(".wf-run-diagram-view")?.hasAttribute("hidden")).toBe(false);
  expect(container.querySelector("button[aria-label='Show timeline panel']")).toBeTruthy();
  expect(historyApi.getWorkflowHistoryPage).not.toHaveBeenCalled();

  click(container.querySelector<HTMLButtonElement>("button[aria-label='Show timeline panel']"));
  await vi.waitFor(() => expect(container.querySelector(".wf-run-history-view .wf-activity-timeline-row")).toBeTruthy());
  expect(historyApi.getWorkflowHistoryPage).not.toHaveBeenCalled();

  await switchToEventsMode();
  await vi.waitFor(() => expect(container.querySelector(".wf-run-history-view .wf-history-event")).toBeTruthy());
  click(container.querySelector<HTMLButtonElement>("button[aria-label='Hide timeline panel']"));
  expect(container.querySelector(".wf-run-history-view")?.hasAttribute("hidden")).toBe(true);

  click(container.querySelector<HTMLButtonElement>("button[aria-label='Show timeline panel']"));
  await vi.waitFor(() => expect(container.querySelector(".wf-run-history-view .wf-history-event")).toBeTruthy());
  expect(container.querySelector(".wf-run-history-view")?.hasAttribute("hidden")).toBe(false);
});

it("expands a collapsed timeline and switches to Events when focusing an execution from its activity Events tab", async () => {
  observedWidth = 1400;
  window.localStorage.setItem("elsa-studio-run-detail-timeline-collapsed", "true");
  renderWorkbench("activity", "execution-target");

  await showActivityEventsTab();
  await vi.waitFor(() => expect(buttonByText(container, "Focus this execution in timeline")).toBeTruthy());
  click(buttonByText(container, "Focus this execution in timeline"));
  await vi.waitFor(() => expect(container.querySelector(".wf-run-history-view .wf-history-event")).toBeTruthy());
  expect(container.querySelector(".wf-instance-detail-workbench.timeline-collapsed")).toBeNull();
  expect(container.querySelector(".wf-run-history-view")?.hasAttribute("hidden")).toBe(false);
});

function buttonByText(scope: ParentNode, text: string) {
  return [...scope.querySelectorAll<HTMLButtonElement>("button")].find(button => button.textContent?.trim() === text);
}

function renderWorkbench(
  initialInspectorTab: "issues" | "details" | "timeline" | "activity" = "issues",
  initialActivityExecutionId: string | null = null,
  initialView: "diagram" | "timeline" = "diagram",
  initialHistorySearch = "",
  options?: { context?: StudioEndpointContext; workflowExecutionId?: string }
) {
  flushSync(() => root.render(<WorkflowInstanceDetailsWorkbench
    context={options?.context ?? ({} as StudioEndpointContext)}
    ai={{ promptActions: { list: () => [] } } as unknown as StudioWeaverRegistry}
    workflowExecutionId={options?.workflowExecutionId ?? "run-1"}
    initialActivityExecutionId={initialActivityExecutionId}
    initialHistoryLocation={{ ...readRunHistoryLocation(initialHistorySearch), view: initialView }}
    initialInspectorTab={initialInspectorTab}
    navigate={() => {}}
  />));
}

function click(button: HTMLElement | undefined | null) {
  flushSync(() => button?.click());
}

async function showActivityData() {
  await vi.waitFor(() => expect(container.querySelector("[data-tab-id='overview']")).toBeTruthy());
  if (container.querySelector("[data-tab-id='overview']")?.getAttribute("aria-selected") !== "true") {
    click(container.querySelector<HTMLButtonElement>("[data-tab-id='overview']"));
  }
  await vi.waitFor(() => expect(container.querySelector("[data-tab-id='overview']")?.getAttribute("aria-selected")).toBe("true"));
}

async function showActivityEventsTab() {
  await vi.waitFor(() => expect(container.querySelector("[data-tab-id='events']")).toBeTruthy());
  click(container.querySelector<HTMLButtonElement>("[data-tab-id='events']"));
  await vi.waitFor(() => expect(container.querySelector("[data-tab-id='events']")?.getAttribute("aria-selected")).toBe("true"));
}

async function switchToEventsMode() {
  await vi.waitFor(() => expect(container.querySelector("[aria-label='Timeline view']")).toBeTruthy());
  const eventsButton = buttonByText(container.querySelector("[aria-label='Timeline view']")!, "Events");
  click(eventsButton);
  await vi.waitFor(() => expect(eventsButton?.getAttribute("aria-pressed")).toBe("true"));
}

async function openPlayback() {
  await vi.waitFor(() => expect(container.querySelector("button[aria-label='Playback']")).toBeTruthy());
  click(container.querySelector<HTMLButtonElement>("button[aria-label='Playback']"));
  await vi.waitFor(() => expect(container.querySelector("[aria-label='Activity playback']")).toBeTruthy());
}

function deferred<T>() {
  let resolve!: (value: T) => void;
  let reject!: (reason?: unknown) => void;
  const promise = new Promise<T>((done, fail) => {
    resolve = done;
    reject = fail;
  });
  return { promise, resolve, reject };
}

function workflowDetails({ activities = [activityExecution()], incidents = [incident()] }: {
  activities?: ActivityExecutionStateSummary[];
  incidents?: IncidentStateSummary[];
} = {}): WorkflowInstanceDetails {
  const instance: WorkflowInstanceSummary = {
    workflowExecutionId: "run-1",
    artifactId: "artifact-1",
    artifactVersion: "1.0.0",
    artifactHash: "sha256:1",
    definitionId: "definition-1",
    definitionVersionId: "version-1",
    sourceReferenceId: "reference-1",
    status: "Faulted",
    createdAt: "2026-10-01T12:00:00Z",
    startedAt: "2026-10-01T12:00:00Z",
    completedAt: null,
    activityCount: activities.length,
    incidentCount: incidents.length
  };
  return { instance, activities, incidents };
}

function activityExecution(): ActivityExecutionStateSummary {
  return {
    activityExecutionId: "execution-target",
    workflowExecutionId: "run-1",
    executableNodeId: "compiled-target",
    authoredActivityId: "target-node",
    activityType: writeLine.activityTypeKey,
    activityTypeVersion: writeLine.version,
    status: "Faulted",
    scheduledAt: "2026-10-01T12:00:00Z",
    bookmarkIds: [],
    incidentCount: 1,
    incidentIds: ["incident-target"],
    faultCount: 1,
    aggregateFaultCount: 0,
    metadata: {}
  };
}

function incident(overrides: Partial<IncidentStateSummary> = {}): IncidentStateSummary {
  return {
    incidentId: "incident-target",
    workflowExecutionId: "run-1",
    activityExecutionId: "execution-target",
    executableNodeId: "compiled-target",
    severity: "Error",
    status: "Open",
    resolutionOutcome: null,
    failureType: "ActivityInputFailed",
    message: "The Text input failed.",
    createdAt: "2026-10-01T12:00:00Z",
    isBlocking: true,
    metadata: { "runtime.inputKey": "text" },
    ...overrides
  };
}

function executable(): WorkflowExecutableDetails {
  const target: WorkflowExecutableNode = {
    executableNodeId: "compiled-target",
    authoredActivityId: "target-node",
    activityType: writeLine.activityTypeKey,
    activityTypeVersion: writeLine.version,
    inputBindings: [{ inputName: "Text", inputKey: "text", source: "Literal", literalValue: "hello" }],
    childSlots: []
  };
  const nestedSequence: WorkflowExecutableNode = {
    executableNodeId: "compiled-nested-sequence",
    authoredActivityId: "nested-sequence",
    activityType: sequenceActivity.activityTypeKey,
    activityTypeVersion: sequenceActivity.version,
    structureKind: "elsa.sequence.structure",
    inputBindings: [],
    childSlots: [{ name: "Sequence.Activities", activities: [target] }]
  };
  const rootActivity: WorkflowExecutableNode = {
    executableNodeId: "compiled-root-sequence",
    authoredActivityId: "root-sequence",
    activityType: sequenceActivity.activityTypeKey,
    activityTypeVersion: sequenceActivity.version,
    structureKind: "elsa.sequence.structure",
    inputBindings: [],
    childSlots: [{ name: "Sequence.Activities", activities: [nestedSequence] }]
  };
  return {
    artifactId: "artifact-1",
    artifactHash: "sha256:1",
    createdAt: "2026-10-01T12:00:00Z",
    rootActivityType: sequenceActivity.activityTypeKey,
    rootActivityVersion: sequenceActivity.version,
    nodeCount: 3,
    resumeTargetCount: 0,
    rootActivity,
    chosenReference: { sourceReferenceId: "reference-1", selection: "requested", layout: [] },
    references: []
  };
}

function flowchartExecutable(): WorkflowExecutableDetails {
  const pinned = executable();
  return {
    ...pinned,
    rootActivityType: flowchartActivity.activityTypeKey,
    rootActivityVersion: flowchartActivity.version,
    rootActivity: {
      ...pinned.rootActivity,
      activityType: flowchartActivity.activityTypeKey,
      activityTypeVersion: flowchartActivity.version,
      structureKind: "elsa.flowchart.structure",
      childSlots: [{ name: "Flowchart.Activities", activities: pinned.rootActivity.childSlots[0]!.activities }]
    }
  };
}

function bpmnExecutable(): WorkflowExecutableDetails {
  const target: WorkflowExecutableNode = {
    executableNodeId: "compiled-target",
    authoredActivityId: "target-node",
    activityType: writeLine.activityTypeKey,
    activityTypeVersion: writeLine.version,
    inputBindings: [],
    childSlots: []
  };
  const rootActivity: WorkflowExecutableNode = {
    ...target,
    executableNodeId: "compiled-bpmn",
    authoredActivityId: "bpmn-root",
    activityType: bpmnActivity.activityTypeKey,
    activityTypeVersion: bpmnActivity.version,
    structureKind: "elsa.bpmn.structure",
    childSlots: [{ name: "Bpmn.Activities", activities: [target] }],
    bpmnStructure: {
      elements: [
        { elementId: "bpmn-start", elementType: "startEvent" },
        { elementId: "bpmn-task", elementType: "task", childNodeId: target.executableNodeId },
        { elementId: "bpmn-end", elementType: "endEvent" }
      ],
      sequenceFlows: [
        { flowId: "start-task", sourceRef: "bpmn-start", targetRef: "bpmn-task" },
        { flowId: "task-end", sourceRef: "bpmn-task", targetRef: "bpmn-end" }
      ]
    }
  };
  return {
    ...executable(),
    rootActivityType: bpmnActivity.activityTypeKey,
    rootActivityVersion: bpmnActivity.version,
    nodeCount: 2,
    rootActivity
  };
}

function activityInspection(overrides: Partial<ActivityExecutionInspection> = {}): ActivityExecutionInspection {
  return {
    activityExecutionId: "execution-target",
    workflowExecutionId: "run-1",
    executableNodeId: "compiled-target",
    authoredActivityId: "target-node",
    activityType: writeLine.activityTypeKey,
    activityTypeVersion: writeLine.version,
    status: "Faulted",
    executionSequence: 1,
    scheduledAt: "2026-10-01T12:00:00Z",
    provenance: {} as ActivityExecutionInspection["provenance"],
    outcomeNames: [],
    bookmarks: [],
    incidents: [incident()],
    valueSnapshots: [],
    metadata: {},
    ...overrides
  };
}

function bookmarkSummary(bookmarkId: string): ActivityExecutionInspection["bookmarks"][number] {
  return {
    bookmarkId,
    resumeTargetId: "target",
    stimulusType: "timer",
    stimulusHash: "sha256:timer",
    createdAt: "2026-10-01T12:00:00Z",
    metadata: {}
  };
}


it("shows the short flowchart cause while retaining the original technical message", () => {
  const message = "Flowchart faulted because child node 'review-purchase' faulted: a faulted child cannot complete, so its execution path — and any downstream join that requires it — can no longer proceed.";
  const row = incident({ failureType: "ActivityFaulted", message });
  expect(getIncidentRootCause(row)).toBe("Activity 'review-purchase' failed. Review its incident to correct the cause.");
  expect(row.message).toBe(message);
  expect(getIncidentRootCause(incident({ message: "Other failure", metadata: { "runtime.faultInnerMessage": "Select a task assignee or a group." } }))).toBe("Select a task assignee or a group.");
});

it("shows workflow outputs in run details while preserving payload format and redaction", async () => {
  api.getWorkflowInstance.mockResolvedValue({ ...workflowDetails(), outputs: {
    ReviewData: { value: { kind: "object", properties: [{ name: "Note", value: { kind: "string", preview: "Approved" } }] }, captureMode: "DiagnosticSnapshot", isRedacted: false, capturedAt: "2026-11-04T10:00:00Z" },
    Payload: { value: { kind: "object", Note: "Raw payload" }, captureMode: "Payload", isRedacted: false, capturedAt: "2026-11-04T10:00:00Z" },
    Secret: { value: "must-never-render", isRedacted: true, redactionReason: "Hidden by policy", capturedAt: "2026-11-04T10:00:00Z" }
  } });
  renderWorkbench("details");
  await vi.waitFor(() => expect(container.querySelector('[aria-label="Workflow outputs"]')?.textContent).toContain("Approved"));
  const outputs = container.querySelector('[aria-label="Workflow outputs"]')!;
  expect(outputs.textContent).toContain("ReviewData"); expect(outputs.textContent).toContain("Note");
  expect(outputs.textContent).toContain('"kind": "object"'); expect(outputs.textContent).toContain("Raw payload");
  expect(outputs.textContent).toContain("Hidden by policy"); expect(outputs.textContent).not.toContain("must-never-render");
});

// Spec 1266: a kernel host has no variable lifecycle reads, but its run details carry each variable's current value.
it("shows the current variable values in a Variables tab, with redacted, null and empty values told apart", async () => {
  api.getWorkflowInstance.mockResolvedValue({ ...workflowDetails(), variables: [
    { key: "total", name: "Total", value: 15, presence: "present", isRedacted: false },
    { key: "note", name: "Note", value: null, presence: "null", isRedacted: false },
    { key: "later", name: "Later", presence: "absent", isRedacted: false },
    { key: "token", name: "Token", isRedacted: true, redactionReason: "The variable is sensitive." }
  ] });
  renderWorkbench("details");
  const variablesTab = () => [...container.querySelectorAll<HTMLElement>("[aria-label='Run details tabs'] [role='tab']")]
    .find(tab => tab.textContent === "Variables");
  await vi.waitFor(() => expect(variablesTab()).toBeTruthy());
  click(variablesTab());
  await vi.waitFor(() => expect(container.querySelector("[aria-label='Current variable values']")).toBeTruthy());
  const rows = [...container.querySelectorAll<HTMLElement>("[aria-label='Current variable values'] [role='listitem']")].map(row => row.textContent);
  expect(rows).toEqual(["Total15", "Notenull", "LaterNo value", "TokenHidden: The variable is sensitive."]);
});

it("has no Variables tab when the host reads neither current values nor the variable lifecycle", async () => {
  api.getWorkflowInstance.mockResolvedValue(workflowDetails());
  renderWorkbench("details");
  await vi.waitFor(() => expect(container.querySelector('[aria-label="Workflow outputs"]')).toBeTruthy());
  await vi.waitFor(() => expect([...container.querySelectorAll("[aria-label='Run details tabs'] [role='tab']")].map(tab => tab.textContent))
    .not.toContain("Variables"));
});

it.each([undefined, {}])("distinguishes unavailable workflow output evidence from no captured outputs (%s)", async outputs => {
  api.getWorkflowInstance.mockResolvedValue({ ...workflowDetails(), outputs });
  renderWorkbench("details");
  await vi.waitFor(() => expect(container.querySelector('[aria-label="Workflow outputs"]')?.textContent).toContain(outputs ? "No workflow outputs have been captured." : "Workflow output inspection is unavailable on this host."));
});

it.each(["chooser", "arrow", "ambiguous", "denied401", "denied403", "missing404", "failed", "disposed"])("preserves exact scope evidence and deliberate focus during %s navigation", async mode => {
  api.supportsActivityExecutionBrowsing.mockResolvedValue(true);
  const make = (id: string, node: string, authored: string, parent: string | null) => ({ ...activityExecution(), activityExecutionId: id,
    executableNodeId: node, authoredActivityId: authored, status: "Completed", incidentCount: 0, incidentIds: [],
    parentActivityExecutionId: parent, provenance: { parentActivityExecutionId: parent }, executionSequence: 1 });
  const rows = [make("root", "compiled-root-sequence", "root-sequence", null),
    make("scope4", "compiled-nested-sequence", "nested-sequence", "root"), make("scope5", "compiled-nested-sequence", "nested-sequence", "root"),
    make("write4", "compiled-target", "target-node", "scope4"), make("write5", "compiled-target", "target-node", "scope5")];
  if (mode === "ambiguous") rows.push(make("write5b", "compiled-target", "target-node", "scope5"));
  api.getWorkflowInstance.mockResolvedValue(workflowDetails({ activities: rows, incidents: [] }));
  let pending = deferred<ActivityExecutionInspection>();
  const pendingChild = deferred<ActivityExecutionBrowsePage>();
  let delay = false;
  api.getActivityExecutionInspection.mockImplementation(async (_context, _run, id: string) => {
    if (delay && id === "scope5") return pending.promise;
    const row = rows.find(item => item.activityExecutionId === id)!;
    return activityInspection({ ...row, outcomeNames: [], incidents: [], provenance: row.provenance as ActivityExecutionInspection["provenance"] });
  });
  const initialScopePage = mode === "ambiguous" ? deferred<void>() : null;
  api.browseActivityExecutions.mockImplementation(async (_context, _run, request) => {
    if (mode === "disposed" && request.ancestorActivityExecutionId === "scope5" && request.limit === 1) return pendingChild.promise;
    if (initialScopePage && request.executableNodeId === "compiled-nested-sequence") await initialScopePage.promise;
    const matches = rows.filter(item => (!request.executableNodeId || item.executableNodeId === request.executableNodeId) &&
      (!request.parentActivityExecutionId || item.parentActivityExecutionId === request.parentActivityExecutionId) &&
      (!request.ancestorActivityExecutionId || item.parentActivityExecutionId === request.ancestorActivityExecutionId));
    const entries = matches.map((execution, index) => ({ execution, position: index + 1,
      previousActivityExecutionId: matches[index - 1]?.activityExecutionId ?? null, nextActivityExecutionId: matches[index + 1]?.activityExecutionId ?? null }));
    return { items: request.limit === 1 ? entries.slice(-1) : entries, totalCount: entries.length, previousCursor: null, nextCursor: null };
  });
  renderWorkbench("activity", "write4");
  await vi.waitFor(() => expect(container.querySelector(".wf-activity-overview")).toBeTruthy());
  if (initialScopePage) {
    // The scope occurrence chooser stays hidden while its initial page is pending so singletons never flash.
    await vi.waitFor(() => expect(api.browseActivityExecutions).toHaveBeenCalledWith(
      expect.anything(), "run-1", expect.objectContaining({ executableNodeId: "compiled-nested-sequence" }), expect.any(AbortSignal)
    ));
    expect(container.querySelector(".wf-execution-scope-occurrence .wf-execution-choice")).toBeNull();
    initialScopePage.resolve();
  }
  await vi.waitFor(() => expect(container.querySelector(".wf-execution-scope-occurrence .wf-execution-choice")).toBeTruthy());
  await vi.waitFor(() => expect(container.querySelector<HTMLButtonElement>(".wf-execution-scope-occurrence [aria-label^='Next occurrence of ']")?.disabled).toBe(false));
  await showActivityData();
  const overview = container.querySelector(".wf-activity-overview")!;
  const details = container.querySelector<HTMLDetailsElement>(".wf-activity-execution-details")!;
  details.open = true;
  delay = mode !== "disposed";
  const chooser = container.querySelector<HTMLButtonElement>(".wf-execution-scope-occurrence .wf-execution-choice")!;
  let control: HTMLButtonElement;
  if (mode === "chooser") {
    click(chooser);
    control = chooser;
    const row = [...container.querySelectorAll<HTMLButtonElement>(".wf-execution-scope-occurrence .wf-execution-list button")].find(item => item.textContent?.startsWith("Execution 2"))!;
    row.focus(); click(row);
  } else {
    control = container.querySelector<HTMLButtonElement>(".wf-execution-scope-occurrence [aria-label^='Next occurrence of ']")!;
    control.focus(); click(control);
  }
  await vi.waitFor(() => expect(container.textContent).toContain("previous scope"));
  expect(control.isConnected).toBe(true);
  expect(document.activeElement).toBe(control);
  expect(overview.isConnected).toBe(true);
  expect(details.open).toBe(true);
  expect(window.location.search).toContain("write4");
  if (mode === "disposed") {
    await vi.waitFor(() => expect(api.browseActivityExecutions.mock.calls.some(([, , request]) =>
      request.ancestorActivityExecutionId === "scope5" && request.limit === 1)).toBe(true));
    const childRequest = api.browseActivityExecutions.mock.calls.find(([, , request]) =>
      request.ancestorActivityExecutionId === "scope5" && request.limit === 1)!;
    flushSync(() => root.unmount());
    root = createRoot(container);
    expect(childRequest[3]?.aborted).toBe(true);
    const inspectionCalls = api.getActivityExecutionInspection.mock.calls.length;
    const browseCalls = api.browseActivityExecutions.mock.calls.length;
    const payloadCalls = valueApi.getActivityExecutionValuePayload.mock.calls.length;
    pendingChild.resolve({ items: [{ execution: rows[4], position: 1, previousActivityExecutionId: null, nextActivityExecutionId: null }], totalCount: 1, previousCursor: null, nextCursor: null });
    await pendingChild.promise;
    // The production React bundle has no act; settle the detached navigation's lazy import before checking calls.
    await vi.dynamicImportSettled();
    expect(api.getActivityExecutionInspection).toHaveBeenCalledTimes(inspectionCalls);
    expect(api.browseActivityExecutions).toHaveBeenCalledTimes(browseCalls);
    expect(valueApi.getActivityExecutionValuePayload).toHaveBeenCalledTimes(payloadCalls);
    return;
  }
  if (mode === "failed" || /^(denied|missing)/.test(mode)) {
    const denied = mode !== "failed";
    delay = false;
    pending.reject(denied ? { status: Number(mode.slice(-3)) } : new Error("offline"));
    await vi.waitFor(() => expect(container.textContent).toContain(denied ? "This execution scope is unavailable" : "could not be loaded"));
    expect(overview.isConnected).toBe(!denied);
    expect(container.querySelector(".wf-activity-overview") !== null).toBe(!denied);
    pending = deferred<ActivityExecutionInspection>();
    delay = true;
    click([...container.querySelectorAll<HTMLButtonElement>("button")].find(button => button.textContent === "Retry execution scope"));
    await vi.waitFor(() => expect(container.textContent).toContain(denied ? "Resolving execution scope" : "previous scope"));
    expect(container.querySelector(".wf-activity-overview") !== null).toBe(!denied);
    delay = false;
    pending.resolve(activityInspection({ ...rows[2], outcomeNames: [], incidents: [], provenance: rows[2].provenance as ActivityExecutionInspection["provenance"] }));
    await vi.waitFor(() => expect(window.location.search).toContain("write5"));
    await vi.waitFor(() => expect(container.querySelector(".wf-activity-overview")).toBeTruthy());
    return;
  }
  pending.resolve(activityInspection({ ...rows[2], outcomeNames: [], incidents: [], provenance: rows[2].provenance as ActivityExecutionInspection["provenance"] }));
  delay = false;
  if (mode === "ambiguous") {
    await vi.waitFor(() => expect(container.textContent).toContain("Choose a recorded execution"));
    expect(window.location.search).not.toContain("write5");
    expect(container.querySelector(".wf-instance-inspector .wf-execution-choice")?.textContent).toContain("2 recorded executions");
  } else {
    await vi.waitFor(() => expect(window.location.search).toContain("write5"));
    expect(overview.isConnected).toBe(true);
    expect(details.open).toBe(true);
    if (mode === "chooser") await vi.waitFor(() => expect(document.activeElement).toBe(chooser));
  }
});

it("completes own-scope occurrence navigation", async () => {
  api.supportsActivityExecutionBrowsing.mockResolvedValue(true);
  const make = (id: string, node: string, authored: string, parent: string | null) => ({ ...activityExecution(), activityExecutionId: id,
    executableNodeId: node, authoredActivityId: authored, status: "Completed", incidentCount: 0, incidentIds: [],
    parentActivityExecutionId: parent, provenance: { parentActivityExecutionId: parent }, executionSequence: 1 });
  const rows = [make("root", "compiled-root-sequence", "root-sequence", null),
    make("scope4", "compiled-nested-sequence", "nested-sequence", "root"), make("scope5", "compiled-nested-sequence", "nested-sequence", "root"),
    make("write4", "compiled-target", "target-node", "scope4"), make("write5", "compiled-target", "target-node", "scope5")];
  api.getWorkflowInstance.mockResolvedValue(workflowDetails({ activities: rows, incidents: [] }));
  api.getActivityExecutionInspection.mockImplementation(async (_context, _run, id: string) => {
    const row = rows.find(item => item.activityExecutionId === id)!;
    return activityInspection({ ...row, outcomeNames: [], incidents: [], provenance: row.provenance as ActivityExecutionInspection["provenance"] });
  });
  api.browseActivityExecutions.mockImplementation(async (_context, _run, request) => {
    const matches = rows.filter(item => (!request.executableNodeId || item.executableNodeId === request.executableNodeId) &&
      (!request.parentActivityExecutionId || item.parentActivityExecutionId === request.parentActivityExecutionId) &&
      (!request.ancestorActivityExecutionId || item.parentActivityExecutionId === request.ancestorActivityExecutionId));
    const entries = matches.map((execution, index) => ({ execution, position: index + 1,
      previousActivityExecutionId: matches[index - 1]?.activityExecutionId ?? null, nextActivityExecutionId: matches[index + 1]?.activityExecutionId ?? null }));
    return { items: request.limit === 1 ? entries.slice(-1) : entries, totalCount: entries.length, previousCursor: null, nextCursor: null };
  });
  renderWorkbench("activity", "write4");
  await vi.waitFor(() => expect(container.querySelector(".wf-execution-scope-occurrence .wf-execution-choice")).toBeTruthy());
  click([...container.querySelectorAll<HTMLButtonElement>(".wf-execution-scope > button")].at(-1));
  await vi.waitFor(() => expect(window.location.search).toContain("scope4"));
  await vi.waitFor(() => expect(container.querySelector<HTMLButtonElement>(".wf-execution-scope-occurrence [aria-label^='Next occurrence of ']")?.disabled).toBe(false));
  click(container.querySelector<HTMLButtonElement>(".wf-execution-scope-occurrence [aria-label^='Next occurrence of ']"));
  await vi.waitFor(() => expect(window.location.search).toContain("scope5"));
  await new Promise(resolve=>setTimeout(resolve,50));
  expect(container.textContent).not.toContain("This execution scope is unavailable");
  expect(container.querySelector(".wf-activity-overview")).toBeTruthy();
});


it.each(["empty", "mismatched"])("does not revive an unavailable prepared child during a delayed refresh (%s page)", async result => {
  api.supportsActivityExecutionBrowsing.mockResolvedValue(true);
  const make = (id: string, node: string, authored: string, parent: string | null) => ({ ...activityExecution(), activityExecutionId: id,
    executableNodeId: node, authoredActivityId: authored, status: "Completed", incidentCount: 0, incidentIds: [],
    parentActivityExecutionId: parent, provenance: { parentActivityExecutionId: parent }, executionSequence: 1 });
  const rows = [make("root", "compiled-root-sequence", "root-sequence", null),
    make("scope4", "compiled-nested-sequence", "nested-sequence", "root"), make("scope5", "compiled-nested-sequence", "nested-sequence", "root"),
    make("write4", "compiled-target", "target-node", "scope4"), make("write5", "compiled-target", "target-node", "scope5")];
  api.getWorkflowInstance.mockResolvedValue(workflowDetails({ activities: rows, incidents: [] }));
  api.getActivityExecutionInspection.mockImplementation(async (_context, _run, id: string) => {
    const row = rows.find(item => item.activityExecutionId === id)!;
    return activityInspection({ ...row, outcomeNames: [], incidents: [], provenance: row.provenance as ActivityExecutionInspection["provenance"],
      valueSnapshots: id === "write5" ? [{ evidenceId: "prepared-output", name: "Prepared output", subject: "ActivityOutput",
        captureMode: "DiagnosticSnapshot", captureState: "diagnosticSnapshotCaptured", state: "captured",
        type: { kind: "alias", id: "String", schema: null }, capturedAt: "2026-10-01T12:00:00Z", payload: null, snapshot: null,
        captureReason: "Diagnostic snapshot captured.", isSensitive: false, accessState: "resolutionAvailable", metadata: {} }] : [] });
  });
  valueApi.getActivityExecutionValuePayload.mockResolvedValue({ evidenceId: "prepared-output", captureMode: "DiagnosticSnapshot",
    payload: { kind: "string", preview: "PREPARED_CHILD_VALUE" } });
  const pending = deferred<ActivityExecutionBrowsePage>();
  let phase: "available" | "unavailable" | "pending" = "available";
  const pageFor = (request: { executableNodeId?: string; parentActivityExecutionId?: string; ancestorActivityExecutionId?: string; limit?: number }) => {
    const matches = rows.filter(item => (!request.executableNodeId || item.executableNodeId === request.executableNodeId) &&
      (!request.parentActivityExecutionId || item.parentActivityExecutionId === request.parentActivityExecutionId) &&
      (!request.ancestorActivityExecutionId || item.parentActivityExecutionId === request.ancestorActivityExecutionId));
    const entries = matches.map((execution, index) => ({ execution, position: index + 1,
      previousActivityExecutionId: matches[index - 1]?.activityExecutionId ?? null, nextActivityExecutionId: matches[index + 1]?.activityExecutionId ?? null }));
    return { items: request.limit === 1 ? entries.slice(-1) : entries, totalCount: entries.length, previousCursor: null, nextCursor: null };
  };
  const childAnchor = (request: { executableNodeId?: string; anchorActivityExecutionId?: string; ancestorActivityExecutionId?: string }) =>
    request.executableNodeId === "compiled-target" && request.ancestorActivityExecutionId === "scope5" && request.anchorActivityExecutionId === "write5";
  api.browseActivityExecutions.mockImplementation(async (_context, _run, request) => {
    if (childAnchor(request) && phase === "pending") return pending.promise;
    if (childAnchor(request) && phase === "unavailable") return {
      items: result === "empty" ? [] : [{ execution: rows[3], position: 1 }],
      totalCount: result === "empty" ? 0 : 1, previousCursor: null, nextCursor: null
    };
    return pageFor(request);
  });
  renderWorkbench("activity", "write4");
  await vi.waitFor(() => expect(container.querySelector<HTMLButtonElement>(".wf-execution-scope-occurrence [aria-label^='Next occurrence of ']")?.disabled).toBe(false));
  click(container.querySelector<HTMLButtonElement>(".wf-execution-scope-occurrence [aria-label^='Next occurrence of ']"));
  await vi.waitFor(() => expect(window.location.search).toContain("write5"));
  await showActivityData();
  await vi.waitFor(() => expect(container.textContent).toContain("PREPARED_CHILD_VALUE"));

  phase = "unavailable";
  click(container.querySelector<HTMLButtonElement>('button[aria-label="Refresh execution"]')!);
  await vi.waitFor(() => expect(container.querySelector(".wf-activity-overview")).toBeNull());
  expect(container.textContent).not.toContain("PREPARED_CHILD_VALUE");
  expect(container.textContent).not.toContain("This execution scope is unavailable");

  phase = "pending";
  const beforeRefresh = api.browseActivityExecutions.mock.calls.length;
  click(container.querySelector<HTMLButtonElement>('button[aria-label="Refresh execution"]')!);
  await vi.waitFor(() => expect(api.browseActivityExecutions.mock.calls.slice(beforeRefresh).some(call => childAnchor(call[2]))).toBe(true));
  expect(container.querySelector(".wf-activity-overview")).toBeNull();
  expect(container.textContent).not.toContain("PREPARED_CHILD_VALUE");
  expect(window.location.search).toContain("write5");
  expect(container.textContent).not.toContain("This execution scope is unavailable");

  // Only a new matching authoritative page may restore the selected child.
  pending.resolve(pageFor({ executableNodeId: "compiled-target", ancestorActivityExecutionId: "scope5" }));
  await vi.waitFor(() => expect(container.querySelector(".wf-activity-overview")).toBeTruthy());
  await showActivityData();
  await vi.waitFor(() => expect(container.textContent).toContain("PREPARED_CHILD_VALUE"));
});


function enableRecordedPlayback() {
  const rows = [0, 1, 2].map(index => ({ ...activityExecution(), activityExecutionId: `playback-execution-${index}`,
    status: "Completed", incidentCount: 0, incidentIds: [], parentActivityExecutionId: null }));
  api.getWorkflowInstance.mockResolvedValue(workflowDetails({ activities: rows, incidents: [] }));
  api.supportsActivityExecutionBrowsing.mockResolvedValue(true);
  api.getActivityExecutionInspection.mockImplementation(async (_context, _run, id: string) => activityInspection({
    ...rows.find(row => row.activityExecutionId === id)!, outcomeNames: [], provenance: { parentActivityExecutionId: null } as ActivityExecutionInspection["provenance"], incidents: [], valueSnapshots: [] }));
  api.browseActivityExecutions.mockImplementation(async () => ({ items: rows.map((execution, index) => ({ execution, position: index + 1,
    previousActivityExecutionId: rows[index - 1]?.activityExecutionId ?? null, nextActivityExecutionId: rows[index + 1]?.activityExecutionId ?? null })),
    totalCount: rows.length, previousCursor: null, nextCursor: null }));
  const readPage = (_context: unknown, _run: string, request: { position?: string; anchorActivityExecutionId?: string } = {}) => {
    const selected = request.position !== undefined ? Number(request.position) : request.anchorActivityExecutionId ? rows.findIndex(row => row.activityExecutionId === request.anchorActivityExecutionId) : 0;
    return { state: "available", reason: null, sequenceToken: "fixture-frozen-window", upperSequence: "3", retainedAfterSequence: "0", totalCount: "3",
      selectedPosition: String(selected), readAt: "2026-11-14T06:00:00Z", hasNewerHistory: false,
      coverage: { ...historyCoverage, firstSequence: "1", lastSequence: "3", settledSequence: "3", purgedThroughSequence: "0" },
      items: rows.map((row, index) => ({ workflowExecutionId: "run-1", activityExecutionId: row.activityExecutionId,
        historyEventId: `event-${row.activityExecutionId}`, position: String(index), sequence: String(index + 1), observationKind: "ActivityCompleted",
        executableNodeId: row.executableNodeId, occurredAt: "2026-11-14T06:00:00Z", recordedAt: "2026-11-14T06:00:01Z",
        previousActivityExecutionId: rows[index - 1]?.activityExecutionId ?? null, nextActivityExecutionId: rows[index + 1]?.activityExecutionId ?? null })) };
  };
  playbackApi.readActivityPlayback.mockImplementation(async (...args: Parameters<typeof readPage>) => readPage(...args));
  return { rows, readPage };
}

it.each(["pointerdown", "keydown", "wheel"] as const)("preserves independent exact ancestry when %s pauses initial playback preparation", async interaction => {
  const { rows, readPage } = enableRecordedPlayback();
  // The run summary must agree with the recorded provenance: a root summary (parent null) is resolved
  // from known ancestry without an exact ancestry read.
  api.getWorkflowInstance.mockResolvedValue(workflowDetails({ activities: [{ ...rows[0], parentActivityExecutionId: "slow-parent" }, ...rows.slice(1)], incidents: [] }));
  const occurrences = deferred<ReturnType<typeof readPage>>();
  playbackApi.readActivityPlayback.mockReturnValueOnce(occurrences.promise);
  const ancestry = deferred<ActivityExecutionInspection>();
  const preparation = deferred<unknown>();
  historyApi.getWorkflowHistoryEvent.mockReturnValue(preparation.promise);
  api.getActivityExecutionInspection.mockImplementation(async (_context, _run, id: string) => id === "slow-parent" ? ancestry.promise
    : activityInspection({ ...rows[0], outcomeNames: [], provenance: { parentActivityExecutionId: "slow-parent" } as ActivityExecutionInspection["provenance"] }));
  api.browseActivityExecutions.mockImplementation(async (_context, _run, request: { anchorActivityExecutionId?: string }) => ({
    items: [{ execution: request.anchorActivityExecutionId === "slow-parent" ? { ...rows[0], activityExecutionId: "slow-parent" } : rows[0], position: 1 }],
    totalCount: 1, previousCursor: null, nextCursor: null
  }));
  renderWorkbench("timeline", rows[0].activityExecutionId, "timeline");
  await openPlayback();
  await vi.waitFor(() => expect(api.getActivityExecutionInspection.mock.calls.some(call => call[2] === "slow-parent")).toBe(true));
  expect(container.textContent).toContain("Resolving execution scope");
  const request = playbackApi.readActivityPlayback.mock.calls[0];
  occurrences.resolve(readPage(request[0], request[1], request[2]));
  await vi.waitFor(() => expect(historyApi.getWorkflowHistoryEvent).toHaveBeenCalled());
  const activeTab = container.querySelector<HTMLButtonElement>("[data-tab-id='activity']")!;
  expect(activeTab.getAttribute("aria-selected")).toBe("true");
  flushSync(() => activeTab.dispatchEvent(interaction === "keydown"
    ? new KeyboardEvent(interaction, { key: "Enter", bubbles: true })
    : interaction === "wheel" ? new WheelEvent(interaction, { deltaY: 1, bubbles: true })
      : new Event(interaction, { bubbles: true })));
  click(activeTab);
  expect(historyApi.getWorkflowHistoryEvent.mock.calls.at(-1)?.[3]?.aborted).toBe(true);
  expect(api.getActivityExecutionInspection.mock.calls.find(call => call[2] === "slow-parent")?.[3]?.aborted).toBe(false);
  ancestry.resolve(activityInspection({ ...rows[0], outcomeNames: [], activityExecutionId: "slow-parent", provenance: {} as ActivityExecutionInspection["provenance"] }));
  await vi.waitFor(() => expect(container.querySelector(".wf-activity-overview")).toBeTruthy());
  expect(container.textContent).not.toContain("Resolving execution scope");
  expect(buttonByText(container, "Retry execution scope")).toBeFalsy();
  preparation.resolve({ event: historyEvent(1, { activityExecutionId: rows[0].activityExecutionId }) });
});

it("keeps the chosen Diagram canvas visible when advancing playback on a phone", async () => {
  observedWidth = 320;
  const { rows } = enableRecordedPlayback(); renderWorkbench("activity", rows[0].activityExecutionId, "timeline");
  await openPlayback();
  await vi.waitFor(() => expect(container.querySelector("[aria-label='Activity playback']")?.textContent).toContain("Step 1 of 3"));
  click(buttonByText(container, "Diagram"));
  await vi.waitFor(() => expect(container.querySelector(".run-layout-narrow.narrow-canvas-view")).toBeTruthy());
  click(buttonByText(container.querySelector(".wf-playback-transport")!, "Next"));
  await vi.waitFor(() => expect(container.querySelector("[aria-label='Activity playback']")?.textContent).toContain("Step 2 of 3"));
  expect(buttonByText(container, "Diagram")?.getAttribute("aria-selected")).toBe("true");
  expect(container.querySelector(".run-layout-narrow.narrow-canvas-view")).toBeTruthy();
  expect(container.querySelector(".narrow-inspector-view")).toBeNull();
});

it("keeps the user's Issues tab when playback is initially admitted at the existing exact occurrence", async () => {
  const { rows } = enableRecordedPlayback(); renderWorkbench("issues", rows[1].activityExecutionId, "timeline");
  await openPlayback();
  await vi.waitFor(() => expect(container.querySelector("[aria-label='Activity playback']")?.textContent).toContain("Step 2 of 3"));
  expect(container.querySelector("[data-tab-id='issues']")?.getAttribute("aria-selected")).toBe("true");
  expect(buttonByText(container, "Timeline")?.getAttribute("aria-selected")).toBe("true");
});
it.each(["event", "bookmark"])("keeps an existing exact %s deep link during initial playback admission", async kind => {
  const { rows } = enableRecordedPlayback();
  const id = kind === "event" ? `event-${rows[1].activityExecutionId}` : "retained-bookmark";
  const parameter = kind === "event" ? "historyEvent" : "bookmark";
  const search = `?${parameter}=${id}`; window.history.replaceState(null, "", `/workflows/instances/run-1${search}`);
  if (kind === "bookmark") historyApi.getWorkflowHistoryBookmark.mockRejectedValue({ status: 404 });
  renderWorkbench("activity", null, "timeline", search);
  await openPlayback();
  await vi.waitFor(() => expect(container.querySelector("[aria-label='Activity playback']")?.textContent).toContain("Step"));
  expect(new URLSearchParams(window.location.search).get(parameter)).toBe(id);
  if (kind === "event") {
    expect(container.querySelector("[aria-label='Activity playback']")?.textContent).toContain("Step 2 of 3");
    await vi.waitFor(() => expect(container.querySelector("[aria-label='History event details']")?.textContent).toContain(rows[1].activityExecutionId));
  }
});
it("keeps explicit Activity inspection when opening an exact occurrence deep link", async () => {
  const { rows } = enableRecordedPlayback(); renderWorkbench("activity", rows[1].activityExecutionId, "diagram");
  await openPlayback();
  await vi.waitFor(() => expect(container.querySelector("[aria-label='Activity playback']")?.textContent).toContain("Step 2 of 3"));
  expect(container.querySelector("[aria-label='History event details']")).toBeNull();
  await vi.waitFor(() => expect(container.querySelector(".wf-activity-overview")).toBeTruthy());
});
it("anchors a retained bookmark's exact owner without replacing its lifecycle inspection", async () => {
  const { rows } = enableRecordedPlayback(); const item = historyBookmark();
  item.bookmark.identity = { ...item.bookmark.identity, workflowExecutionId: "run-1", activityExecutionId: rows[1].activityExecutionId };
  historyApi.getWorkflowHistoryBookmark.mockResolvedValue({ coverage: historyCoverage, bookmark: item, readAt: "2026-11-14T06:00:00Z" });
  const search = "?bookmark=bookmark-1"; window.history.replaceState(null, "", `/workflows/instances/run-1${search}`);
  renderWorkbench("activity", null, "timeline", search);
  await openPlayback();
  await vi.waitFor(() => expect(container.querySelector("[aria-label='Activity playback']")?.textContent).toContain("Step 2 of 3"));
  expect(new URLSearchParams(window.location.search).get("bookmark")).toBe("bookmark-1");
  expect(container.querySelector("[aria-label='History event details']")).toBeNull();
});
it("retains a visible exact later observation when an initial deep link is outside Highlights", async () => {
  const { rows } = enableRecordedPlayback(); const normal = historyApi.getWorkflowHistoryEvent.getMockImplementation()!;
  historyApi.getWorkflowHistoryEvent.mockImplementation(async (...args) => args[2] === "claimed-later"
    ? { coverage: historyCoverage, event: historyEvent(32, { workflowExecutionId: "run-1", historyEventId: "claimed-later",
      activityExecutionId: rows[1].activityExecutionId, name: "ActivityAttemptClaimed" }), readAt: "2026-11-14T06:00:00Z" }
    : normal(...args));
  const search = "?historyEvent=claimed-later"; window.history.replaceState(null, "", `/workflows/instances/run-1${search}`);
  renderWorkbench("activity", null, "timeline", search);
  await openPlayback();
  await vi.waitFor(() => expect(container.querySelector("[aria-label='Activity playback']")?.textContent).toContain("Step 2 of 3"));
  expect(container.querySelector("[aria-label='Run timeline'] [data-history-event-id='claimed-later'][aria-pressed='true']")).toBeTruthy();
  expect(new URLSearchParams(window.location.search).get("historyEvent")).toBe("claimed-later");
});
it("shows the selected first observation when the default Highlights filter omits it", async () => {
  const { rows, readPage } = enableRecordedPlayback();
  playbackApi.readActivityPlayback.mockImplementation(async (...args: Parameters<typeof readPage>) => {
    const page = readPage(...args); return { ...page, items: page.items.map(row => ({ ...row, observationKind: "ActivityScheduled" })) };
  });
  const normal = historyApi.getWorkflowHistoryEvent.getMockImplementation()!;
  historyApi.getWorkflowHistoryEvent.mockImplementation(async (...args) => {
    const value = await normal(...args); return { ...value, event: { ...value.event, name: "ActivityScheduled" } };
  });
  historyApi.getWorkflowHistoryPage.mockResolvedValue(historyPage(rows.map((row, index) => historyEvent(index + 1, {
    historyEventId: `event-${row.activityExecutionId}`, activityExecutionId: row.activityExecutionId, name: "ActivityScheduled"
  }))));
  renderWorkbench("activity", null, "timeline");
  await switchToEventsMode();
  await openPlayback();
  await vi.waitFor(() => expect(container.querySelector("[aria-label='Activity playback']")?.textContent).toContain("Step 1 of 3"));
  click(buttonByText(container.querySelector(".wf-playback-transport")!, "Next"));
  await vi.waitFor(() => expect(container.querySelector("[aria-label='Activity playback']")?.textContent).toContain("Step 2 of 3"));
  expect(container.querySelector(`[aria-label='Run timeline'] [data-history-event-id='event-${rows[1].activityExecutionId}'][aria-pressed='true']`)).toBeTruthy();
  const filterTrigger = container.querySelector<HTMLButtonElement>("[aria-label='Run timeline'] button[aria-label='Filter events']")!;
  vi.spyOn(filterTrigger, "getBoundingClientRect").mockReturnValue(new DOMRect(16, 16, 28, 28));
  click(filterTrigger);
  expect(document.body.querySelector<HTMLSelectElement>("[aria-label='History detail']")?.value).toBe("lifecycle");
  flushSync(() => document.dispatchEvent(new KeyboardEvent("keydown", { key: "Escape", bubbles: true })));
  click(buttonByText(container, "Diagram")); click(buttonByText(container, "Timeline"));
  expect(container.querySelector(`[aria-label='Run timeline'] [data-history-event-id='event-${rows[1].activityExecutionId}'][aria-pressed='true']`)).toBeTruthy();
  click(buttonByText(container, "Timeline"));
  expect(container.querySelector(`[aria-label='Run timeline'] [data-history-event-id='event-${rows[1].activityExecutionId}'][aria-pressed='true']`)).toBeTruthy();
});
it("requires a deliberate repeated-node occurrence choice after automatic playback visits", async () => {
  const { rows } = enableRecordedPlayback(); renderWorkbench("activity", null, "diagram");
  await openPlayback();
  await vi.waitFor(() => expect(container.querySelector("[aria-label='Activity playback']")?.textContent).toContain("Step 1 of 3"));
  const optionsTrigger = container.querySelector<HTMLButtonElement>("button[aria-label='Playback options']")!;
  vi.spyOn(optionsTrigger, "getBoundingClientRect").mockReturnValue(new DOMRect(16, 16, 32, 32));
  click(optionsTrigger);
  const speedGroup = document.body.querySelector<HTMLElement>("[role='group'][aria-label='Playback speed']")!;
  click(buttonByText(speedGroup, "4×"));
  click(buttonByText(container.querySelector(".wf-playback-transport")!, "Play"));
  await vi.waitFor(() => expect(container.querySelector("[aria-label='Activity playback']")?.textContent).toContain("Step 3 of 3"));
  const node = container.querySelector<HTMLElement>('.wf-run-diagram-view [data-id="target-node"]')!;
  expect(node).toBeTruthy(); click(node);
  await vi.waitFor(() => expect(container.textContent).toContain("Choose a recorded execution to inspect its run data."));
  expect(container.querySelector("[aria-label='Activity playback']")?.textContent).toContain("Step 3 of 3");
  expect(container.querySelector(".wf-activity-overview")).toBeNull();
  click(container.querySelector<HTMLElement>(".wf-instance-inspector .wf-execution-choice"));
  const first = container.querySelector<HTMLElement>(".wf-instance-inspector .wf-execution-list button"); expect(first).toBeTruthy(); click(first);
  await vi.waitFor(() => expect(container.querySelector("[aria-label='Activity playback']")?.textContent).toContain("Step 1 of 3"));
  expect(playbackApi.readActivityPlayback.mock.calls.some(call => call[2]?.anchorActivityExecutionId === rows[0].activityExecutionId)).toBe(true);
});

it("retains confirmed inspector content until playback's exact destination is prepared", async () => {
  const { rows } = enableRecordedPlayback(); renderWorkbench("activity", null, "timeline");
  await switchToEventsMode();
  await openPlayback();
  await vi.waitFor(() => expect(container.querySelector("[aria-label='History event details']")?.textContent).toContain(rows[0].activityExecutionId));
  const previous = container.querySelector("[aria-label='History event details']")!;
  const held = deferred<ActivityExecutionInspection>();
  const normal = api.getActivityExecutionInspection.getMockImplementation()!;
  api.getActivityExecutionInspection.mockImplementation((...args) => args[2] === rows[1].activityExecutionId ? held.promise : normal(...args));
  const next = buttonByText(container.querySelector(".wf-playback-transport")!, "Next")!; next.focus(); click(next);
  await vi.waitFor(() => expect(api.getActivityExecutionInspection.mock.calls.some(call => call[2] === rows[1].activityExecutionId)).toBe(true));
  expect(previous.isConnected).toBe(true); expect(previous.textContent).toContain(rows[0].activityExecutionId);
  expect(container.querySelector("[aria-label='Activity playback']")?.textContent).toContain("Loading step 2");
  held.resolve(activityInspection({ ...rows[1], outcomeNames: [], provenance: { parentActivityExecutionId: null } as ActivityExecutionInspection["provenance"], incidents: [] }));
  await vi.waitFor(() => expect(container.querySelector("[aria-label='History event details']")?.textContent).toContain(rows[1].activityExecutionId));
  expect(container.querySelector("[aria-label='History event details']")?.textContent).not.toContain("Loading exact recorded event");
  expect(buttonByText(container, "Timeline")?.getAttribute("aria-selected")).toBe("true"); expect(document.activeElement).toBe(next);
});
it("admits a manually selected timeline occurrence while initial playback admission is still pending", async () => {
  const { rows, readPage } = enableRecordedPlayback(); const held = deferred<ReturnType<typeof readPage>>();
  playbackApi.readActivityPlayback.mockReturnValueOnce(held.promise);
  renderWorkbench("activity", null, "timeline");
  await switchToEventsMode();
  await openPlayback();
  await vi.waitFor(() => expect(container.querySelector(`[data-history-event-id='event-${rows[1].activityExecutionId}']`)).toBeTruthy());
  click(container.querySelector<HTMLElement>(`[data-history-event-id='event-${rows[1].activityExecutionId}']`));
  await vi.waitFor(() => expect(container.querySelector("[aria-label='Activity playback']")?.textContent).toContain("Step 2 of 3"));
  held.resolve(readPage({}, "run-1")); await vi.dynamicImportSettled();
  expect(container.querySelector("[aria-label='Activity playback']")?.textContent).toContain("Step 2 of 3");
  expect(buttonByText(container, "Timeline")?.getAttribute("aria-selected")).toBe("true");
});
it("retires prepared playback evidence if the mounted exact-event read subsequently loses access", async () => {
  const { rows } = enableRecordedPlayback(); const normal = historyApi.getWorkflowHistoryEvent.getMockImplementation()!; let count = 0;
  historyApi.getWorkflowHistoryEvent.mockImplementation(async (...args) => {
    if (++count > 1) throw { status: 403 };
    const value = await normal(...args); return { ...value, event: { ...value.event, name: "ActivityScheduled" } };
  });
  historyApi.getWorkflowHistoryPage.mockResolvedValue(historyPage(rows.map((row, index) => historyEvent(index + 1, {
    historyEventId: `event-${row.activityExecutionId}`, activityExecutionId: row.activityExecutionId, name: "ActivityScheduled" }))));
  renderWorkbench("activity", null, "timeline");
  await switchToEventsMode();
  await openPlayback();
  await vi.waitFor(() => expect(count).toBeGreaterThan(1));
  // The details and the selected observation retire in separate renders.
  await vi.waitFor(() => {
    expect(container.querySelector(".wf-playback-details")).toBeNull();
    expect(container.querySelector(".wf-playback-selected-observation")).toBeNull();
  });
});

it.each(["ActivityCompleted", "ActivityScheduled"])("keeps exact %s playback identity through explicit owning Activity Data and Timeline return", async name => {
  const { rows, readPage } = enableRecordedPlayback();
  playbackApi.readActivityPlayback.mockImplementation(async (...args: Parameters<typeof readPage>) => {
    const page = readPage(...args); return { ...page, items: page.items.map(row => ({ ...row, observationKind: name })) };
  });
  const normal = historyApi.getWorkflowHistoryEvent.getMockImplementation()!;
  historyApi.getWorkflowHistoryEvent.mockImplementation(async (...args) => {
    const value = await normal(...args); return { ...value, event: { ...value.event, name } };
  });
  historyApi.getWorkflowHistoryPage.mockResolvedValue(historyPage(rows.map((row, index) => historyEvent(index + 1, {
    historyEventId: `event-${row.activityExecutionId}`, activityExecutionId: row.activityExecutionId, name }))));
  renderWorkbench("activity", null, "timeline");
  await switchToEventsMode();
  await openPlayback();
  await vi.waitFor(() => expect(container.querySelector("[aria-label='Activity playback']")?.textContent).toContain("Step 1 of 3"));
  click(buttonByText(container.querySelector(".wf-playback-transport")!, "Next"));
  await vi.waitFor(() => expect(container.querySelector("[aria-label='History event details']")?.textContent).toContain(rows[1].activityExecutionId));
  click(buttonByText(container, "Inspect owning execution →")); await showActivityData();
  await vi.waitFor(() => expect(container.querySelector(".wf-activity-execution-details")?.textContent).toContain(rows[1].activityExecutionId));
  click(buttonByText(container, "Timeline"));
  await vi.waitFor(() => expect(container.querySelector(`[data-history-event-id='event-${rows[1].activityExecutionId}']`)).toBeTruthy());
  const row = container.querySelector<HTMLButtonElement>(`[data-history-event-id='event-${rows[1].activityExecutionId}']`)!;
  row.focus(); click(row);
  await vi.waitFor(() => expect(container.querySelector("[aria-label='History event details']")?.textContent).toContain(rows[1].activityExecutionId));
  expect(container.querySelector("[aria-label='Activity playback']")?.textContent).toContain("Step 2 of 3");
  expect(buttonByText(container, "Timeline")?.getAttribute("aria-selected")).toBe("true"); expect(document.activeElement).toBe(row);
  expect(container.querySelector('button[aria-label="Pause playback"]')).toBeNull();
});

it("clears playback cursor and prepared protected inspection after the final owner recheck denies access", async () => {
  const { rows, readPage } = enableRecordedPlayback(); renderWorkbench("activity", null, "timeline");
  await switchToEventsMode();
  await openPlayback();
  await vi.waitFor(() => expect(container.querySelector("[aria-label='History event details']")?.textContent).toContain(rows[0].activityExecutionId));
  let requests = 0;
  playbackApi.readActivityPlayback.mockImplementation(async (...args: Parameters<typeof readPage>) => {
    if (args[2]?.position === "1" && ++requests === 2) throw { status: 403 };
    return readPage(...args);
  });
  click(buttonByText(container.querySelector(".wf-playback-transport")!, "Next"));
  await vi.waitFor(() => expect(container.querySelector("[aria-label='Activity playback']")?.textContent).toContain("unavailable with your current access"));
  expect(container.querySelector("[aria-label='History event details']")).toBeNull();
  expect(container.querySelector(".wf-playback-details")).toBeNull(); expect(container.querySelector(".wf-activity-overview")).toBeNull();
});


it.each([false, true])("restores the exact later resume event without playback and permits a transient retry (%s)", async transient => {
  const owner = activityExecution();
  api.getWorkflowInstance.mockResolvedValue(workflowDetails({ activities: [owner], incidents: [] }));
  const events = [
    historyEvent(1, { workflowExecutionId: "run-1", historyEventId: "completed-owner", activityExecutionId: owner.activityExecutionId, name: "ActivityCompleted" }),
    historyEvent(2, { workflowExecutionId: "run-1", historyEventId: "later-resume", activityExecutionId: owner.activityExecutionId,
      name: "DeliveryUnmatched", category: "DeliveryObservation", authority: "DeliveryObservation", checkpointId: null, checkpointOrdinal: null,
      physicalCommitId: null, metadata: { "history.reasonCode": "receiver-wait-no-longer-eligible" } })
  ];
  historyApi.getWorkflowHistoryPage.mockResolvedValue(historyPage(events));
  historyApi.getWorkflowHistoryEvent.mockImplementation(async (_context, _run, id) => ({ coverage: historyCoverage,
    event: events.find(event => event.historyEventId === id)!, readAt: "2026-10-01T12:02:00Z" }));
  renderWorkbench("activity", null, "timeline");
  await switchToEventsMode();
  await vi.waitFor(() => expect(container.querySelector("[aria-label='Event detail level']")).toBeTruthy());
  click(buttonByText(container.querySelector("[aria-label='Event detail level']")!, "Highlights"));
  await vi.waitFor(() => expect(container.querySelectorAll(".wf-run-history-view .wf-history-event")).toHaveLength(2));
  const row = container.querySelector<HTMLButtonElement>('[data-history-event-id="later-resume"]')!;
  click(row);
  await vi.waitFor(() => expect(row.getAttribute("aria-pressed")).toBe("true"));
  const inspectOwner = () => buttonByText(container, "Inspect owning execution →");
  await vi.waitFor(() => expect(inspectOwner()?.disabled).toBe(false));
  click(inspectOwner());
  await showActivityData();
  await vi.waitFor(() => expect(container.querySelector(".wf-activity-execution-details")?.textContent).toContain(owner.activityExecutionId));
  const priorReads = historyApi.getWorkflowHistoryEvent.mock.calls.length;
  if (transient) historyApi.getWorkflowHistoryEvent.mockRejectedValueOnce(Object.assign(new Error("Temporary exact-event read failure"), { status: 503 }));
  click(buttonByText(container, "Timeline"));
  if (transient) {
    await vi.waitFor(() => expect(container.textContent).toContain("The requested recorded event could not be loaded."));
    expect(row.getAttribute("aria-pressed")).toBe("false");
    click(buttonByText(container, "Timeline"));
  }
  await vi.waitFor(() => expect(row.getAttribute("aria-pressed")).toBe("true"));
  expect(container.querySelector("[aria-label='History event details']")?.textContent).toContain("Resume skipped");
  expect(historyApi.getWorkflowHistoryEvent.mock.calls.slice(priorReads).length).toBeGreaterThanOrEqual(transient ? 2 : 1);
  expect(historyApi.getWorkflowHistoryEvent.mock.calls.slice(priorReads).every(([, , id]) => id === "later-resume")).toBe(true);
});

describe("returning to a loaded Timeline event", () => {
  const pageRelation = { rel: "workflow-history-page", href: "runtime/workflows/instances/{workflowExecutionId}/history" };
  const returningRow = () => container.querySelector<HTMLButtonElement>('.wf-run-history-view [data-history-event-id="completion"]');
  const returnToTimeline = () => click(buttonByText(container, "Timeline"));

  async function inspectOwnerThenLeaveEvents() {
    const actual = await vi.importActual<typeof import("../api/runtimeHistory")>("../api/runtimeHistory");
    historyApi.getWorkflowHistoryPage.mockImplementation(actual.getWorkflowHistoryPage);
    historyApi.getWorkflowHistoryEvent.mockImplementation(actual.getWorkflowHistoryEvent);
    const owner = activityExecution();
    const otherOwner = { ...owner, activityExecutionId: "other-owner", executableNodeId: "other-node", authoredActivityId: "other" };
    api.getWorkflowInstance.mockResolvedValue(workflowDetails({ activities: [owner, otherOwner], incidents: [] }));
    const first = historyEvent(1, { workflowExecutionId: "run-1", historyEventId: "earlier", activityExecutionId: otherOwner.activityExecutionId, name: "ActivityCompleted", category: "ActivityLifecycle" });
    const target = historyEvent(2, { workflowExecutionId: "run-1", historyEventId: "completion", activityExecutionId: owner.activityExecutionId, name: "ActivityCompleted", category: "ActivityLifecycle" });
    const page = historyPage([target], { coverage: { ...historyCoverage, state: "partial" }, scopeComplete: false, scopeLimitation: "Partial projection" });
    const readFreshPage = vi.fn<(request: URL) => Promise<typeof page>>().mockResolvedValue(page);
    const readExact = vi.fn().mockRejectedValue({ status: 403 });
    const links = [pageRelation];
    const getJson = vi.fn(async (path: string, options?: RequestInit) => {
      const url = new URL(path, "https://page-only.example");
      if (url.pathname === "/capabilities")
        return { capabilities: [{ id: capabilityIds.runtime, contractVersion: "1", links }] };
      if (url.pathname === "/runtime/workflows/instances/run-1/history/events/completion") return readExact();
      if (url.pathname !== "/runtime/workflows/instances/run-1/history") throw new Error("Unexpected read: " + url.pathname);
      if (options?.cache === "no-store") return readFreshPage(url);
      return url.searchParams.get("cursor") === "source-2"
        ? page
        : historyPage([first], { upperSequence: 2, nextContinuationToken: "source-2" });
    });
    const context = { baseUrl: "https://page-only.example", http: { getJson } } as unknown as StudioEndpointContext;
    renderWorkbench("activity", null, "timeline", "?historyKind=ActivityCompleted&historyDetail=all", { context });
    await switchToEventsMode();
    const more = () => container.querySelector<HTMLButtonElement>(".wf-run-history-view .wf-history-more");
    await vi.waitFor(() => expect(more()).toBeTruthy());
    click(more());
    await vi.waitFor(() => expect(returningRow()).toBeTruthy());
    click(returningRow());
    await vi.waitFor(() => expect(returningRow()?.getAttribute("aria-pressed")).toBe("true"));
    const inspect = () => buttonByText(container, "Inspect owning execution →");
    await vi.waitFor(() => expect(inspect()?.disabled).toBe(false));
    click(inspect());
    await vi.waitFor(() => expect(container.querySelector(".wf-activity-execution-details")?.textContent).toContain(owner.activityExecutionId));
    click(buttonByText(container.querySelector("[aria-label='Timeline view']")!, "Activities"));
    expect(returningRow()).toBeNull();
    readFreshPage.mockClear();
    return { context, getJson, readFreshPage, page, readExact, advertiseExact: () => {
      links.push({ rel: "workflow-history-event", href: pageRelation.href + "/events/{historyEventId}" });
      invalidateApiCapabilityCache(context);
    } };
  }

  it.each([false, true])("reacquires the original page after unmount (transient failure: %s)", async transient => {
    const { readFreshPage } = await inspectOwnerThenLeaveEvents();
    if (transient) readFreshPage.mockRejectedValueOnce({ status: 503 });
    returnToTimeline();
    if (transient) {
      await vi.waitFor(() => expect(container.textContent).toContain("The requested recorded event could not be loaded."));
      expect(readFreshPage).toHaveBeenCalledOnce();
      returnToTimeline();
    }
    await vi.waitFor(() => expect(container.querySelector(".wf-history-seq-pill")?.textContent).toBe("#2"));
    expect(container.querySelector(".wf-history-coverage-disclosure")?.getAttribute("data-state")).toBe("partial");
    // A selected event from a later page may be rendered in the confirmed selection area on return.
    expect(container.querySelector('[data-history-event-id="completion"][aria-pressed="true"]')).toBeTruthy();
    await vi.waitFor(() => expect(readFreshPage).toHaveBeenCalledTimes(transient ? 3 : 2));
    for (const [url] of readFreshPage.mock.calls)
      expect(Object.fromEntries(url.searchParams)).toEqual({ limit: "100", name: "ActivityCompleted", cursor: "source-2", includeDescendants: "false" });
  });

  it.each(["denied", "unlocatable"] as const)("retires a %s page instead of retrying another read", async result => {
    const { readFreshPage, page } = await inspectOwnerThenLeaveEvents();
    if (result === "denied") readFreshPage.mockRejectedValueOnce({ status: 403 });
    else readFreshPage.mockResolvedValueOnce({ ...page, items: [] });
    returnToTimeline();
    await vi.waitFor(() => expect(readFreshPage).toHaveBeenCalledOnce());
    await vi.waitFor(() => expect(container.querySelector(".wf-history-title-count")).toBeTruthy());
    const priorResolutions = historyApi.getWorkflowHistoryEvent.mock.calls.length;
    returnToTimeline();
    expect(historyApi.getWorkflowHistoryEvent).toHaveBeenCalledTimes(priorResolutions);
    expect(container.querySelector(".wf-history-seq-pill")).toBeNull();
    expect(readFreshPage).toHaveBeenCalledOnce();
  });

  it("does not substitute a loaded page after the exact relation denies the return", async () => {
    const { advertiseExact, readExact, readFreshPage } = await inspectOwnerThenLeaveEvents();
    advertiseExact();
    returnToTimeline();
    await vi.waitFor(() => expect(readExact).toHaveBeenCalledOnce());
    await expect(historyApi.getWorkflowHistoryEvent.mock.results.at(-1)?.value).rejects.toMatchObject({ status: 403 });
    returnToTimeline();
    expect(readExact).toHaveBeenCalledOnce();
    expect(readFreshPage).not.toHaveBeenCalled();
    expect(container.querySelector(".wf-history-seq-pill")).toBeNull();
  });

  it("discards a return page that arrives after sign-out", async () => {
    const { getJson, page, readFreshPage } = await inspectOwnerThenLeaveEvents();
    const response = deferred<typeof page>();
    readFreshPage.mockReturnValueOnce(response.promise);
    returnToTimeline();
    await vi.waitFor(() => expect(readFreshPage).toHaveBeenCalledOnce());
    const resolution = historyApi.getWorkflowHistoryEvent.mock.results.at(-1)?.value;
    const signal = getJson.mock.calls.filter(([, options]) => options?.cache === "no-store").at(-1)?.[1]?.signal;
    expect(signal?.aborted).toBe(false);
    flushSync(() => window.dispatchEvent(new Event(authSessionEndedEvent)));
    await vi.waitFor(() => expect(signal?.aborted).toBe(true));
    response.resolve(page);
    await expect(resolution).rejects.toMatchObject({ name: "AbortError" });
    expect(container.querySelector(".wf-history-seq-pill")).toBeNull();
  });

  it.each(["filters", "owner", "context"] as const)("does not reacquire after changing %s", async change => {
    const { context, getJson, readFreshPage } = await inspectOwnerThenLeaveEvents();
    if (change === "owner") {
      const other = container.querySelector<HTMLButtonElement>('.wf-activity-timeline-row[data-activity-execution-id="other-owner"]');
      expect(other).toBeTruthy();
      click(other);
    } else if (change === "context") {
      renderWorkbench("activity", null, "timeline", "?historyKind=ActivityCompleted&historyDetail=all", { context: { ...context } });
    } else {
      await switchToEventsMode();
      click(container.querySelector<HTMLButtonElement>('button[aria-label="Filter events"]'));
      const categoryFilter = () => document.querySelector<HTMLSelectElement>('select[aria-label="History category"]');
      await vi.waitFor(() => expect(categoryFilter()).toBeTruthy());
      const category = categoryFilter()!;
      flushSync(() => {
        category.value = "ActivityLifecycle";
        category.dispatchEvent(new Event("change", { bubbles: true }));
      });
      await vi.waitFor(() => expect(getJson.mock.calls.some(([path]) => path.includes("category=ActivityLifecycle"))).toBe(true));
    }
    await vi.waitFor(() => expect(buttonByText(container, "Timeline")).toBeTruthy());
    const priorResolutions = historyApi.getWorkflowHistoryEvent.mock.calls.length;
    returnToTimeline();
    expect(historyApi.getWorkflowHistoryEvent).toHaveBeenCalledTimes(priorResolutions);
    expect(readFreshPage).not.toHaveBeenCalled();
    expect(container.querySelector(".wf-history-seq-pill")).toBeNull();
  });
});

it.each(["unattributed", "admitted", "legacy"] as const)("keeps child authoring attribution truthful for %s source data", async mode => {
  const details = workflowDetails({ activities: [], incidents: [] });
  details.instance.parentWorkflowExecutionId = "parent-run";
  details.instance.sourceReferenceId = mode === "unattributed" ? null : mode === "admitted" ? "reference-1" : undefined;
  api.getWorkflowInstance.mockResolvedValue(details);
  designApi.listDefinitions.mockResolvedValue({ definitions: [{ id: "definition-1", name: "First producer label" }], page: 1, pageSize: 100, totalCount: 1 });
  designApi.getDefinition.mockResolvedValue({ definition: { id: "definition-1", name: "First producer label" } });
  renderWorkbench("details", null, "timeline");
  const header = () => container.querySelector(".wf-detail-header__title")?.textContent;
  if (mode === "unattributed") {
    await vi.waitFor(() => expect(header()).toContain("Child run · run-1"));
    expect(header()).not.toContain("First producer label");
    expect(buttonByText(container, "Open definition")).toBeUndefined();
    expect(container.textContent).toContain("Source definition is unavailable for this child run.");
    expect(container.textContent).toContain("definition-1");
  } else {
    await vi.waitFor(() => expect(header()).toContain("First producer label"));
    await vi.waitFor(() => expect(buttonByText(container, "Open definition")).toBeTruthy());
    expect(container.textContent).not.toContain("Source definition is unavailable for this child run.");
  }
});

it("omits the diagram rewind note and opens playback options in a flyout popover", async () => {
  enableRecordedPlayback();
  renderWorkbench("activity", null, "diagram");
  expect(container.querySelector("[aria-label='Activity playback']")).toBeNull();
  await openPlayback();
  await vi.waitFor(() => expect(container.querySelector("[aria-label='Activity playback']")?.textContent).toContain("Step 1 of 3"));

  expect(container.textContent).not.toContain("Selecting a history event does not rewind it.");
  const trigger = container.querySelector<HTMLButtonElement>("button[aria-label='Playback options']")!;
  expect(trigger).toBeTruthy();
  expect(trigger.getAttribute("aria-expanded")).toBe("false");
  expect(document.body.querySelector("[role='dialog'][aria-label='Playback options']")).toBeNull();

  vi.spyOn(trigger, "getBoundingClientRect").mockReturnValue(new DOMRect(16, 16, 32, 32));
  click(trigger);
  expect(trigger.getAttribute("aria-expanded")).toBe("true");
  const dialog = document.body.querySelector<HTMLElement>("[role='dialog'][aria-label='Playback options']")!;
  expect(dialog).toBeTruthy();
  const speedGroup = dialog.querySelector<HTMLElement>("[role='group'][aria-label='Playback speed']")!;
  expect(speedGroup).toBeTruthy();
  const paceButtons = [...speedGroup.querySelectorAll<HTMLButtonElement>("button")];
  expect(paceButtons.map(button => button.textContent?.trim())).toEqual(["0.5×", "1×", "2×", "4×"]);
  expect(paceButtons.find(button => button.textContent?.trim() === "1×")?.getAttribute("aria-pressed")).toBe("true");
  click(buttonByText(speedGroup, "2×"));
  expect(paceButtons.find(button => button.textContent?.trim() === "2×")?.getAttribute("aria-pressed")).toBe("true");

  const details = dialog.querySelector<HTMLDetailsElement>(".wf-playback-details")!;
  expect(details).toBeTruthy();
  click(details.querySelector<HTMLElement>("summary"));
  const factRows = [...details.querySelectorAll<HTMLElement>(".wf-playback-fact-row")];
  const factByLabel = (label: string) => factRows.find(row => row.querySelector("dt")?.textContent?.trim() === label);
  const occurredRow = factByLabel("Occurred")!;
  expect(occurredRow).toBeTruthy();
  expect(occurredRow.querySelector(".wf-playback-fact-value")?.textContent).not.toContain("2026-11-14T");
  expect(occurredRow.querySelector(".wf-playback-fact-value")?.getAttribute("title")).toBe("2026-11-14T06:00:00Z");
  expect(occurredRow.querySelector("button[aria-label='Copy occurred']")).toBeTruthy();
  expect(factByLabel("Sequence range")?.querySelector("code")?.textContent).toBe("#0 – #3");
  expect(factByLabel("Activity execution")?.querySelector(".wf-playback-fact-truncate code")).toBeTruthy();
  expect(factByLabel("Activity execution")?.querySelector("button[aria-label='Copy activity execution']")).toBeTruthy();
  expect(details.querySelector(".wf-playback-details-footer")?.textContent).toContain("Presentation pace does not change recorded durations.");

  flushSync(() => document.dispatchEvent(new KeyboardEvent("keydown", { key: "Escape", bubbles: true })));
  expect(trigger.getAttribute("aria-expanded")).toBe("false");
  expect(document.body.querySelector("[role='dialog'][aria-label='Playback options']")).toBeNull();
  expect(document.activeElement).toBe(trigger);
});

it("defers slow canvas loading into a floating pill instead of an inline banner above the canvas", async () => {
  const pendingBrowse = deferred<{ items: Array<{ execution: ActivityExecutionStateSummary; position: number }>; totalCount: number; previousCursor: null; nextCursor: null }>();
  api.browseActivityExecutions.mockImplementation(() => pendingBrowse.promise);
  renderWorkbench("activity", null, "diagram");

  await vi.waitFor(() => expect(container.querySelector(".wf-instance-canvas-shell")).toBeTruthy());
  expect(container.querySelector(".wf-instance-canvas-shell > .wf-instance-note")).toBeNull();
  expect(container.querySelector(".wf-canvas-status-pill")).toBeNull();
  expect(container.textContent).not.toContain("Loading visible run data…");

  await vi.waitFor(() => expect(container.querySelector(".wf-canvas-status-pill.is-loading")?.textContent).toBe("Loading visible run data…"), { timeout: 1000 });
  const shell = container.querySelector(".wf-instance-canvas-shell")!;
  const canvas = shell.querySelector(".wf-instance-canvas")!;
  const pill = shell.querySelector(".wf-canvas-status-pill.is-loading")!;
  expect(canvas.compareDocumentPosition(pill) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();

  pendingBrowse.resolve({ items: [{ execution: activityExecution(), position: 1 }], totalCount: 2, previousCursor: null, nextCursor: null });
  await vi.waitFor(() => expect(container.querySelector(".wf-canvas-status-pill.is-info")?.textContent).toBe("Some activities ran more than once. Choose an occurrence to inspect."));
  expect(container.querySelector(".wf-canvas-status-pill.is-loading")).toBeNull();
});

it("keeps custom activity and sibling execution details accessible after stepping out of its nested activity-graph scope", async () => {
  api.supportsActivityExecutionBrowsing.mockResolvedValue(true);
  const greeterCatalog: ActivityCatalogItem = {
    ...writeLine,
    activityVersionId: "Custom.Greeter@1",
    activityTypeKey: "Custom.Greeter",
    version: "1",
    displayName: "Greeter",
    category: "Custom",
    description: "Greets a user.",
    inputs: [],
    outputs: [],
    designFacets: []
  };
  api.listActivities.mockResolvedValue({ activities: [sequenceActivity, writeLine, greeterCatalog] });

  const customExecutable = {
    ...executable(),
    rootActivity: {
      executableNodeId: "compiled-outer-seq",
      authoredActivityId: "outer-seq",
      activityType: sequenceActivity.activityTypeKey,
      activityTypeVersion: sequenceActivity.version,
      structureKind: "elsa.sequence.structure",
      inputBindings: [],
      childSlots: [{
        name: "Sequence.Activities",
        activities: [
          { executableNodeId: "compiled-write-1", authoredActivityId: "write-1", activityType: writeLine.activityTypeKey, activityTypeVersion: writeLine.version, inputBindings: [], childSlots: [] },
          {
            executableNodeId: "compiled-greeter",
            authoredActivityId: "greeter",
            activityType: greeterCatalog.activityTypeKey,
            activityTypeVersion: greeterCatalog.version,
            inputBindings: [],
            childSlots: [{
              name: "activity-graph",
              activities: [{
                executableNodeId: "compiled-inner-seq",
                authoredActivityId: "inner-seq",
                activityType: sequenceActivity.activityTypeKey,
                activityTypeVersion: sequenceActivity.version,
                structureKind: "elsa.sequence.structure",
                inputBindings: [],
                childSlots: [{
                  name: "Sequence.Activities",
                  activities: [{ executableNodeId: "compiled-inner-write", authoredActivityId: "inner-write", activityType: writeLine.activityTypeKey, activityTypeVersion: writeLine.version, inputBindings: [], childSlots: [] }]
                }]
              }]
            }]
          },
          { executableNodeId: "compiled-write-2", authoredActivityId: "write-2", activityType: writeLine.activityTypeKey, activityTypeVersion: writeLine.version, inputBindings: [], childSlots: [] }
        ]
      }]
    }
  };
  api.getExecutable.mockResolvedValue(customExecutable);

  const make = (id: string, node: string, authored: string, type: string, parent: string | null): ActivityExecutionStateSummary => ({
    ...activityExecution(),
    activityExecutionId: id,
    executableNodeId: node,
    authoredActivityId: authored,
    activityType: type,
    status: "Completed",
    incidentCount: 0,
    incidentIds: [],
    parentActivityExecutionId: parent,
    provenance: { parentActivityExecutionId: parent },
    executionSequence: 1
  });
  const rows = [
    make("exec-outer-seq", "compiled-outer-seq", "outer-seq", sequenceActivity.activityTypeKey, null),
    make("exec-write-1", "compiled-write-1", "write-1", writeLine.activityTypeKey, "exec-outer-seq"),
    make("exec-greeter", "compiled-greeter", "greeter", greeterCatalog.activityTypeKey, "exec-outer-seq"),
    make("exec-inner-seq", "compiled-inner-seq", "inner-seq", sequenceActivity.activityTypeKey, "exec-greeter"),
    make("exec-inner-write", "compiled-inner-write", "inner-write", writeLine.activityTypeKey, "exec-inner-seq"),
    make("exec-write-2", "compiled-write-2", "write-2", writeLine.activityTypeKey, "exec-outer-seq")
  ];
  const isAncestorOf = (ancestorId: string, execution: ActivityExecutionStateSummary) => {
    let parent = execution.parentActivityExecutionId;
    while (parent) {
      if (parent === ancestorId) return true;
      parent = rows.find(item => item.activityExecutionId === parent)?.parentActivityExecutionId ?? null;
    }
    return false;
  };
  api.getWorkflowInstance.mockResolvedValue(workflowDetails({ activities: rows, incidents: [] }));
  api.getActivityExecutionInspection.mockImplementation(async (_context, _run, id: string) => {
    const row = rows.find(item => item.activityExecutionId === id)!;
    return activityInspection({ ...row, outcomeNames: ["Done"], incidents: [], provenance: row.provenance as ActivityExecutionInspection["provenance"] });
  });
  api.browseActivityExecutions.mockImplementation(async (_context, _run, request) => {
    const matches = rows.filter(item =>
      (!request.executableNodeId || item.executableNodeId === request.executableNodeId)
      && (!request.parentActivityExecutionId || item.parentActivityExecutionId === request.parentActivityExecutionId)
      && (!request.ancestorActivityExecutionId || isAncestorOf(request.ancestorActivityExecutionId, item))
    );
    const entries = matches.map((execution, index) => ({
      execution,
      position: index + 1,
      previousActivityExecutionId: matches[index - 1]?.activityExecutionId ?? null,
      nextActivityExecutionId: matches[index + 1]?.activityExecutionId ?? null
    }));
    const items = request.anchorActivityExecutionId
      ? entries.filter(item => item.execution.activityExecutionId === request.anchorActivityExecutionId)
      : entries.slice(-Number(request.limit ?? 50));
    return { items, totalCount: entries.length, previousCursor: null, nextCursor: null };
  });

  // Start on the inner Sequence inside Greeter's activity-graph so active scope is Sequence > Greeter.
  renderWorkbench("activity", "exec-inner-seq", "diagram");
  await vi.waitFor(() => expect(container.querySelector(".wf-execution-scope")?.textContent).toContain("Greeter"));
  await vi.waitFor(() => expect(container.querySelector(".wf-instance-breadcrumb")).toBeTruthy());

  const stepButton = (id: string) => container.querySelector<HTMLButtonElement>(`.wf-sequence-step[data-id='${id}']`);

  // Case A: Click Greeter in the execution breadcrumb so active scope stays Sequence > Greeter while on the outer canvas.
  click([...container.querySelectorAll<HTMLButtonElement>(".wf-execution-scope > button")].find(button => button.textContent?.includes("Greeter")));
  await vi.waitFor(() => expect(container.querySelector(".wf-sequence-step[data-id='write-1']")).toBeTruthy());
  await vi.waitFor(() => expect(stepButton("write-1")?.querySelector(".wf-sequence-status")?.textContent).toBe("Completed"));
  await vi.waitFor(() => expect(stepButton("greeter")?.querySelector(".wf-sequence-status")?.textContent).toBe("Completed"));
  expect(stepButton("write-1")?.getAttribute("aria-describedby")).toBe(stepButton("write-1")?.querySelector(".wf-sequence-status")?.id);
  // Clicking Greeter on the outer canvas while Greeter is the active execution scope still displays Greeter's details.
  click(container.querySelector<HTMLButtonElement>(".wf-sequence-step[data-id='greeter']"));
  await vi.waitFor(() => expect(container.querySelector(".wf-activity-overview")).toBeTruthy());
  expect(container.textContent).not.toContain("No execution recorded in this scope.");
  expect(window.location.search).toContain("exec-greeter");
  // Clicking sibling Write Line 1 trims Greeter out of the active scope and shows Write Line 1's details.
  click(container.querySelector<HTMLButtonElement>(".wf-sequence-step[data-id='write-1']"));
  await vi.waitFor(() => expect(window.location.search).toContain("exec-write-1"));
  expect(container.querySelector(".wf-execution-scope")?.textContent).not.toContain("Greeter");
  expect(container.querySelector(".wf-activity-overview")).toBeTruthy();
  expect(container.textContent).not.toContain("No execution recorded in this scope.");

  // Case B: Re-enter Greeter's nested scope via Child executions, then navigate back to root via ScopeBreadcrumb.
  click(container.querySelector<HTMLButtonElement>(".wf-sequence-step[data-id='greeter']"));
  await vi.waitFor(() => expect(container.querySelector(".wf-execution-children button")).toBeTruthy());
  click(container.querySelector<HTMLButtonElement>(".wf-execution-children button"));
  await vi.waitFor(() => expect(container.querySelector(".wf-execution-child-group .wf-execution-list button")).toBeTruthy());
  click(container.querySelector<HTMLButtonElement>(".wf-execution-child-group .wf-execution-list button"));
  await vi.waitFor(() => expect(container.querySelector(".wf-execution-scope")?.textContent).toContain("Greeter"));
  await vi.waitFor(() => expect(container.querySelector(".wf-instance-breadcrumb")).toBeTruthy());

  // Navigate back to root via the diagram ScopeBreadcrumb; execution scope trims back to Sequence.
  click(container.querySelector<HTMLButtonElement>(".wf-instance-breadcrumb button"));
  await vi.waitFor(() => expect(container.querySelector(".wf-sequence-step[data-id='greeter']")).toBeTruthy());
  expect(container.querySelector(".wf-execution-scope")?.textContent).not.toContain("Greeter");
  await vi.waitFor(() => expect(stepButton("greeter")?.querySelector(".wf-sequence-status")?.textContent).toBe("Completed"));
  click(container.querySelector<HTMLButtonElement>(".wf-sequence-step[data-id='greeter']"));
  await vi.waitFor(() => expect(container.querySelector(".wf-activity-overview")).toBeTruthy());
  expect(container.textContent).not.toContain("No execution recorded in this scope.");
  expect(window.location.search).toContain("exec-greeter");
});

it("defaults to Activities in the docked left panel, opens Activity Overview directly on click, and keeps Playback opt-in", async () => {
  observedWidth = 1400;
  const rows = enableRecordedPlayback().rows;
  renderWorkbench("activity", null, "timeline");

  await vi.waitFor(() => expect(container.querySelectorAll(".wf-run-history-view .wf-activity-timeline-row")).toHaveLength(3));
  const modeGroup = container.querySelector<HTMLElement>("[aria-label='Timeline view']")!;
  expect(buttonByText(modeGroup, "Activities")?.getAttribute("aria-pressed")).toBe("true");
  expect(buttonByText(modeGroup, "Events")?.getAttribute("aria-pressed")).toBe("false");
  expect(historyApi.getWorkflowHistoryPage).not.toHaveBeenCalled();
  expect(container.querySelector("[aria-label='Activity playback']")).toBeNull();
  expect(container.querySelector("[aria-label='History event details']")).toBeNull();

  // Clicking an activity row selects it directly and opens the flattened Activity Overview tab.
  const activityRow = container.querySelector<HTMLButtonElement>(`[data-activity-execution-id='${rows[1].activityExecutionId}']`)!;
  click(activityRow);
  await vi.waitFor(() => expect(container.querySelector(".wf-activity-overview")).toBeTruthy());
  expect(activityRow.getAttribute("aria-pressed")).toBe("true");
  expect(container.querySelector("[aria-label='History event details']")).toBeNull();
  expect(container.querySelector("[data-tab-id='overview']")?.getAttribute("aria-selected")).toBe("true");
  expect(container.querySelector("[aria-label='Activity execution views']")).toBeNull();

  // Opening Playback in Activities mode steps directly to Activity Overview instead of Recorded Event.
  await openPlayback();
  await vi.waitFor(() => expect(container.querySelector("[aria-label='Activity playback']")?.textContent).toContain("Step 2 of 3"));
  click(buttonByText(container.querySelector(".wf-playback-transport")!, "Next"));
  await vi.waitFor(() => expect(container.querySelector("[aria-label='Activity playback']")?.textContent).toContain("Step 3 of 3"));
  expect(container.querySelector("[aria-label='History event details']")).toBeNull();
  expect(container.querySelector(".wf-activity-overview")).toBeTruthy();

  // Toggling Playback off hides the bar without losing the selected activity.
  click(container.querySelector<HTMLButtonElement>("button[aria-label='Hide playback']"));
  expect(container.querySelector("[aria-label='Activity playback']")).toBeNull();
  expect(container.querySelector(".wf-activity-overview")).toBeTruthy();
});

it("pans only offscreen flowchart activities by default, lets users switch focus mode in the controls bar, and keeps direct canvas clicks still", async () => {
  observedWidth = 1400;
  window.localStorage.removeItem("elsa-studio-run-detail-inspector-maximized");
  api.listActivities.mockResolvedValue({ activities: [sequenceActivity, flowchartActivity, writeLine] });
  const pinned = flowchartExecutable();
  const nearChild: WorkflowExecutableNode = {
    executableNodeId: "compiled-near-node",
    authoredActivityId: "near-node",
    activityType: writeLine.activityTypeKey,
    activityTypeVersion: writeLine.version,
    inputBindings: [],
    childSlots: []
  };
  const farChild: WorkflowExecutableNode = {
    executableNodeId: "compiled-far-node",
    authoredActivityId: "far-node",
    activityType: writeLine.activityTypeKey,
    activityTypeVersion: writeLine.version,
    inputBindings: [],
    childSlots: []
  };
  api.getExecutable.mockResolvedValue({
    ...pinned,
    rootActivity: {
      ...pinned.rootActivity,
      childSlots: [{ name: "Flowchart.Activities", activities: [nearChild, farChild] }]
    }
  });
  const rows: ActivityExecutionStateSummary[] = [
    {
      ...activityExecution(),
      activityExecutionId: "exec-near",
      executableNodeId: "compiled-near-node",
      authoredActivityId: "near-node",
      status: "Completed",
      incidentCount: 0,
      incidentIds: [],
      faultCount: 0,
      scheduledAt: "2026-10-01T12:00:00Z",
      startedAt: "2026-10-01T12:00:00Z",
      completedAt: "2026-10-01T12:00:01Z",
      executionSequence: 1
    },
    {
      ...activityExecution(),
      activityExecutionId: "exec-far",
      executableNodeId: "compiled-far-node",
      authoredActivityId: "far-node",
      status: "Completed",
      incidentCount: 0,
      incidentIds: [],
      faultCount: 0,
      scheduledAt: "2026-10-01T12:00:02Z",
      startedAt: "2026-10-01T12:00:02Z",
      completedAt: "2026-10-01T12:00:03Z",
      executionSequence: 2
    }
  ];
  api.getWorkflowInstance.mockResolvedValue(workflowDetails({ activities: rows, incidents: [] }));
  api.supportsActivityExecutionBrowsing.mockResolvedValue(true);
  api.supportsActivityExecutionInspection.mockResolvedValue(true);
  api.browseActivityExecutions.mockImplementation(async (_context, _run, request) => {
    const matches = rows.filter(item => !request.executableNodeId || item.executableNodeId === request.executableNodeId);
    return {
      items: matches.map((execution, index) => ({ execution, position: index + 1 })),
      totalCount: matches.length,
      previousCursor: null,
      nextCursor: null
    };
  });
  api.getActivityExecutionInspection.mockImplementation(async (_context, _run, id: string) => {
    const row = rows.find(item => item.activityExecutionId === id) ?? rows[0];
    return activityInspection({ ...row, outcomeNames: ["Done"], incidents: [], provenance: row.provenance as ActivityExecutionInspection["provenance"] });
  });

  mockFlowInstance.getViewport.mockReturnValue({ x: 0, y: 0, zoom: 0.85 });
  mockFlowInstance.getNode.mockImplementation((id: string) => {
    if (id === "near-node") return { id, position: { x: 120, y: 120 }, measured: { width: 180, height: 60 } };
    if (id === "far-node") return { id, position: { x: 1600, y: 200 }, measured: { width: 180, height: 60 } };
    return undefined;
  });

  renderWorkbench("activity", null, "timeline");
  await vi.waitFor(() => expect(container.querySelector(".wf-mock-react-flow")).toBeTruthy());
  await vi.waitFor(() => expect(container.querySelectorAll(".wf-run-history-view .wf-activity-timeline-row")).toHaveLength(2));

  const canvasEl = container.querySelector<HTMLElement>(".wf-instance-canvas")!;
  vi.spyOn(canvasEl, "getBoundingClientRect").mockReturnValue(new DOMRect(0, 0, 800, 600));

  // Selecting an onscreen activity in default "pan" mode keeps the viewport completely still.
  click(container.querySelector<HTMLButtonElement>("[data-activity-execution-id='exec-near']")!);
  await new Promise<void>(resolve => requestAnimationFrame(() => resolve()));
  expect(mockFlowInstance.setCenter).not.toHaveBeenCalled();
  expect(mockFlowInstance.fitView).not.toHaveBeenCalled();

  // Selecting an offscreen activity pans at the current zoom without calling fitView.
  click(container.querySelector<HTMLButtonElement>("[data-activity-execution-id='exec-far']")!);
  await vi.waitFor(() => expect(mockFlowInstance.setCenter).toHaveBeenCalledWith(1690, 230, { zoom: 0.85, duration: 220 }));
  expect(mockFlowInstance.fitView).not.toHaveBeenCalled();

  // Switch to "Zoom to activity" from the bottom-left controls bar and verify persistence.
  const trigger = container.querySelector<HTMLButtonElement>(".wf-canvas-focus-mode-trigger")!;
  expect(trigger).toBeTruthy();
  vi.spyOn(trigger, "getBoundingClientRect").mockReturnValue(new DOMRect(20, 560, 26, 26));
  click(trigger);
  const zoomOption = [...document.body.querySelectorAll<HTMLButtonElement>("[role='menuitemradio']")]
    .find(item => item.textContent?.includes("Zoom to activity"))!;
  click(zoomOption);
  expect(window.localStorage.getItem("elsa-studio-run-canvas-focus-mode")).toBe("zoom");

  mockFlowInstance.setCenter.mockClear();
  mockFlowInstance.fitView.mockClear();

  // Direct canvas click never moves or zooms the camera, even in "zoom" mode.
  click(container.querySelector<HTMLButtonElement>(".wf-mock-react-flow button[data-id='far-node']")!);
  await new Promise<void>(resolve => requestAnimationFrame(() => resolve()));
  expect(mockFlowInstance.fitView).not.toHaveBeenCalled();
  expect(mockFlowInstance.setCenter).not.toHaveBeenCalled();

  // Timeline click in "zoom" mode uses fitView with a capped maxZoom.
  click(container.querySelector<HTMLButtonElement>("[data-activity-execution-id='exec-near']")!);
  await vi.waitFor(() => expect(mockFlowInstance.fitView).toHaveBeenCalledWith({
    nodes: [{ id: "near-node" }],
    duration: 220,
    padding: 0.35,
    maxZoom: 1.2
  }));

  // Switch to "Off" in the controls bar and verify timeline clicks don't move the camera.
  click(trigger);
  const offOption = [...document.body.querySelectorAll<HTMLButtonElement>("[role='menuitemradio']")]
    .find(item => item.textContent?.includes("Off"))!;
  click(offOption);
  expect(window.localStorage.getItem("elsa-studio-run-canvas-focus-mode")).toBe("off");

  mockFlowInstance.fitView.mockClear();
  mockFlowInstance.setCenter.mockClear();
  click(container.querySelector<HTMLButtonElement>("[data-activity-execution-id='exec-far']")!);
  await new Promise<void>(resolve => requestAnimationFrame(() => resolve()));
  expect(mockFlowInstance.fitView).not.toHaveBeenCalled();
  expect(mockFlowInstance.setCenter).not.toHaveBeenCalled();
});

it("displays custom activity presentation names on the Sequence diagram, Activities timeline, and inspector", async () => {
  observedWidth = 1400;
  window.localStorage.removeItem("elsa-studio-run-detail-inspector-maximized");

  const base = executable();
  const target = base.rootActivity.childSlots[0]!.activities[0]!.childSlots[0]!.activities[0]!;
  const sequenceRoot: WorkflowExecutableDetails = {
    ...base,
    nodeCount: 2,
    rootActivity: {
      ...base.rootActivity,
      childSlots: [{ name: "Sequence.Activities", activities: [target] }]
    },
    chosenReference: {
      ...base.chosenReference!,
      activityPresentation: [{ executableNodeId: "compiled-target", displayName: "Crony", description: "Heartbeat trigger" }]
    }
  };
  const cronyExecution: ActivityExecutionStateSummary = {
    ...activityExecution(),
    activityExecutionId: "exec-crony",
    executableNodeId: "compiled-target",
    authoredActivityId: "target-node",
    status: "Completed",
    incidentCount: 0,
    incidentIds: [],
    faultCount: 0
  };
  api.getExecutable.mockResolvedValue(sequenceRoot);
  api.getWorkflowInstance.mockResolvedValue(workflowDetails({
    activities: [cronyExecution],
    incidents: []
  }));
  api.supportsActivityExecutionBrowsing.mockResolvedValue(true);
  api.supportsActivityExecutionInspection.mockResolvedValue(true);
  api.browseActivityExecutions.mockResolvedValue({
    items: [{
      execution: cronyExecution,
      position: 1
    }],
    totalCount: 1,
    previousCursor: null,
    nextCursor: null
  });
  api.getActivityExecutionInspection.mockResolvedValue(activityInspection({
    activityExecutionId: "exec-crony",
    executableNodeId: "compiled-target",
    authoredActivityId: "target-node",
    status: "Completed",
    outcomeNames: ["Done"],
    incidents: []
  }));

  renderWorkbench("activity", null, "timeline");
  await vi.waitFor(() => expect(container.querySelector(".wf-sequence-step")).toBeTruthy());
  await vi.waitFor(() => expect(container.querySelector(".wf-activity-timeline-row")).toBeTruthy());

  // Sequence diagram card uses the custom name.
  expect(container.querySelector(".wf-sequence-title")?.textContent).toBe("Crony");

  // Left Activities timeline row uses the custom name.
  const timelineRow = container.querySelector<HTMLButtonElement>("[data-activity-execution-id='exec-crony']")!;
  expect(timelineRow.textContent).toContain("Crony");

  // Selecting the timeline row shows the custom name in the inspector.
  click(timelineRow);
  await vi.waitFor(() => expect(container.querySelector(".wf-instance-inspector")?.textContent).toContain("Crony"));
});

it("does not flash scope loading text or singleton occurrence controls in the scope strip when selecting timeline rows", async () => {
  observedWidth = 1400;
  window.localStorage.removeItem("elsa-studio-run-detail-inspector-maximized");

  const pinned = executable();
  const nested = pinned.rootActivity.childSlots[0]!.activities[0]!;
  nested.childSlots[0]!.activities.push({
    ...nested.childSlots[0]!.activities[0]!,
    executableNodeId: "compiled-second",
    authoredActivityId: "second-node"
  });
  api.getExecutable.mockResolvedValue(pinned);
  api.supportsActivityExecutionBrowsing.mockResolvedValue(true);
  api.supportsActivityExecutionInspection.mockResolvedValue(true);

  const rootExec = {
    ...activityExecution(),
    activityExecutionId: "exec-root",
    executableNodeId: "compiled-root-sequence",
    authoredActivityId: "root-sequence",
    parentActivityExecutionId: null,
    executionSequence: 1,
    status: "Completed",
    incidentCount: 0,
    incidentIds: [],
    faultCount: 0
  };
  const nestedExec = {
    ...activityExecution(),
    activityExecutionId: "exec-nested",
    executableNodeId: "compiled-nested-sequence",
    authoredActivityId: "nested-sequence",
    parentActivityExecutionId: "exec-root",
    executionSequence: 2,
    status: "Completed",
    incidentCount: 0,
    incidentIds: [],
    faultCount: 0
  };
  const firstLeaf = {
    ...activityExecution(),
    activityExecutionId: "exec-first",
    executableNodeId: "compiled-target",
    authoredActivityId: "target-node",
    parentActivityExecutionId: "exec-nested",
    executionSequence: 3,
    status: "Completed",
    incidentCount: 0,
    incidentIds: [],
    faultCount: 0
  };
  const secondLeaf = {
    ...activityExecution(),
    activityExecutionId: "exec-second",
    executableNodeId: "compiled-second",
    authoredActivityId: "second-node",
    parentActivityExecutionId: "exec-nested",
    executionSequence: 4,
    status: "Completed",
    incidentCount: 0,
    incidentIds: [],
    faultCount: 0
  };
  const allExecutions = [rootExec, nestedExec, firstLeaf, secondLeaf];
  api.getWorkflowInstance.mockResolvedValue(workflowDetails({ activities: allExecutions, incidents: [] }));

  const pendingScopeBrowse = deferred<ActivityExecutionBrowsePage>();
  api.browseActivityExecutions.mockImplementation(async (_context, _run, request) => {
    if (request.executableNodeId === "compiled-nested-sequence" && request.anchorActivityExecutionId === "exec-nested") {
      return pendingScopeBrowse.promise;
    }
    const matches = allExecutions.filter(item =>
      (!request.executableNodeId || item.executableNodeId === request.executableNodeId)
      && (!request.parentActivityExecutionId || item.parentActivityExecutionId === request.parentActivityExecutionId)
      && (!request.ancestorActivityExecutionId || item.parentActivityExecutionId === request.ancestorActivityExecutionId)
      && (!request.anchorActivityExecutionId || item.activityExecutionId === request.anchorActivityExecutionId));
    return { items: matches.map((execution, index) => ({ execution, position: index + 1 })), totalCount: matches.length, previousCursor: null, nextCursor: null };
  });
  api.getActivityExecutionInspection.mockImplementation(async (_context, _run, id: string) => {
    const found = allExecutions.find(item => item.activityExecutionId === id) ?? firstLeaf;
    return activityInspection({
      ...found,
      outcomeNames: ["Done"],
      incidents: [],
      provenance: { parentActivityExecutionId: found.parentActivityExecutionId ?? null } as ActivityExecutionInspection["provenance"]
    });
  });

  renderWorkbench("activity", null, "timeline");
  await vi.waitFor(() => expect(container.querySelector("[data-activity-execution-id='exec-first']")).toBeTruthy());

  // Selecting the first leaf sets the execution scope synchronously without flashing scope loading or occurrence picker chrome.
  click(container.querySelector<HTMLButtonElement>("[data-activity-execution-id='exec-first']")!);
  await vi.waitFor(() => expect(container.querySelector(".wf-execution-scope")).toBeTruthy());
  const scopeStrip = container.querySelector(".wf-instance-scope-strip")!;
  expect(scopeStrip.textContent).not.toContain("Resolving execution scope");
  expect(scopeStrip.textContent).not.toContain("Loading recorded executions");
  expect(scopeStrip.querySelector(".wf-execution-choice")).toBeNull();

  // Resolve the singleton scope browse: still no occurrence picker.
  pendingScopeBrowse.resolve({
    items: [{ execution: nestedExec, position: 1, previousActivityExecutionId: null, nextActivityExecutionId: null }],
    totalCount: 1,
    previousCursor: null,
    nextCursor: null
  });
  await vi.waitFor(() => expect(container.querySelector(".wf-activity-overview")).toBeTruthy());
  expect(scopeStrip.querySelector(".wf-execution-choice")).toBeNull();

  // Switching to a sibling timeline row keeps the scope steady with zero scope-loading flash and no ancestor inspection calls.
  api.getActivityExecutionInspection.mockClear();
  click(container.querySelector<HTMLButtonElement>("[data-activity-execution-id='exec-second']")!);
  expect(scopeStrip.textContent).not.toContain("Resolving execution scope");
  expect(scopeStrip.textContent).not.toContain("Loading recorded executions");
  expect(scopeStrip.querySelector(".wf-execution-choice")).toBeNull();
  await vi.waitFor(() => expect(window.location.search).toContain("exec-second"));
  expect(api.getActivityExecutionInspection).not.toHaveBeenCalledWith(expect.anything(), "run-1", "exec-nested", expect.anything());
  expect(api.getActivityExecutionInspection).not.toHaveBeenCalledWith(expect.anything(), "run-1", "exec-root", expect.anything());
});

it("does not flash Child executions or loading execution browsers above the inspector tabs when selecting activities", async () => {
  observedWidth = 1400;
  window.localStorage.removeItem("elsa-studio-run-detail-inspector-maximized");

  const pinned = executable();
  const nested = pinned.rootActivity.childSlots[0]!.activities[0]!;
  nested.childSlots[0]!.activities.push({
    ...nested.childSlots[0]!.activities[0]!,
    executableNodeId: "compiled-second",
    authoredActivityId: "second-node",
    activityType: "Elsa.Delay",
    activityTypeVersion: "1.0.0"
  });
  api.getExecutable.mockResolvedValue(pinned);
  api.supportsActivityExecutionBrowsing.mockResolvedValue(true);
  api.supportsActivityExecutionInspection.mockResolvedValue(true);
  api.listActivities.mockResolvedValue({
    activities: [
      { activityTypeKey: "Elsa.Sequence", typeName: "Elsa.Sequence", version: 1, displayName: "Sequence", category: "Primitives", inputs: [], outputs: [], outcomes: [] },
      { activityTypeKey: "Elsa.WriteLine", typeName: "Elsa.WriteLine", version: 1, displayName: "Write Line", category: "Console", inputs: [], outputs: [], outcomes: [] },
      { activityTypeKey: "Elsa.Delay", typeName: "Elsa.Delay", version: 1, displayName: "Delay", category: "Timers", inputs: [], outputs: [], outcomes: [] }
    ]
  });

  const rootExec = {
    ...activityExecution(),
    activityExecutionId: "exec-root",
    executableNodeId: "compiled-root-sequence",
    authoredActivityId: "root-sequence",
    activityType: "Elsa.Sequence",
    parentActivityExecutionId: null,
    executionSequence: 1,
    status: "Completed",
    incidentCount: 0,
    incidentIds: [],
    faultCount: 0
  };
  const nestedExec = {
    ...activityExecution(),
    activityExecutionId: "exec-nested",
    executableNodeId: "compiled-nested-sequence",
    authoredActivityId: "nested-sequence",
    activityType: "Elsa.Sequence",
    parentActivityExecutionId: "exec-root",
    executionSequence: 2,
    status: "Completed",
    incidentCount: 0,
    incidentIds: [],
    faultCount: 0
  };
  const firstLeaf = {
    ...activityExecution(),
    activityExecutionId: "exec-first",
    executableNodeId: "compiled-target",
    authoredActivityId: "target-node",
    activityType: "Elsa.WriteLine",
    parentActivityExecutionId: "exec-nested",
    executionSequence: 3,
    status: "Completed",
    incidentCount: 0,
    incidentIds: [],
    faultCount: 0
  };
  const secondLeaf = {
    ...activityExecution(),
    activityExecutionId: "exec-second",
    executableNodeId: "compiled-second",
    authoredActivityId: "second-node",
    activityType: "Elsa.Delay",
    parentActivityExecutionId: "exec-nested",
    executionSequence: 4,
    status: "Completed",
    incidentCount: 0,
    incidentIds: [],
    faultCount: 0
  };
  const allExecutions = [rootExec, nestedExec, firstLeaf, secondLeaf];
  api.getWorkflowInstance.mockResolvedValue(workflowDetails({ activities: allExecutions, incidents: [] }));

  let holdInspectorReads = false;
  const pendingChildRead = deferred<ActivityExecutionBrowsePage>();
  const pendingAnchorRead = deferred<ActivityExecutionBrowsePage>();
  api.browseActivityExecutions.mockImplementation(async (_context, _run, request) => {
    if (holdInspectorReads && request.parentActivityExecutionId === "exec-second") return pendingChildRead.promise;
    if (holdInspectorReads && request.executableNodeId === "compiled-second" && request.anchorActivityExecutionId === "exec-second") return pendingAnchorRead.promise;
    const matches = allExecutions.filter(item =>
      (!request.executableNodeId || item.executableNodeId === request.executableNodeId)
      && (!request.parentActivityExecutionId || item.parentActivityExecutionId === request.parentActivityExecutionId)
      && (!request.ancestorActivityExecutionId || item.parentActivityExecutionId === request.ancestorActivityExecutionId)
      && (!request.anchorActivityExecutionId || item.activityExecutionId === request.anchorActivityExecutionId));
    return { items: matches.map((execution, index) => ({ execution, position: index + 1 })), totalCount: matches.length, previousCursor: null, nextCursor: null };
  });
  api.getActivityExecutionInspection.mockImplementation(async (_context, _run, id: string) => {
    const found = allExecutions.find(item => item.activityExecutionId === id) ?? firstLeaf;
    return activityInspection({
      ...found,
      outcomeNames: ["Done"],
      incidents: [],
      provenance: { parentActivityExecutionId: found.parentActivityExecutionId ?? null } as ActivityExecutionInspection["provenance"]
    });
  });

  renderWorkbench("activity", null, "timeline");
  await vi.waitFor(() => expect(container.querySelector("[data-activity-execution-id='exec-first']")).toBeTruthy());
  click(container.querySelector<HTMLButtonElement>("[data-activity-execution-id='exec-first']")!);
  await vi.waitFor(() => expect(container.querySelector(".wf-sequence-step[data-id='second-node']")).toBeTruthy());
  await vi.waitFor(() => expect(container.querySelector(".wf-activity-overview")?.textContent).toContain("Write Line"));
  expect(container.querySelector(".wf-execution-children")).toBeNull();

  // Wait for scoped canvas singletons to finish loading before clicking the sibling on the diagram.
  await vi.waitFor(() => expect(
    container.querySelector(".wf-sequence-step[data-id='second-node']")?.closest(".wf-sequence-item")?.classList.contains("wf-sequence-runtime")
  ).toBe(true));

  holdInspectorReads = true;
  click(container.querySelector<HTMLButtonElement>(".wf-sequence-step[data-id='second-node']")!);

  // Immediately after clicking the diagram activity, details render without flashing Child executions or a loading occurrence browser.
  const inspector = container.querySelector(".wf-instance-inspector")!;
  expect(inspector.querySelector(".wf-activity-overview")?.textContent).toContain("Delay");
  expect(inspector.querySelector(".wf-execution-children")).toBeNull();
  expect(inspector.querySelector(".wf-execution-browser")).toBeNull();
  expect(inspector.textContent).not.toContain("Child executions");
  expect(inspector.textContent).not.toContain("Loading recorded executions");

  pendingAnchorRead.resolve({ items: [{ execution: secondLeaf, position: 1, previousActivityExecutionId: null, nextActivityExecutionId: null }], totalCount: 1, previousCursor: null, nextCursor: null });
  pendingChildRead.resolve({ items: [], totalCount: 0, previousCursor: null, nextCursor: null });
  await new Promise(resolve => setTimeout(resolve, 0));
  expect(inspector.querySelector(".wf-execution-children")).toBeNull();
  expect(inspector.querySelector(".wf-execution-browser")).toBeNull();
});

describe("just-accepted published Open Run (#6884)", () => {
  function httpError(status: number, message: string) {
    return Object.assign(new Error(message), { status });
  }

  it("shows a pending starting state through 404s then opens the run without a second execute", async () => {
    const context = {} as StudioEndpointContext;
    let reads = 0;
    api.getWorkflowInstance.mockImplementation(async () => {
      reads += 1;
      if (reads <= 2) throw httpError(404, "Request failed with 404");
      return workflowDetails({ incidents: [], activities: [activityExecution()] });
    });
    rememberAcceptedPublishedRun(context, "run-1");
    renderWorkbench("issues", null, "diagram", "", { context });
    await vi.waitFor(() => expect(container.textContent).toContain("Starting run"));
    expect(container.textContent).toContain("This run was accepted. Studio will open it when it becomes available.");
    expect(container.textContent).not.toContain("Something went wrong");
    expect(container.textContent).not.toContain("Run run-1 was not found.");
    expect(container.querySelector(".wf-instance-detail-workbench")).toBeNull();
    expect(api.runExecutable).not.toHaveBeenCalled();

    await vi.waitFor(() => expect(container.querySelector(".wf-instance-detail-workbench")).toBeTruthy(), { timeout: 10_000 });
    expect(container.textContent).not.toContain("Starting run");
    expect(container.textContent).not.toContain("Something went wrong");
    expect(api.runExecutable).not.toHaveBeenCalled();
    expect(reads).toBeGreaterThanOrEqual(3);
  }, 15_000);

  it("keeps a true missing read on a run that was not just accepted", async () => {
    api.getWorkflowInstance.mockRejectedValue(httpError(404, "Request failed with 404"));
    renderWorkbench();
    await vi.waitFor(() => expect(container.textContent).toContain("Run run-1 was not found."));
    expect(container.textContent).toContain("Something went wrong");
    expect(container.textContent).not.toContain("Starting run");
  });

  it("shows the missing state after the pending window expires on a still-absent accepted run", async () => {
    const context = {} as StudioEndpointContext;
    const startedAt = Date.now();
    const dateNow = vi.spyOn(Date, "now").mockReturnValue(startedAt);
    try {
      const firstRead = deferred<WorkflowInstanceDetails>();
      api.getWorkflowInstance.mockImplementationOnce(() => firstRead.promise);
      api.getWorkflowInstance.mockRejectedValue(httpError(404, "Request failed with 404"));
      rememberAcceptedPublishedRun(context, "run-1");
      renderWorkbench("issues", null, "diagram", "", { context });
      await vi.waitFor(() => expect(container.textContent).toContain("Starting run"));
      dateNow.mockReturnValue(startedAt + 10_001);
      firstRead.reject(httpError(404, "Request failed with 404"));
      await vi.waitFor(() => expect(container.textContent).toContain("Run run-1 was not found."));
      expect(container.textContent).toContain("Something went wrong");
      expect(container.textContent).not.toContain("Starting run");
    } finally {
      dateNow.mockRestore();
    }
  });

  it("shows the missing state for a later 404 after the accepted run was confirmed", async () => {
    const context = {} as StudioEndpointContext;
    api.getWorkflowInstance.mockResolvedValueOnce(workflowDetails({ incidents: [] }));
    rememberAcceptedPublishedRun(context, "run-1");
    renderWorkbench("issues", null, "diagram", "", { context });
    await vi.waitFor(() => expect(container.querySelector(".wf-instance-detail-workbench")).toBeTruthy());
    flushSync(() => root.unmount());
    root = createRoot(container);
    api.getWorkflowInstance.mockRejectedValue(httpError(404, "Request failed with 404"));
    renderWorkbench("issues", null, "diagram", "", { context });
    await vi.waitFor(() => expect(container.textContent).toContain("Run run-1 was not found."));
    expect(container.textContent).not.toContain("Starting run");
  });

  it.each([401, 403] as const)("shows the existing denied state immediately for a just-accepted run (%s)", async status => {
    const context = {} as StudioEndpointContext;
    api.getWorkflowInstance.mockRejectedValue(httpError(status, status === 401 ? "Unauthorized" : "Forbidden"));
    rememberAcceptedPublishedRun(context, "run-1");
    renderWorkbench("issues", null, "diagram", "", { context });
    await vi.waitFor(() => expect(container.textContent).toContain("Something went wrong"));
    expect(container.textContent).toContain("Live runtime state is unavailable on this host.");
    expect(container.textContent).not.toContain("Starting run");
    expect(container.textContent).not.toContain("Run run-1 was not found.");
  });

  it("does not transfer pending state when the backend changes", async () => {
    const acceptedBackend = {} as StudioEndpointContext;
    const otherBackend = {} as StudioEndpointContext;
    api.getWorkflowInstance.mockRejectedValue(httpError(404, "Request failed with 404"));
    rememberAcceptedPublishedRun(acceptedBackend, "run-1");
    renderWorkbench("issues", null, "diagram", "", { context: otherBackend });
    await vi.waitFor(() => expect(container.textContent).toContain("Run run-1 was not found."));
    expect(container.textContent).not.toContain("Starting run");
  });

  it("does not transfer pending state to another run after leaving the page", async () => {
    const context = {} as StudioEndpointContext;
    api.getWorkflowInstance.mockRejectedValue(httpError(404, "Request failed with 404"));
    rememberAcceptedPublishedRun(context, "run-1");
    renderWorkbench("issues", null, "diagram", "", { context, workflowExecutionId: "run-1" });
    await vi.waitFor(() => expect(container.textContent).toContain("Starting run"));
    flushSync(() => root.unmount());
    root = createRoot(container);
    renderWorkbench("issues", null, "diagram", "", { context, workflowExecutionId: "run-other" });
    await vi.waitFor(() => expect(container.textContent).toContain("Run run-other was not found."));
    expect(container.textContent).not.toContain("Starting run");
  });
});
