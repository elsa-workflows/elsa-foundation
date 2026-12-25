import { setNotifications } from "../../../shared/notifications";
import React from "react";
import { flushSync } from "react-dom";
import { createRoot, type Root } from "react-dom/client";
import type { StudioActivityInputDescriptor, StudioEndpointContext, StudioExpressionEditorContribution } from "@elsa-workflows/studio-sdk";
import { setStudioTimeZonePreference } from "@elsa-workflows/studio-sdk";
import { afterEach, describe, expect, it, vi } from "vitest";
import { getActivityExecutionDescendants, getActivityExecutionInspection, getActivityExecutionLayout } from "../../runtimeApi";
import { getActivityExecutionValuePayload } from "../activityExecutionValuePayloadApi";
import {
  WorkflowActivityExecutionDetails,
  WorkflowIncidentList,
  buildInstanceCanvas,
  combineActivityExecutions,
  activityExecutionSummaryFromInspection,
  formatSnapshotPayload,
  getIncidentStackTrace,
  loadActiveIncidentActivitySummaries
} from "../../WorkflowInstances";
import { findNodeScopePath, type ScopeFrame } from "../../../workflow-model/workflowAdapter";
import type {
  ActivityCatalogItem,
  ActivityNode,
  ActivityExecutionInspection,
  ActivityExecutionInspectionValueSnapshot,
  ActivityExecutionStateSummary,
  IncidentStateSummary,
  WorkflowDefinitionVersionDetails,
  WorkflowInstanceDetails,
  WorkflowExecutableNode
} from "../../../workflow-model/workflowTypes";
import { bpmnStructureKind } from "../../../bpmn/bpmnTypes";
import { runtimeValueContextId, runtimeValuePayloadKey } from "../RuntimeValueEvidence";
import type { PreparedAttachedExecution } from "../../../test-runs/prepareAttachedExecution";
import { buildExecutableActivityGraph, type ExecutableGraphNodeFacts } from "../../../executables/executableGraph";
import { ifActivity, ifNode, bpmnActivity, flowchartActivity, flowchartNode, forEachActivity, forEachNode, leafNode, writeLine } from "../../../__tests__/fixtures";

vi.mock("../../runtimeApi", async importOriginal => ({
  ...(await importOriginal<typeof import("../../runtimeApi")>()),
  getActivityExecutionInspection: vi.fn(),
  getActivityExecutionDescendants: vi.fn(),
  getActivityExecutionLayout: vi.fn(),
  getActivityExecutionValuePayload: vi.fn()
}));

vi.mock("../activityExecutionValuePayloadApi", () => ({
  getActivityExecutionValuePayload: vi.fn()
}));

vi.mock("../ReusableBoundaryInspector", () => ({
  ReusableBoundaryInspector: ({ inspection }: { inspection: ActivityExecutionInspection }) => (
    <section aria-label="Activity internals">
      <h4>Activity details</h4>
      <span>{inspection.boundary?.definitionVersionId}</span>
      <h4>Steps</h4>
      <span>Pinned historical layout</span>
    </section>
  )
}));

let active: { root: Root; container: HTMLElement } | null = null;
let restoreClipboard: (() => void) | null = null;

afterEach(() => {
  notifications.notify.mockClear();
  if (active) {
    flushSync(() => active!.root.unmount());
    active.container.remove();
    active = null;
  }
  restoreClipboard?.();
  restoreClipboard = null;
  vi.mocked(getActivityExecutionInspection).mockReset();
  vi.mocked(getActivityExecutionDescendants).mockReset();
  vi.mocked(getActivityExecutionLayout).mockReset();
  vi.mocked(getActivityExecutionValuePayload).mockReset();
});

function render(ui: React.ReactElement) {
  const container = document.createElement("div");
  document.body.appendChild(container);
  const root = createRoot(container);
  flushSync(() => root.render(ui));
  active = { root, container };
  return container;
}

function rerender(ui: React.ReactElement) {
  if (!active) throw new Error("No active render to update.");
  flushSync(() => active!.root.render(ui));
  return active.container;
}

async function waitFor(assertion: () => void) {
  let lastError: unknown;

  for (let attempt = 0; attempt < 20; attempt++) {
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

function metadataValue(container: ParentNode, label: string) {
  return [...container.querySelectorAll<HTMLElement>(".wf-activity-meta-item")]
    .find(item => item.querySelector("dt")?.textContent === label)
    ?.querySelector(".wf-activity-meta-value")?.textContent;
}

function openInputTechnicalDetails(container: ParentNode, name: string) {
  const button = [...container.querySelectorAll<HTMLButtonElement>("button")]
    .find(candidate => candidate.getAttribute("aria-label") === `Technical details for ${name}`);
  expect(button).toBeDefined();
  const region = document.getElementById(button!.getAttribute("aria-controls")!);
  expect(region?.hidden).toBe(true);
  flushSync(() => button!.click());
  expect(button!.getAttribute("aria-expanded")).toBe("true");
  expect(region?.hidden).toBe(false);
  return region!;
}

function installClipboard(writeText: (value: string) => Promise<void>) {
  const descriptor = Object.getOwnPropertyDescriptor(navigator, "clipboard");
  Object.defineProperty(navigator, "clipboard", { configurable: true, value: { writeText } });
  restoreClipboard = () => {
    if (descriptor) Object.defineProperty(navigator, "clipboard", descriptor);
    else Reflect.deleteProperty(navigator, "clipboard");
  };
}

const context = {} as StudioEndpointContext;

const activity: ActivityExecutionStateSummary = {
  activityExecutionId: "ae-1",
  workflowExecutionId: "wf-1",
  executableNodeId: "node-1",
  authoredActivityId: "write-line",
  activityType: "Elsa.WriteLine",
  activityTypeVersion: "1.0.0",
  status: "Completed",
  subStatus: null,
  scheduledAt: "2026-07-09T10:00:00Z",
  startedAt: "2026-07-09T10:00:01Z",
  completedAt: "2026-07-09T10:00:02Z",
  schedulingActivityExecutionId: null,
  parentActivityExecutionId: null,
  branchId: null,
  iterationId: null,
  callStackDepth: null,
  bookmarkIds: [],
  incidentIds: [],
  faultCount: 0,
  aggregateFaultCount: 0,
  metadata: {}
};

const catalog: ActivityCatalogItem[] = [
  {
    activityVersionId: "write-line-v1",
    activityTypeKey: activity.activityType,
    version: "1.0.0",
    category: "Primitives",
    displayName: "Write Line",
    description: null,
    executionType: "Action",
    inputs: [],
    outputs: [],
    designFacets: []
  }
];

const incident: IncidentStateSummary = {
  incidentId: "incident-1",
  workflowExecutionId: "wf-1",
  activityExecutionId: "ae-1",
  executableNodeId: "node-1",
  severity: "Error",
  status: "Blocking",
  resolutionOutcome: { actionKind: "WaitForIntervention", metadata: {} },
  failureType: "InputMaterializationFailed",
  message: "Input failed to evaluate.",
  createdAt: "2026-07-09T10:00:03Z",
  resolvedAt: null,
  isBlocking: true,
  metadata: {}
};

function inspection(valueSnapshots: ActivityExecutionInspection["valueSnapshots"], outcomeNames: string[] = []): ActivityExecutionInspection {
  return {
    activityExecutionId: activity.activityExecutionId,
    workflowExecutionId: activity.workflowExecutionId,
    executableNodeId: activity.executableNodeId,
    authoredActivityId: activity.authoredActivityId,
    activityType: activity.activityType,
    activityTypeVersion: activity.activityTypeVersion,
    status: activity.status,
    subStatus: activity.subStatus,
    executionSequence: 1,
    scheduledAt: activity.scheduledAt,
    startedAt: activity.startedAt,
    completedAt: activity.completedAt,
    firstCheckpointId: "checkpoint:start",
    lastCheckpointId: "checkpoint:complete",
    lastCommittedAt: activity.completedAt,
    provenance: {
      parentActivityExecutionId: null,
      schedulingActivityExecutionId: null,
      schedulingWorkflowExecutionId: activity.workflowExecutionId,
      branchId: null,
      iterationId: null,
      executionPathId: null,
      executionScopeId: null,
      schedulingCause: null,
      metadata: {}
    },
    outcomeNames,
    bookmarks: [],
    incidents: [],
    valueSnapshots,
    metadata: {}
  };
}

function valueEvidence(overrides: Partial<ActivityExecutionInspectionValueSnapshot> = {}): ActivityExecutionInspectionValueSnapshot {
  return {
    evidenceId: "evidence-1",
    name: "Captured value",
    subject: "ActivityInput",
    captureMode: "DiagnosticSnapshot",
    captureState: "diagnosticSnapshotCaptured",
    state: "captured",
    type: { kind: "alias", id: "Int32", schema: null },
    capturedAt: "2026-07-09T10:00:01Z",
    payload: null,
    snapshot: null,
    captureReason: "Diagnostic snapshot captured.",
    isSensitive: false,
    accessState: "resolutionAvailable",
    metadata: {},
    ...overrides
  };
}

const notifications = { notify: vi.fn((_input: { level: string; title: string; message?: string }) => ({ id: "test", update() {}, dismiss() {} })), track: <T,>(work: Promise<T>) => work };
setNotifications(notifications);
describe("WorkflowActivityExecutionDetails", () => {
  it.each([
    ["UTC", "10:00:00", "UTC+00:00"],
    ["Europe/Amsterdam", "12:00:00", "UTC+02:00"]
  ])("renders accepted workflow changes in the selected %s zone with a visible offset", async (zone, clock, offset) => {
    const acceptedAt = "2026-07-09T12:00:00+02:00";
    setStudioTimeZonePreference(zone);
    try {
      vi.mocked(getActivityExecutionInspection).mockResolvedValue({
        ...inspection([]), workflowStateEffects: ["outputs"],
        workflowStateEffectReceipts: [{ attemptId: "attempt-1", acceptedAt, transition: "Completion", kinds: ["outputs"] }]
      });
      const container = render(<WorkflowActivityExecutionDetails context={context} activity={activity} activityCatalog={catalog} />);
      await waitFor(() => {
        const receipt = container.querySelector('section[aria-label="Committed workflow changes"] time');
        expect(receipt?.getAttribute("datetime")).toBe(acceptedAt);
        expect(receipt?.textContent).toContain(clock);
        expect(receipt?.textContent).toContain(offset);
      });
    } finally { setStudioTimeZonePreference("browser"); }
  });

  it("groups run data into accessible tabs while keeping activity identity visible", () => {
    vi.mocked(getActivityExecutionInspection).mockResolvedValue(inspection([]));
    const container = render(<WorkflowActivityExecutionDetails context={context} activity={activity} activityCatalog={catalog} />);
    const tablist = container.querySelector<HTMLElement>('[role="tablist"][aria-label="Activity execution details"]')!;
    const tabs = [...tablist.querySelectorAll<HTMLButtonElement>("[role=tab]")];
    const panels = tabs.map(tab => document.getElementById(tab.getAttribute("aria-controls")!)!);

    expect(tabs.map(tab => tab.textContent)).toEqual(["Overview", "Inputs", "Outputs", "Events"]);
    expect(tabs.map(tab => tab.getAttribute("aria-selected"))).toEqual(["true", "false", "false", "false"]);
    expect(panels.map(panel => panel.getAttribute("aria-labelledby"))).toEqual(tabs.map(tab => tab.id));
    expect(panels.map(panel => panel.hidden)).toEqual([false, true, true, true]);
    expect(container.querySelector(".wf-activity-overview")?.closest('[role="tabpanel"]')).toBeNull();

    flushSync(() => tablist.dispatchEvent(new KeyboardEvent("keydown", { key: "ArrowRight", bubbles: true, cancelable: true })));
    expect(tabs[1]!.getAttribute("aria-selected")).toBe("true");
    expect(document.activeElement).toBe(tabs[1]);
    expect(panels.map(panel => panel.hidden)).toEqual([true, false, true, true]);

    flushSync(() => tablist.dispatchEvent(new KeyboardEvent("keydown", { key: "End", bubbles: true, cancelable: true })));
    expect(tabs[3]!.getAttribute("aria-selected")).toBe("true");
    expect(document.activeElement).toBe(tabs[3]);
    expect(panels.map(panel => panel.hidden)).toEqual([true, true, true, false]);
  });

  it("shows the Bookmarks tab only when bookmarks exist or the activity is waiting", () => {
    vi.mocked(getActivityExecutionInspection).mockResolvedValue(inspection([]));
    const container = render(<WorkflowActivityExecutionDetails context={context} activity={{ ...activity, bookmarkCount: 0, status: "Completed" }} activityCatalog={catalog} />);
    expect(container.querySelector('[data-tab-id="bookmarks"]')).toBeNull();

    rerender(<WorkflowActivityExecutionDetails context={context} activity={{ ...activity, bookmarkCount: 2, status: "Suspended" }} activityCatalog={catalog} />);
    const bookmarksTab = container.querySelector('[data-tab-id="bookmarks"]');
    expect(bookmarksTab).toBeTruthy();
    expect(bookmarksTab?.textContent).toContain("Bookmarks");
    expect(bookmarksTab?.textContent).toContain("2");
  });

  it("uses projected incident counts and falls back only to available legacy IDs", () => {
    vi.mocked(getActivityExecutionInspection).mockResolvedValue(inspection([]));
    const container = render(<WorkflowActivityExecutionDetails context={context} activity={activity} activityCatalog={catalog} />);
    const cases: Array<[Partial<ActivityExecutionStateSummary>, string]> = [
      [{ incidentCount: 1, incidentIds: undefined }, "1"],
      [{ incidentCount: 0, incidentIds: ["stale-id"] }, "0"],
      [{ incidentCount: null, incidentIds: ["stale-id"] }, "Unavailable"],
      [{ incidentCount: undefined, incidentIds: ["legacy-1", "legacy-2"] }, "2"],
      [{ incidentCount: undefined, incidentIds: undefined }, "Unavailable"]
    ];

    for (const [summary, expected] of cases) {
      rerender(<WorkflowActivityExecutionDetails context={context} activity={{ ...activity, ...summary }} activityCatalog={catalog} />);
      expect(metadataValue(container, "Incidents")).toBe(expected);
    }
  });

  it("does not repeat a known-zero incident count as an empty evidence section", async () => {
    vi.mocked(getActivityExecutionInspection).mockResolvedValue(inspection([]));

    const container = render(<WorkflowActivityExecutionDetails context={context} activity={activity} activityCatalog={catalog} />);

    await waitFor(() => expect(container.textContent).toContain("No runtime outcomes were recorded for this execution."));
    expect(metadataValue(container, "Incidents")).toBe("0");
    expect(container.querySelector('[aria-label="Activity incidents"]')).toBeNull();
    expect(container.querySelector(".wf-activity-outcomes")?.getAttribute("data-state")).toBe("empty");
    expect(container.querySelector(".wf-activity-outcome-status")?.textContent).toBe("No runtime outcomes were recorded for this execution.");
    expect(container.querySelector(".wf-activity-outcome-state")).toBeNull();
  });

  it("keeps unavailable incident details distinct from a recorded zero", async () => {
    const unavailableInspection = { ...inspection([]), incidents: undefined } as unknown as ActivityExecutionInspection;
    vi.mocked(getActivityExecutionInspection).mockResolvedValue(unavailableInspection);

    const container = render(<WorkflowActivityExecutionDetails context={context} activity={{ ...activity, incidentCount: null, incidentIds: undefined }} activityCatalog={catalog} />);

    await waitFor(() => expect(container.textContent).toContain("Incident details are unavailable for this execution."));
    expect(metadataValue(container, "Incidents")).toBe("Unavailable");
  });

  it("shows incident evidence when incidents were recorded", async () => {
    vi.mocked(getActivityExecutionInspection).mockResolvedValue({ ...inspection([]), incidents: [incident] });

    const container = render(<WorkflowActivityExecutionDetails context={context} activity={{ ...activity, incidentCount: 1 }} activityCatalog={catalog} />);

    await waitFor(() => expect(container.textContent).toContain("Input failed to evaluate."));
    expect(container.querySelector('[aria-label="Activity incidents"]')).not.toBeNull();
    expect(metadataValue(container, "Incidents")).toBe("1");
  });

  it("prefers projected bookmark counts and uses legacy IDs only when the count is absent", () => {
    vi.mocked(getActivityExecutionInspection).mockResolvedValue(inspection([]));
    const container = render(<WorkflowActivityExecutionDetails context={context} activity={activity} activityCatalog={catalog} />);
    const cases: Array<[Partial<ActivityExecutionStateSummary>, string]> = [
      [{ bookmarkCount: 3, bookmarkIds: undefined }, "3"],
      [{ bookmarkCount: 0, bookmarkIds: ["stale-id"] }, "0"],
      [{ bookmarkCount: null, bookmarkIds: ["legacy-id"] }, "Unavailable"],
      [{ bookmarkCount: undefined, bookmarkIds: ["legacy-1", "legacy-2"] }, "2"],
      [{ bookmarkCount: undefined, bookmarkIds: undefined }, "Unavailable"]
    ];

    for (const [summary, expected] of cases) {
      rerender(<WorkflowActivityExecutionDetails context={context} activity={{ ...activity, ...summary }} activityCatalog={catalog} />);
      expect(metadataValue(container, "Current bookmarks")).toBe(expected);
    }
  });

  it("uses frozen source-reference wording before the live catalog fallback", async () => {
    vi.mocked(getActivityExecutionInspection).mockResolvedValue(inspection([]));
    const container = render(
      <WorkflowActivityExecutionDetails
        context={context}
        activity={activity}
        activityCatalog={[{ ...catalog[0]!, displayName: "Renamed live catalog label" }]}
        executableNodeFacts={{
          executableNodeId: "node-1",
          authoredActivityId: "write-line",
          activityType: activity.activityType,
          activityTypeVersion: activity.activityTypeVersion,
          structureKind: null,
          structureDiagnostics: [],
          available: true,
          outputCaptures: [],
          authoredInputsAccess: "visible",
          authoredInputs: [],
          inputBindings: [],
          presentation: {
            nodeId: "write-line",
            displayName: "Frozen notify step",
            description: "Wording captured with this source reference."
          }
        }}
      />
    );

    expect(container.querySelector(".wf-activity-overview h4")?.textContent)
      .toBe("Frozen notify step");
    expect(container.querySelector(".wf-activity-overview-description")?.textContent)
      .toBe("Wording captured with this source reference.");
    expect(container.textContent).not.toContain("Renamed live catalog label");
  });

  it("keeps Inside this activity collapsed until requested", async () => {
    vi.mocked(getActivityExecutionInspection).mockResolvedValue({
      ...inspection([]),
      boundary: {
        kind: "ReusableActivity",
        definitionId: "invoice-definition",
        definitionVersionId: "invoice-version-2",
        version: "2.0.0",
        templateHash: "sha256:invoice-v2",
        invocationOrigin: [{ kind: "TemplateBoundary", id: "invoice-version-2" }],
        executionScopeId: "scope-invoice",
        hasChildren: true,
        directChildCount: 1,
        committedDescendantCount: 2,
        aggregate: {
          status: "Completed",
          total: 2,
          scheduled: 0,
          running: 0,
          suspended: 0,
          completed: 2,
          faulted: 0,
          cancelled: 0,
          blockingIncidentCount: 0,
          retryCount: 0,
          lastExecutionSequence: 3
        },
        layoutAvailable: true
      }
    });
    const container = render(<WorkflowActivityExecutionDetails context={context} activity={activity} activityCatalog={catalog} />);

    await waitFor(() => expect([...container.querySelectorAll("summary")]
      .some(summary => summary.textContent?.includes("Inside this activity"))).toBe(true));
    expect(container.querySelector('[aria-label="Activity internals"]')).toBeNull();
    expect(getActivityExecutionLayout).not.toHaveBeenCalled();
    expect(getActivityExecutionDescendants).not.toHaveBeenCalled();
    expect(getActivityExecutionInspection).toHaveBeenCalledWith(context, "wf-1", "ae-1", expect.any(AbortSignal));

    const summary = [...container.querySelectorAll<HTMLElement>("summary")]
      .find(candidate => candidate.textContent?.includes("Inside this activity"))!;
    summary.click();
    await waitFor(() => expect(container.textContent).toContain("Loading activity steps..."));
  });

  it("loads and renders diagnostic snapshots for selected execution inputs and outputs", async () => {
    vi.mocked(getActivityExecutionInspection).mockResolvedValue(inspection([
      {
        name: "Message",
        subject: "ActivityInput",
        captureMode: "DiagnosticSnapshot",
        state: "captured",
        type: { typeName: "System.String" },
        capturedAt: "2026-07-09T10:00:01Z",
        snapshot: { kind: "string", typeName: "String", preview: "Hello at runtime", length: 16, truncated: false },
        captureReason: "Diagnostic snapshot captured.",
        isSensitive: false,
        metadata: {}
      },
      {
        name: "Result",
        subject: "ActivityOutput",
        captureMode: "DiagnosticSnapshot",
        state: "captured",
        type: { typeName: "System.String" },
        capturedAt: "2026-07-09T10:00:02Z",
        snapshot: { kind: "object", typeName: "Result", properties: [{ name: "id", value: { kind: "string", preview: "customer-1", length: 10, truncated: false } }], truncated: false },
        captureReason: "Diagnostic snapshot captured.",
        isSensitive: false,
        metadata: {}
      }
    ]));

    const container = render(<WorkflowActivityExecutionDetails context={context} activity={activity} activityCatalog={catalog} />);

    await waitFor(() => expect(container.textContent).toContain("Hello at runtime"));
    expect(getActivityExecutionInspection).toHaveBeenCalledWith(context, "wf-1", "ae-1", expect.any(AbortSignal));
    expect(container.textContent).toContain("Inputs");
    expect(container.textContent).toContain("Outputs");
    expect(container.textContent).toContain("Message");
    expect(container.textContent).toContain("Result");
    expect(container.textContent).toContain("customer-1");
    expect(container.textContent).toContain("System.String");

    const inputSection = [...container.querySelectorAll<HTMLElement>(".wf-instance-section")]
      .find(section => section.querySelector("h4")?.textContent?.includes("Inputs"));
    expect(inputSection?.querySelectorAll("[role=listitem]")).toHaveLength(1);
    expect(inputSection?.querySelector(".wf-runtime-evidence-count")?.textContent).toBe("1");
    expect(inputSection?.querySelector(".wf-input-inspection-caption")?.textContent).toBe("Runtime values");
    expect(inputSection?.querySelector(".wf-runtime-input .wf-runtime-capture-mode")).toBeNull();
  });

  it("renders the outcome names recorded by runtime inspection", async () => {
    vi.mocked(getActivityExecutionInspection).mockResolvedValue(inspection([], ["Approved", "Completed"]));

    const container = render(<WorkflowActivityExecutionDetails context={context} activity={activity} activityCatalog={catalog} />);

    await waitFor(() => expect(container.textContent).toContain("Approved"));
    const outcomes = [...container.querySelectorAll<HTMLElement>(".wf-instance-section")]
      .find(section => section.querySelector("h4")?.textContent?.includes("Outcomes"));
    expect(outcomes?.querySelectorAll("[role=listitem]")).toHaveLength(2);
    expect(outcomes?.getAttribute("data-state")).toBe("recorded");
    expect(outcomes?.querySelector(".wf-activity-outcome-state")).toBeNull();
    expect(outcomes?.querySelector(".wf-runtime-evidence-count")).toBeNull();
    expect(outcomes?.textContent).toContain("Completed");
  });

  it("shows output capture provenance once per group and keeps outcomes compact", async () => {
    vi.mocked(getActivityExecutionInspection).mockResolvedValue(inspection([
      valueEvidence({
        evidenceId: "output-1",
        name: "Primary result",
        subject: "ActivityOutput",
        captureMode: "DiagnosticSnapshot",
        accessState: "visible",
        snapshot: { kind: "string", preview: "first", length: 5, truncated: false }
      }),
      valueEvidence({
        evidenceId: "output-2",
        name: "Secondary result",
        subject: "ActivityOutput",
        captureMode: "DiagnosticSnapshot",
        accessState: "visible",
        snapshot: { kind: "string", preview: "second", length: 6, truncated: false }
      })
    ], ["Approved", "Completed"]));

    const container = render(<WorkflowActivityExecutionDetails context={context} activity={activity} activityCatalog={catalog} />);
    await waitFor(() => expect(container.textContent).toContain("Secondary result"));

    const outputs = [...container.querySelectorAll<HTMLElement>(".wf-instance-section")]
      .find(section => section.querySelector("h4")?.textContent?.includes("Outputs"));
    expect((outputs?.textContent?.match(/Diagnostic Snapshot/g) ?? [])).toHaveLength(1);
    expect(outputs?.querySelectorAll("[role=listitem]")).toHaveLength(2);

    const outcomes = [...container.querySelectorAll<HTMLElement>(".wf-instance-section")]
      .find(section => section.querySelector("h4")?.textContent?.includes("Outcomes"));
    expect([...(outcomes?.querySelectorAll<HTMLElement>("[role=listitem]") ?? [])]
      .map(item => item.textContent?.trim())).toEqual(["Approved", "Completed"]);
  });

  it("starts Activity object values compact and preserves empty and falsy members on expansion", async () => {
    vi.mocked(getActivityExecutionInspection).mockResolvedValue(inspection([valueEvidence({
      subject: "ActivityOutput",
      name: "Result",
      accessState: "visible",
      snapshot: {
        kind: "object",
        typeName: "Result",
        properties: [
          { name: "empty", value: { kind: "string", preview: "", length: 0, truncated: false } },
          { name: "enabled", value: { kind: "scalar", value: false } },
          { name: "attempts", value: { kind: "number", value: 0 } },
          { name: "missing", value: { kind: "null" } }
        ],
        truncated: false
      }
    })]));

    const container = render(<WorkflowActivityExecutionDetails context={context} activity={activity} activityCatalog={catalog} />);
    await waitFor(() => expect(container.textContent).toContain("Result"));

    const output = [...container.querySelectorAll<HTMLElement>(".wf-instance-section")]
      .find(section => section.querySelector("h4")?.textContent?.includes("Outputs"));
    const snapshot = output?.querySelector<HTMLDetailsElement>(".wf-runtime-snapshot-node");
    expect(snapshot?.open).toBe(false);

    snapshot?.querySelector("summary")?.click();
    await waitFor(() => {
      expect(snapshot?.open).toBe(true);
      expect(snapshot?.textContent).toContain('""');
      expect(snapshot?.textContent).toContain("false");
      expect(snapshot?.textContent).toContain("0");
      expect(snapshot?.textContent).toContain("null");
    });
  });

  it("explains when runtime inspection recorded no outcomes", async () => {
    vi.mocked(getActivityExecutionInspection).mockResolvedValue(inspection([]));

    const container = render(<WorkflowActivityExecutionDetails context={context} activity={activity} activityCatalog={catalog} />);

    await waitFor(() => expect(container.textContent).toContain("No runtime outcomes were recorded for this execution."));
  });

  it("resolves metadata-only detail evidence through the payload capability and renders its diagnostic tree", async () => {
    const snapshot = valueEvidence();
    vi.mocked(getActivityExecutionInspection).mockResolvedValue(inspection([snapshot]));
    vi.mocked(getActivityExecutionValuePayload).mockResolvedValue({
      evidenceId: "evidence-1",
      captureMode: "DiagnosticSnapshot",
      payload: {
        kind: "object",
        typeName: "Result",
        properties: [
          { name: "status", value: { kind: "string", preview: "diagnostic tree readable value", length: 28, truncated: false } },
          { name: "empty", value: { kind: "string", preview: "", length: 0, truncated: false } }
        ],
        truncated: false
      }
    });

    const container = render(<WorkflowActivityExecutionDetails context={context} activity={activity} activityCatalog={catalog} />);

    await waitFor(() => expect(container.textContent).toContain("diagnostic tree readable value"));
    expect(getActivityExecutionValuePayload).toHaveBeenCalledWith(
      context,
      "wf-1",
      "ae-1",
      "evidence-1",
      "DiagnosticSnapshot",
      expect.any(AbortSignal)
    );
    expect(container.textContent).toContain("Int32");
    expect(container.textContent).toContain('""');
    expect(container.querySelector(".wf-runtime-snapshot-node")).not.toBeNull();
    expect(container.textContent).not.toContain('"kind": "object"');
  });

  it("renders a resolved Payload as raw data even when the object has a kind property", async () => {
    vi.mocked(getActivityExecutionInspection).mockResolvedValue(inspection([valueEvidence({
      captureMode: "Payload",
      captureState: "payloadCaptured"
    })]));
    vi.mocked(getActivityExecutionValuePayload).mockResolvedValue({
      evidenceId: "evidence-1",
      captureMode: "Payload",
      payload: { kind: "string", preview: "This is raw payload data." }
    });

    const container = render(<WorkflowActivityExecutionDetails context={context} activity={activity} activityCatalog={catalog} />);

    await waitFor(() => expect(container.textContent).toContain('"kind": "string"'));
    expect(container.textContent).toContain("This is raw payload data.");
    expect(container.querySelector(".wf-runtime-snapshot-node")).toBeNull();
  });

  it("requires a fresh explicit action for sensitive evidence after a selection change with slash-containing IDs", async () => {
    vi.mocked(getActivityExecutionInspection).mockImplementation(async (_context, workflowExecutionId, activityExecutionId) => ({ ...inspection([valueEvidence({
      name: "Secret",
      captureMode: "Payload",
      captureState: "payloadCaptured",
      isSensitive: true
    })]), workflowExecutionId, activityExecutionId }));
    vi.mocked(getActivityExecutionValuePayload).mockResolvedValue({
      evidenceId: "evidence-1",
      captureMode: "Payload",
      payload: "TOP_SECRET_RAW_VALUE"
    });

    const firstActivity = { ...activity, workflowExecutionId: "wf/a", activityExecutionId: "b" };
    const secondActivity = { ...activity, workflowExecutionId: "wf", activityExecutionId: "a/b" };
    const container = render(<WorkflowActivityExecutionDetails context={context} activity={firstActivity} activityCatalog={catalog} />);
    await new Promise(resolve => setTimeout(resolve, 0));

    expect(getActivityExecutionValuePayload).not.toHaveBeenCalled();
    expect(container.textContent).not.toContain("TOP_SECRET_RAW_VALUE");
    const showButton = [...container.querySelectorAll<HTMLButtonElement>("button")]
      .find(button => button.textContent === "Show captured value");
    expect(showButton).toBeDefined();
    showButton!.click();

    await waitFor(() => expect(container.textContent).toContain("TOP_SECRET_RAW_VALUE"));
    expect(getActivityExecutionValuePayload).toHaveBeenCalledTimes(1);

    rerender(<WorkflowActivityExecutionDetails context={context} activity={secondActivity} activityCatalog={catalog} />);
    await waitFor(() => expect(container.textContent).toContain("Show captured value"));
    expect(container.textContent).not.toContain("TOP_SECRET_RAW_VALUE");
    expect(getActivityExecutionValuePayload).toHaveBeenCalledTimes(1);
    const nextShowButton = [...container.querySelectorAll<HTMLButtonElement>("button")]
      .find(button => button.textContent === "Show captured value")!;
    nextShowButton.click();
    await waitFor(() => expect(getActivityExecutionValuePayload).toHaveBeenCalledTimes(2));
    expect(getActivityExecutionValuePayload).toHaveBeenLastCalledWith(
      context, "wf", "a/b", "evidence-1", "Payload", expect.any(AbortSignal));
  });

  it("does not request redacted, unavailable, metadata-only, off, or permission-required evidence", async () => {
    vi.mocked(getActivityExecutionInspection).mockResolvedValue(inspection([
      valueEvidence({ evidenceId: "redacted", name: "Redacted", captureMode: "Payload", captureState: "payloadCaptured", payload: "REDACTED_INLINE_SECRET", accessState: "redacted" }),
      valueEvidence({ evidenceId: "permission", name: "Needs permission", captureMode: "Payload", captureState: "payloadCaptured", payload: "NO_PERMISSION_INLINE_SECRET", accessState: "resolutionPermissionRequired" }),
      valueEvidence({ evidenceId: "permission-hidden", name: "Permission hidden", captureMode: "Payload", captureState: "payloadCaptured", payload: "PERMISSION_HIDDEN_INLINE_SECRET", accessState: "permissionHidden" }),
      valueEvidence({ evidenceId: "sensitive-permission", name: "Sensitive permission", captureMode: "Payload", captureState: "payloadCaptured", payload: "SENSITIVE_PERMISSION_SECRET", accessState: "resolutionPermissionRequired", isSensitive: true }),
      valueEvidence({ evidenceId: "metadata", name: "Metadata only", captureMode: "Metadata", captureState: "metadataOnly", payload: "METADATA_INLINE_SECRET", accessState: "unavailable", captureReason: "Policy is set to Metadata." }),
      valueEvidence({ evidenceId: "off", name: "Off", captureMode: "None", captureState: "notCaptured", payload: "OFF_INLINE_SECRET", accessState: "unavailable", captureReason: "Input capture is off." })
    ]));

    const container = render(<WorkflowActivityExecutionDetails context={context} activity={activity} activityCatalog={catalog} />);

    await waitFor(() => expect(container.textContent).toContain("Additional permission is required"));
    expect(container.textContent).toContain("Captured run data is hidden by permissions.");
    expect(container.textContent).toContain("Policy is set to Metadata.");
    expect(container.textContent).toContain("Input capture is off.");
    expect(container.textContent).not.toContain("INLINE_SECRET");
    expect(container.textContent).not.toContain("SENSITIVE_PERMISSION_SECRET");
    expect(container.textContent).not.toContain("PERMISSION_HIDDEN_INLINE_SECRET");
    expect(container.textContent).not.toContain("Show captured value");
    expect(getActivityExecutionValuePayload).not.toHaveBeenCalled();
  });

  it("cancels a payload request and drops its result when the selected activity changes", async () => {
    const oldSnapshot = valueEvidence({ evidenceId: "old-evidence" });
    vi.mocked(getActivityExecutionInspection).mockImplementation(async (_context, _workflowExecutionId, activityExecutionId) =>
      ({ ...inspection(activityExecutionId === "ae-1" ? [oldSnapshot] : []), activityExecutionId }));

    let resolvePayload!: (value: { evidenceId: string; captureMode: string; payload: unknown }) => void;
    let payloadSignal: AbortSignal | undefined;
    vi.mocked(getActivityExecutionValuePayload).mockImplementation((_context, _workflowExecutionId, _activityExecutionId, _evidenceId, _captureMode, signal) => {
      payloadSignal = signal;
      return new Promise(resolve => { resolvePayload = resolve; });
    });

    const container = render(<WorkflowActivityExecutionDetails context={context} activity={activity} activityCatalog={catalog} />);
    await waitFor(() => expect(getActivityExecutionValuePayload).toHaveBeenCalledTimes(1));
    expect(payloadSignal?.aborted).toBe(false);

    rerender(<WorkflowActivityExecutionDetails context={context} activity={{ ...activity, activityExecutionId: "ae-2" }} activityCatalog={catalog} />);
    await waitFor(() => expect(getActivityExecutionInspection).toHaveBeenCalledWith(context, "wf-1", "ae-2", expect.any(AbortSignal)));
    expect(payloadSignal?.aborted).toBe(true);
    resolvePayload({ evidenceId: "old-evidence", captureMode: "DiagnosticSnapshot", payload: "STALE_OLD_ACTIVITY_VALUE" });
    await new Promise(resolve => setTimeout(resolve, 0));

    expect(container.textContent).not.toContain("STALE_OLD_ACTIVITY_VALUE");
    expect(container.textContent).toContain("No declared inputs, pinned bindings, or recorded inputs are available for this execution.");
  });

  it("drops a resolved value after the same evidence is redacted by a refreshed host context", async () => {
    const refreshedContext = {} as StudioEndpointContext;
    vi.mocked(getActivityExecutionInspection)
      .mockResolvedValueOnce(inspection([valueEvidence()]))
      .mockResolvedValueOnce(inspection([valueEvidence({
        snapshot: { kind: "redacted", reason: "permission-changed" },
        accessState: "redacted",
        captureReason: "Captured run data is redacted."
      })]));

    let payloadSignal: AbortSignal | undefined;
    vi.mocked(getActivityExecutionValuePayload).mockImplementation(async (_context, _workflowExecutionId, _activityExecutionId, _evidenceId, _captureMode, signal) => {
      payloadSignal = signal;
      return { evidenceId: "evidence-1", captureMode: "DiagnosticSnapshot", payload: "VALUE_BEFORE_PERMISSION_CHANGE" };
    });

    const container = render(<WorkflowActivityExecutionDetails context={context} activity={activity} activityCatalog={catalog} />);
    await waitFor(() => expect(container.textContent).toContain("VALUE_BEFORE_PERMISSION_CHANGE"));

    rerender(<WorkflowActivityExecutionDetails context={refreshedContext} activity={activity} activityCatalog={catalog} />);
    await waitFor(() => expect(container.textContent).toContain("Captured run data is redacted."));

    expect(payloadSignal?.aborted).toBe(true);
    expect(container.textContent).not.toContain("VALUE_BEFORE_PERMISSION_CHANGE");
    expect(getActivityExecutionValuePayload).toHaveBeenCalledTimes(1);
  });

  it.each([
    ["metadata-only detail", "DiagnosticSnapshot", false],
    ["inline diagnostic", "DiagnosticSnapshot", true],
    ["inline payload", "Payload", true]
  ] as const)("handles loading and retry for %s evidence without using unauthorized inline fields", async (_label, captureMode, inline) => {
    vi.mocked(getActivityExecutionInspection).mockResolvedValue(inspection([valueEvidence({
      subject: "ActivityOutput", captureMode,
      captureState: captureMode === "Payload" ? "payloadCaptured" : "diagnosticSnapshotCaptured",
      ...(inline ? {
        payload: "INLINE_UNAUTHORIZED_VALUE",
        snapshot: { kind: "string", preview: "INLINE_UNAUTHORIZED_VALUE" }
      } : {})
    })]));
    let rejectPending!: (reason: unknown) => void;
    const pending = new Promise<{ evidenceId: string; captureMode: string; payload: unknown }>((_resolve, reject) => {
      rejectPending = reject;
    });
    vi.mocked(getActivityExecutionValuePayload)
      .mockImplementationOnce(() => pending)
      .mockResolvedValueOnce({ evidenceId: "evidence-1", captureMode, payload: "retried value" });

    const container = render(<WorkflowActivityExecutionDetails context={context} activity={activity} activityCatalog={catalog} />);

    await waitFor(() => expect(container.textContent).toContain("Resolving captured value..."));
    expect(container.textContent).not.toContain("INLINE_UNAUTHORIZED_VALUE");
    rejectPending(new Error("temporary payload service failure"));
    await waitFor(() => expect(container.textContent).toContain("temporary payload service failure"));
    expect(container.textContent).not.toContain("INLINE_UNAUTHORIZED_VALUE");
    const retryButton = [...container.querySelectorAll<HTMLButtonElement>("button")]
      .find(button => button.textContent === "Retry");
    expect(retryButton).toBeDefined();
    retryButton!.click();

    await waitFor(() => expect(container.textContent).toContain("retried value"));
    expect(getActivityExecutionValuePayload).toHaveBeenCalledTimes(2);
    expect(container.textContent).not.toContain("INLINE_UNAUTHORIZED_VALUE");
  });

  it.each(["visible", "allowed"])("preserves an authorized inline null payload with %s access", async accessState => {
    vi.mocked(getActivityExecutionInspection).mockResolvedValue(inspection([valueEvidence({
      captureMode: "Payload",
      captureState: "payloadCaptured",
      accessState,
      payload: null
    })]));

    const container = render(<WorkflowActivityExecutionDetails context={context} activity={activity} activityCatalog={catalog} />);

    await waitFor(() => expect(container.querySelector(".wf-runtime-input-value")?.textContent).toBe("null"));
    expect(getActivityExecutionValuePayload).not.toHaveBeenCalled();
  });

  it("wraps compact resolved Payload strings so narrow inspectors can show the entire value", async () => {
    const payload = "A compact captured value with enough content to span multiple lines in the narrow activity inspector.";
    vi.mocked(getActivityExecutionInspection).mockResolvedValue(inspection([valueEvidence({
      subject: "ActivityOutput", captureMode: "Payload", captureState: "payloadCaptured"
    })]));
    vi.mocked(getActivityExecutionValuePayload).mockResolvedValue({
      evidenceId: "evidence-1", captureMode: "Payload", payload
    });

    const container = render(<WorkflowActivityExecutionDetails context={context} activity={activity} activityCatalog={catalog} />);

    await waitFor(() => expect(container.querySelector(".wf-runtime-input-value")?.textContent).toBe(payload));
    expect(container.querySelector(".wf-runtime-input-value")?.classList.contains("wf-runtime-snapshot-value")).toBe(true);
  });

  it.each([undefined, "captured"] as const)("uses metadata-only captureState in the input summary with legacy state %s", async state => {
    vi.mocked(getActivityExecutionInspection).mockResolvedValue(inspection([valueEvidence({
      captureMode: "Metadata", captureState: "metadataOnly", state,
      accessState: "visible", payload: undefined, snapshot: null, captureReason: ""
    })]));

    const container = render(<WorkflowActivityExecutionDetails context={context} activity={activity} activityCatalog={catalog} />);

    await waitFor(() => expect([...container.querySelectorAll(".wf-input-inspection-content .wf-instance-note")].map(node => node.textContent).join(" ")).toContain("Metadata only"));
    expect(container.querySelector(".wf-input-inspection-value")?.textContent).toContain("Captured run data is metadata-only.");
  });

  it("reports absent input data without claiming a completed execution did not evaluate it", async () => {
    vi.mocked(getActivityExecutionInspection).mockResolvedValue(inspection([]));
    const declaredCatalog: ActivityCatalogItem[] = [{
      ...catalog[0]!, inputs: [{ referenceKey: "message-key", name: "Message", typeName: "System.String" }]
    }];
    const container = render(<WorkflowActivityExecutionDetails context={context} activity={activity} activityCatalog={declaredCatalog} />);

    await waitFor(() => expect(container.querySelector(".wf-input-inspection-value")?.textContent)
      .toContain("No evaluation data recorded"));
    expect(container.querySelector(".wf-input-inspection-value")?.textContent).not.toContain("Not evaluated");
  });

  it("shows authored source value as fallback when no runtime evaluation is recorded", async () => {
    vi.mocked(getActivityExecutionInspection).mockResolvedValue(inspection([]));
    const executableNodeFacts: ExecutableGraphNodeFacts = {
      executableNodeId: "node-1",
      authoredActivityId: "write-line",
      activityType: activity.activityType,
      activityTypeVersion: activity.activityTypeVersion,
      structureKind: null,
      structureDiagnostics: [],
      available: true,
      outputCaptures: [],
      authoredInputsAccess: "visible",
      authoredInputs: [
        {
          executableNodeId: "node-1",
          inputKey: "message-key",
          expressionType: "Literal",
          value: "rand-1",
          isSensitive: false
        }
      ],
      inputBindings: [],
      presentation: { nodeId: "write-line", displayName: "Write Line", description: null }
    };
    const declaredCatalog: ActivityCatalogItem[] = [{
      ...catalog[0]!, inputs: [{ referenceKey: "message-key", name: "Message", typeName: "System.String" }]
    }];
    const container = render(
      <WorkflowActivityExecutionDetails
        context={context}
        activity={activity}
        activityCatalog={declaredCatalog}
        executableNodeFacts={executableNodeFacts}
      />
    );

    await waitFor(() => expect(container.querySelector(".wf-input-inspection-authored-fallback")?.textContent).toContain("rand-1"));
    expect(container.querySelector(".wf-input-inspection-authored-fallback")?.textContent).toContain("Authored value");
    expect(container.querySelector(".wf-input-inspection-value")?.textContent).not.toContain("No evaluation data recorded");
  });

  it("shows authored portable expression source as fallback when no runtime evaluation is recorded", async () => {
    vi.mocked(getActivityExecutionInspection).mockResolvedValue(inspection([]));
    const executableNodeFacts: ExecutableGraphNodeFacts = {
      executableNodeId: "node-1",
      authoredActivityId: "write-line",
      activityType: activity.activityType,
      activityTypeVersion: activity.activityTypeVersion,
      structureKind: null,
      structureDiagnostics: [],
      available: true,
      outputCaptures: [],
      authoredInputsAccess: "visible",
      authoredInputs: [
        {
          executableNodeId: "node-1",
          inputKey: "message-key",
          expressionType: "JavaScript",
          value: {
            language: "JavaScript",
            source: "'rand-1'",
            resultType: { typeName: "System.String" },
            parameters: {},
            options: {},
            capabilityProfile: "binding-pure-v1"
          },
          isSensitive: false
        }
      ],
      inputBindings: [],
      presentation: { nodeId: "write-line", displayName: "Write Line", description: null }
    };
    const declaredCatalog: ActivityCatalogItem[] = [{
      ...catalog[0]!, inputs: [{ referenceKey: "message-key", name: "Message", typeName: "System.String" }]
    }];
    const container = render(
      <WorkflowActivityExecutionDetails
        context={context}
        activity={activity}
        activityCatalog={declaredCatalog}
        executableNodeFacts={executableNodeFacts}
      />
    );

    await waitFor(() => expect(container.querySelector(".wf-input-inspection-authored-fallback")?.textContent).toContain("'rand-1'"));
    expect(container.querySelector(".wf-input-inspection-authored-fallback")?.textContent).toContain("Authored value");
  });

  it("keeps compact input details independently controlled for punctuation-containing keys", async () => {
    vi.mocked(getActivityExecutionInspection).mockResolvedValue(inspection([]));
    const pairedCatalog: ActivityCatalogItem[] = [{
      ...catalog[0]!,
      inputs: [
        { referenceKey: "a.b", name: "First", typeName: "System.String" },
        { referenceKey: "a-b", name: "Second", typeName: "System.String" }
      ]
    }];
    const container = render(<WorkflowActivityExecutionDetails context={context} activity={activity} activityCatalog={pairedCatalog} />);
    await waitFor(() => expect(container.textContent).toContain("No outputs recorded."));

    const buttons = [...container.querySelectorAll<HTMLButtonElement>(".wf-input-inspection-info")];
    const ids = buttons.map(button => button.getAttribute("aria-controls"));
    expect(buttons).toHaveLength(2);
    expect(new Set(ids).size).toBe(2);
    expect(container.textContent).not.toContain("Source & diagnostics");
    for (const button of buttons) {
      const region = document.getElementById(button.getAttribute("aria-controls")!)!;
      const rowName = button.closest("[role=listitem]")?.querySelector("strong")?.textContent;
      expect(button.tagName).toBe("BUTTON");
      expect(button.getAttribute("aria-label")).toBe(`Technical details for ${rowName}`);
      expect(button.getAttribute("aria-expanded")).toBe("false");
      expect(region.hidden).toBe(true);
      expect(region.getAttribute("role")).toBe("region");
      expect(region?.querySelector("section")?.getAttribute("aria-label"))
        .toBe(`${rowName} authored source`);
      expect(region.querySelector("dd")?.textContent).toBe("System.String");
      expect(region.textContent).toContain("No runtime evaluation was recorded.");
    }

    flushSync(() => buttons[0]!.click());
    expect(buttons[0]!.getAttribute("aria-expanded")).toBe("true");
    expect(document.getElementById(ids[0]!)?.hidden).toBe(false);
    expect(document.getElementById(ids[1]!)?.hidden).toBe(true);
    buttons[0]!.focus();
    flushSync(() => buttons[0]!.dispatchEvent(new KeyboardEvent("keydown", { key: "Escape", bubbles: true, cancelable: true })));
    expect(buttons[0]!.getAttribute("aria-expanded")).toBe("false");
    expect(document.getElementById(ids[0]!)?.hidden).toBe(true);
    expect(document.activeElement).toBe(buttons[0]);

    rerender(<WorkflowActivityExecutionDetails context={context} activity={activity} activityCatalog={pairedCatalog} focusInputKey="a-b" />);
    await vi.waitFor(() => expect(document.activeElement).toBe(buttons[1]));
    const selectedTab = container.querySelector('[role="tablist"][aria-label="Activity execution details"] [aria-selected="true"]');
    expect(selectedTab?.getAttribute("data-tab-id")).toBe("inputs");
    expect(selectedTab?.textContent).toContain("Inputs");
    expect(buttons[1]!.getAttribute("aria-expanded")).toBe("true");
    expect(document.getElementById(ids[1]!)?.hidden).toBe(false);
  });

  it("shows the capture reason when input values were omitted by policy", async () => {
    vi.mocked(getActivityExecutionInspection).mockResolvedValue(inspection([
      {
        name: "Message",
        subject: "ActivityInput",
        captureMode: "None",
        state: "notCaptured",
        type: { typeName: "System.String" },
        capturedAt: "2026-07-09T10:00:01Z",
        payload: null,
        captureReason: "Input and output snapshots are omitted by default.",
        isSensitive: false,
        metadata: {}
      }
    ]));

    const container = render(<WorkflowActivityExecutionDetails context={context} activity={activity} activityCatalog={catalog} />);

    await waitFor(() => expect(container.textContent).toContain("Input and output snapshots are omitted by default."));
    expect(container.textContent).toContain("None");
    expect(container.textContent).not.toContain("null");
  });

  it("pairs run data with pinned authored source and structured compiled behavior", async () => {
    vi.mocked(getActivityExecutionInspection).mockResolvedValue(inspection([
      {
        name: "Message",
        subject: "ActivityInput",
        inputKey: "message-key",
        evaluationId: "invoke-1",
        phase: "invoke",
        sequence: 1,
        captureMode: "DiagnosticSnapshot",
        state: "captured",
        type: { typeName: "System.String" },
        capturedAt: "2026-07-09T10:00:01Z",
        snapshot: { kind: "string", preview: "Hello at runtime", length: 16, truncated: false },
        captureReason: "Diagnostic snapshot captured.",
        isSensitive: false,
        access: "visible",
        metadata: {}
      }
    ]));
    const executableNodeFacts: ExecutableGraphNodeFacts = {
      executableNodeId: "node-1",
      authoredActivityId: "write-line",
      activityType: activity.activityType,
      activityTypeVersion: activity.activityTypeVersion,
      structureKind: null,
      structureDiagnostics: [],
      available: true,
      outputCaptures: [],
      authoredInputsAccess: "visible",
      authoredInputs: [{ executableNodeId: "node-1", inputKey: "message-key", expressionType: "JavaScript", value: "variables.message" }],
      inputBindings: [{
        inputKey: "message-key",
        inputName: "Message",
        source: "Expression",
        expression: { language: "JavaScript", expression: "variables.message" },
        summary: "legacy summary must not render"
      }]
    };
    const expressionEditor: StudioExpressionEditorContribution = {
      id: "test.javascript",
      supports: context => context.syntax === "JavaScript",
      surfaces: {},
      sourceRenderer: {
        compact: ({ context }) => <strong>{String(context.value)}</strong>,
        expanded: ({ context }) => <strong>JavaScript source: {String(context.value)}</strong>
      }
    };
    const pairedCatalog: ActivityCatalogItem[] = [{
      ...catalog[0]!,
      inputs: [{ referenceKey: "message-key", name: "Message", displayName: "Message", typeName: "System.String" }]
    }];

    const container = render(
      <WorkflowActivityExecutionDetails
        context={context}
        activity={activity}
        activityCatalog={pairedCatalog}
        executableNodeFacts={executableNodeFacts}
        expressionEditors={[expressionEditor]}
      />
    );

    await waitFor(() => expect(container.textContent).toContain("Hello at runtime"));
    expect(container.textContent).toContain("Runtime values");
    expect(container.textContent).toContain("JavaScript source: variables.message");
    expect(container.textContent).toContain("Compiled binding (Expression)");
    expect(container.textContent).not.toContain("legacy summary must not render");
    expect([...container.querySelectorAll(".wf-instance-section > h4, .wf-instance-section > header h4")].map(item => item.textContent?.replace(/\d+$/, "")))
      .toEqual(expect.arrayContaining(["Inputs", "Outputs"]));
  });

  it("shows only the source of a canonical portable expression in run data", async () => {
    vi.mocked(getActivityExecutionInspection).mockResolvedValue(inspection([]));
    const definition = {
      language: "JavaScript",
      source: "args.response.status",
      resultType: { alias: "String", collectionKind: "Single" },
      parameters: {
        response: {
          kind: "ActivityResult",
          isOptional: true,
          producerNodeId: "customer-lookup",
          projectionKey: "status"
        }
      },
      options: { strict: true },
      capabilityProfile: "binding-readonly-v1"
    };
    const executableNodeFacts: ExecutableGraphNodeFacts = {
      executableNodeId: "node-1",
      authoredActivityId: "write-line",
      activityType: activity.activityType,
      activityTypeVersion: activity.activityTypeVersion,
      structureKind: null,
      structureDiagnostics: [],
      available: true,
      outputCaptures: [],
      authoredInputsAccess: "visible",
      authoredInputs: [{ executableNodeId: "node-1", inputKey: "message-key", expressionType: "JavaScript", value: definition }],
      inputBindings: []
    };
    const props = {
      context,
      activity,
      activityCatalog: [{ ...catalog[0]!, inputs: [{ referenceKey: "message-key", name: "Message", typeName: "System.String" }] }],
      executableNodeFacts
    };
    const container = render(<WorkflowActivityExecutionDetails {...props} />);

    await waitFor(() => expect(container.querySelector(".wf-input-inspection-expression code")?.textContent).toBe(definition.source));
    expect(container.textContent).not.toContain("[object Object]");

    const rendererValue = vi.fn();
    const sourceRenderer: StudioExpressionEditorContribution = {
      id: "test.portable-javascript-source",
      supports: source => source.syntax === "JavaScript",
      surfaces: {},
      sourceRenderer: {
        compact: () => null,
        expanded: ({ context: source }) => {
          rendererValue(source.value);
          return <output>Portable source: {String(source.value)}</output>;
        }
      }
    };
    rerender(<WorkflowActivityExecutionDetails {...props} expressionEditors={[sourceRenderer]} />);

    await waitFor(() => expect(container.textContent).toContain(`Portable source: ${definition.source}`));
    expect(rendererValue).toHaveBeenCalledWith(definition.source);
    expect(container.textContent).not.toContain("[object Object]");
  });

  it("labels an unavailable executable type without parsing its version as part of the name", async () => {
    vi.mocked(getActivityExecutionInspection).mockResolvedValue(inspection([]));
    const unavailableActivity = {
      ...activity,
      activityType: "executable-missing:Elsa.HttpEndpoint@1.1.0"
    };
    const container = render(
      <WorkflowActivityExecutionDetails context={context} activity={unavailableActivity} activityCatalog={[]} />
    );

    expect(container.querySelector(".wf-activity-overview-heading h4")?.textContent).toBe("HttpEndpoint");
    expect(container.querySelector(".wf-activity-overview-type > span")?.textContent).toBe(`HttpEndpoint v${activity.activityTypeVersion}`);
  });

  it("keeps authored source hidden when source access is denied while run data remains visible", async () => {
    vi.mocked(getActivityExecutionInspection).mockResolvedValue(inspection([{
      name: "Message",
      subject: "ActivityInput",
      inputKey: "message-key",
      evaluationId: "invoke-1",
      phase: "invoke",
      sequence: 1,
      captureMode: "DiagnosticSnapshot",
      state: "captured",
      type: { typeName: "System.String" },
      capturedAt: "2026-07-09T10:00:01Z",
      snapshot: { kind: "string", preview: "Allowed run data", length: 24, truncated: false },
      captureReason: "Captured.",
      isSensitive: false,
      access: "visible",
      metadata: {}
    }]));

    const sourceCanary = "permission-hidden-portable-source";
    const metadataCanary = "permission-hidden-portable-metadata";
    const renderedValues: unknown[] = [];
    const sourceRenderer: StudioExpressionEditorContribution = {
      id: "test.permission-hidden-portable-source",
      supports: source => source.syntax === "JavaScript",
      surfaces: {},
      sourceRenderer: {
        compact: () => null,
        expanded: ({ context: source }) => {
          renderedValues.push(source.value);
          return <output>{String(source.value)}</output>;
        }
      }
    };
    const container = render(
      <WorkflowActivityExecutionDetails
        context={context}
        activity={activity}
        expressionEditors={[sourceRenderer]}
        activityCatalog={[{ ...catalog[0]!, inputs: [{ referenceKey: "message-key", name: "Message", typeName: "System.String" }] }]}
        executableNodeFacts={{
          executableNodeId: "node-1",
          authoredActivityId: "write-line",
          activityType: activity.activityType,
          activityTypeVersion: activity.activityTypeVersion,
          structureKind: null,
          structureDiagnostics: [],
          available: true,
          outputCaptures: [],
          authoredInputsAccess: "permissionHidden",
          authoredInputs: [{
            executableNodeId: "node-1",
            inputKey: "message-key",
            expressionType: "JavaScript",
            value: {
              language: "JavaScript",
              source: sourceCanary,
              resultType: { alias: "String", collectionKind: "Single" },
              parameters: { response: { kind: "ActivityResult", projectionKey: metadataCanary } },
              options: { strict: true },
              capabilityProfile: "binding-readonly-v1"
            }
          }],
          inputBindings: []
        }}
      />
    );

    await waitFor(() => expect(container.textContent).toContain("Allowed run data"));
    expect(container.textContent).toContain("Authored source is hidden by source permissions.");
    expect(container.innerHTML).not.toContain(sourceCanary);
    expect(container.innerHTML).not.toContain(metadataCanary);
    expect(renderedValues).toEqual([]);
  });

  describe("a declared sensitive or secret-only input", () => {
    const authoredSource = "variables.storedWords";
    const sourceBinding = { inputKey: "token-key", inputName: "Token", source: "Expression", expression: { language: "JavaScript", expression: authoredSource } };
    const withheldBindingNote = "The compiled binding of a masked input is not shown.";

    const renderDeclaredInput = (
      declared: Partial<StudioActivityInputDescriptor>,
      authored: { expressionType: string; value: unknown; isSensitive?: boolean },
      inputBindings: ExecutableGraphNodeFacts["inputBindings"] = [],
      expressionEditors: StudioExpressionEditorContribution[] = []
    ) => {
      vi.mocked(getActivityExecutionInspection).mockResolvedValue(inspection([]));
      return render(
        <WorkflowActivityExecutionDetails
          context={context}
          activity={activity}
          expressionEditors={expressionEditors}
          activityCatalog={[{ ...catalog[0]!, inputs: [{ referenceKey: "token-key", name: "Token", typeName: "System.String", ...declared }] }]}
          executableNodeFacts={{
            executableNodeId: "node-1",
            authoredActivityId: "write-line",
            activityType: activity.activityType,
            activityTypeVersion: activity.activityTypeVersion,
            structureKind: null,
            structureDiagnostics: [],
            available: true,
            outputCaptures: [],
            authoredInputsAccess: "visible",
            authoredInputs: [{ executableNodeId: "node-1", inputKey: "token-key", ...authored }],
            inputBindings
          }}
        />
      );
    };

    it.each([
      ["sensitive", "JavaScript", { isSensitive: true }],
      ["sensitive", "Literal", { isSensitive: true }],
      ["password-hinted", "Literal", { uiHint: "password" }],
      ["secret-only", "JavaScript", { isCredential: true }],
      // Only the exact Secret syntax names a Secret Reference; a casing variant is just another source.
      ["sensitive", "secret", { isSensitive: true }],
      ["secret-only", "SECRET", { isCredential: true }],
      // Under the exact Secret syntax only a reference names a secret; a plain string names none.
      ["sensitive", "Secret", { isSensitive: true }],
      ["secret-only", "Secret", { isCredential: true }]
    ])("keeps the authored %s source hidden under %s when the backend did not flag the record", async (_label, expressionType, declared) => {
      const container = renderDeclaredInput(declared, { expressionType, value: authoredSource }, [sourceBinding]);

      const technical = openInputTechnicalDetails(container, "Token");
      expect(technical.textContent).toContain("Authored source is protected because this input is sensitive.");
      expect(container.innerHTML).not.toContain(authoredSource);
    });

    it.each([
      ["an object", { name: "api-tokens" }],
      ["JSON text", '{"name":"api-tokens"}']
    ])("names the Secret Reference a secret-only input is bound to, held as %s", async (_shape, value) => {
      const container = renderDeclaredInput({ isSensitive: true, isCredential: true }, { expressionType: "Secret", value });

      await waitFor(() => expect(container.textContent).toContain("api-tokens"));
      expect(openInputTechnicalDetails(container, "Token").textContent)
        .not.toContain("Authored source is protected because this input is sensitive.");
      // Nothing is withheld when there is no compiled binding.
      expect(container.textContent).not.toContain(withheldBindingNote);
    });

    const extraField = "extra-field-words";
    const carrying = { name: "api-tokens", rawValue: extraField };
    const compiledCarrying = { inputKey: "token-key", inputName: "Token", source: "SecretRead", reference: carrying };

    it.each([
      ["sensitive", "an object", { isSensitive: true }, carrying],
      ["sensitive", "JSON text", { isSensitive: true }, JSON.stringify(carrying)],
      ["secret-only", "an object", { isCredential: true }, carrying],
      ["secret-only", "JSON text", { isCredential: true }, JSON.stringify(carrying)]
    ])("shows only the name of a Secret Reference that carries another field, on a %s input held as %s", async (_kind, _shape, declared, value) => {
      const container = renderDeclaredInput(declared, { expressionType: "Secret", value }, [compiledCarrying]);

      await waitFor(() => expect(container.textContent).toContain("api-tokens"));
      expect(container.innerHTML).not.toContain(extraField);
      expect(container.textContent).toContain(withheldBindingNote);
    });

    // Prints everything the masked row hands it, as a source renderer for the Secret syntax from any module could.
    const secretSourceRenderer: StudioExpressionEditorContribution = {
      id: "test.secret-source",
      supports: context => context.syntax === "Secret",
      surfaces: {},
      sourceRenderer: {
        compact: ({ context }) => <output>{String(context.value)} {JSON.stringify(context)}</output>,
        expanded: ({ context }) => <output>Secret source: {String(context.value)} {JSON.stringify(context)}</output>
      }
    };

    it.each([
      ["an object", carrying],
      ["JSON text", JSON.stringify(carrying)]
    ])("hands a source renderer only the name of a masked input's Secret Reference held as %s", async (_shape, value) => {
      const container = renderDeclaredInput({ isSensitive: true }, { expressionType: "Secret", value }, [], [secretSourceRenderer]);

      await waitFor(() => expect(container.textContent).toContain("Secret source: api-tokens"));
      expect(container.innerHTML).not.toContain(extraField);
    });

    it("keeps a Secret Reference hidden when the backend flagged the record", async () => {
      const container = renderDeclaredInput({ isCredential: true }, { expressionType: "Secret", value: { name: "api-tokens" }, isSensitive: true });

      expect(openInputTechnicalDetails(container, "Token").textContent)
        .toContain("Authored source is protected because this input is sensitive.");
      expect(container.innerHTML).not.toContain("api-tokens");
    });
  });

  it.each([{ isSensitive: true }, { uiHint: "password" }, { isCredential: true }])(
    "protects captured values for a masked declaration even without the runtime sensitivity flag: %s", async declared => {
      vi.mocked(getActivityExecutionInspection).mockResolvedValue(inspection([valueEvidence({
        subject: "ActivityInput", inputKey: "token-key", name: "Token", isSensitive: false,
        accessState: "visible", snapshot: { kind: "string", preview: "PRIVATE_RUNTIME_VALUE", length: 21, truncated: false }
      })]));
      const container = render(<WorkflowActivityExecutionDetails
        context={context} activity={activity}
        activityCatalog={[{ ...catalog[0]!, inputs: [{ referenceKey: "token-key", name: "Token", typeName: "System.String", ...declared }] }]}
      />);
      await waitFor(() => expect(container.querySelector(".wf-input-inspection-value")?.textContent).toContain("Protected value"));
      expect(container.innerHTML).not.toContain("PRIVATE_RUNTIME_VALUE");
      expect(getActivityExecutionValuePayload).not.toHaveBeenCalled();
    }
  );

  it.each(["declaration", "authored source", "compiled binding"])(
    "requires an explicit reveal when %s marks a resolvable runtime value sensitive", async sensitivitySource => {
      vi.mocked(getActivityExecutionInspection).mockResolvedValue(inspection([valueEvidence({
        inputKey: "token-key", name: "Token", isSensitive: false
      })]));
      vi.mocked(getActivityExecutionValuePayload).mockResolvedValue({
        evidenceId: "evidence-1", captureMode: "DiagnosticSnapshot", payload: { kind: "string", preview: "REVEALED_ON_REQUEST" }
      });
      const container = render(<WorkflowActivityExecutionDetails
        context={context} activity={activity}
        activityCatalog={[{ ...catalog[0]!, inputs: [{ referenceKey: "token-key", name: "Token", typeName: "System.String", isSensitive: sensitivitySource === "declaration" }] }]}
        executableNodeFacts={{
          executableNodeId: "node-1", authoredActivityId: "write-line", activityType: activity.activityType, activityTypeVersion: activity.activityTypeVersion,
          structureKind: null, structureDiagnostics: [], available: true, outputCaptures: [], authoredInputsAccess: "visible",
          authoredInputs: [{ executableNodeId: "node-1", inputKey: "token-key", expressionType: "Literal", value: "PINNED_SECRET", isSensitive: sensitivitySource === "authored source" }],
          inputBindings: [{ inputKey: "token-key", inputName: "Token", source: "Literal", literal: "PINNED_SECRET", isSensitive: sensitivitySource === "compiled binding" }]
        }}
      />);
      await waitFor(() => expect(container.textContent).toContain("Show captured value"));
      expect(getActivityExecutionValuePayload).not.toHaveBeenCalled();
      expect(container.innerHTML).not.toContain("PINNED_SECRET");
      const reveal = [...container.querySelectorAll<HTMLButtonElement>("button")].find(button => button.textContent === "Show captured value")!;
      reveal.click();
      await waitFor(() => expect(container.querySelector(".wf-input-inspection-value")?.textContent).toContain("REVEALED_ON_REQUEST"));
      expect(getActivityExecutionValuePayload).toHaveBeenCalledTimes(1);
    }
  );

  it("keeps safe evaluation failure details visible on a sensitive input without exposing its value", async () => {
    vi.mocked(getActivityExecutionInspection).mockResolvedValue(inspection([valueEvidence({
      inputKey: "token-key", name: "Token", isSensitive: false, captureState: "captureFailed",
      failure: { code: "InputFailed", message: "The token could not be evaluated.", incidentId: "incident-token" },
      snapshot: { kind: "string", preview: "PRIVATE_RUNTIME_VALUE" }, payload: "PRIVATE_RUNTIME_VALUE"
    })]));
    const container = render(<WorkflowActivityExecutionDetails
      context={context} activity={activity}
      activityCatalog={[{ ...catalog[0]!, inputs: [{ referenceKey: "token-key", name: "Token", typeName: "System.String", isSensitive: true }] }]}
    />);
    await waitFor(() => expect(container.querySelector(".wf-input-inspection-value")?.textContent).toContain("The token could not be evaluated. Incident incident-token."));
    expect(container.innerHTML).not.toContain("PRIVATE_RUNTIME_VALUE");
    expect(getActivityExecutionValuePayload).not.toHaveBeenCalled();
  });

  it.each(["captureState", "state"])("blocks resolution for a failed sensitive capture reported through %s without a failure object", async stateField => {
    vi.mocked(getActivityExecutionInspection).mockResolvedValue(inspection([valueEvidence({
      captureState: undefined, state: undefined, [stateField]: "captureFailed",
      captureReason: "Capturing this value failed.", isSensitive: true
    })]));
    const container = render(<WorkflowActivityExecutionDetails context={context} activity={activity} activityCatalog={catalog} />);
    await waitFor(() => expect(container.querySelector(".wf-input-inspection-value")?.textContent).toContain("Capturing this value failed."));
    expect(getActivityExecutionValuePayload).not.toHaveBeenCalled();
    expect(container.textContent).not.toContain("Show captured value");
  });

  it.each(["unavailable", "redacted", "permissionHidden", "resolutionPermissionRequired"])(
    "preserves a failed capture incident only when its %s access permits a safe diagnostic", async accessState => {
      vi.mocked(getActivityExecutionInspection).mockResolvedValue(inspection([valueEvidence({
        captureState: "captureFailed", accessState,
        failure: { code: "CaptureFailed", message: "The capture failed.", incidentId: "incident-capture" },
        snapshot: { kind: "string", preview: "PRIVATE_RUNTIME_VALUE" }, payload: "PRIVATE_RUNTIME_VALUE"
      })]));
      const container = render(<WorkflowActivityExecutionDetails context={context} activity={activity} activityCatalog={catalog} />);
      await waitFor(() => expect(container.querySelector(".wf-input-inspection-value")).not.toBeNull());
      if (accessState === "unavailable") {
        expect(container.querySelector(".wf-input-inspection-value")?.textContent).toContain("The capture failed. Incident incident-capture.");
      } else {
        expect(container.textContent).not.toContain("incident-capture");
        expect(container.textContent).not.toContain("The capture failed.");
      }
      expect(container.innerHTML).not.toContain("PRIVATE_RUNTIME_VALUE");
      expect(getActivityExecutionValuePayload).not.toHaveBeenCalled();
    }
  );

  it("shows an empty state when no input snapshots exist", async () => {
    vi.mocked(getActivityExecutionInspection).mockResolvedValue(inspection([]));

    const container = render(<WorkflowActivityExecutionDetails context={context} activity={activity} activityCatalog={catalog} />);

    await waitFor(() => expect(container.textContent).toContain("No declared inputs, pinned bindings, or recorded inputs are available for this execution."));
    expect(container.textContent).toContain("No outputs recorded.");
  });

  it("says how to record inputs only while none are recorded", async () => {
    vi.mocked(getActivityExecutionInspection).mockResolvedValue(inspection([]));
    const withInput: ActivityCatalogItem[] = [{ ...catalog[0]!, inputs: [{ referenceKey: "message", name: "Message", typeName: "System.String" }] }];

    const container = render(<WorkflowActivityExecutionDetails context={context} activity={activity} activityCatalog={withInput} />);
    await waitFor(() => expect(container.textContent).toContain("No inputs recorded. A published workflow records step values only when"));

    vi.mocked(getActivityExecutionInspection).mockResolvedValue(inspection([valueEvidence({ name: "Message" })]));
    vi.mocked(getActivityExecutionValuePayload).mockResolvedValue({
      evidenceId: "evidence-1", captureMode: "DiagnosticSnapshot", payload: { kind: "string", preview: "Hello", length: 5, truncated: false }
    });
    const recorded = render(<WorkflowActivityExecutionDetails context={context} activity={activity} activityCatalog={withInput} />);
    await waitFor(() => expect(recorded.querySelector(".wf-input-inspection-value")).not.toBeNull());
    expect(recorded.textContent).not.toContain("No inputs recorded.");
    // The run did record, so the step simply returned nothing.
    await waitFor(() => expect(recorded.textContent).toContain("No outputs recorded."));
    expect(recorded.textContent).not.toContain("A published workflow records step values only when");
  });

  it("prioritizes an activity summary and copies every metadata value", async () => {
    vi.mocked(getActivityExecutionInspection).mockResolvedValue(inspection([]));
    const writeText = vi.fn<(value: string) => Promise<void>>().mockResolvedValue(undefined);
    installClipboard(writeText);

    const container = render(<WorkflowActivityExecutionDetails context={context} activity={activity} activityCatalog={catalog} />);
    const overview = container.querySelector<HTMLElement>(".wf-activity-overview")!;
    const overviewTab = container.querySelector<HTMLButtonElement>('[role="tablist"][aria-label="Activity execution details"] [aria-selected="true"]')!;
    const overviewPanel = document.getElementById(overviewTab.getAttribute("aria-controls")!)!;

    expect(overview.querySelector("h4")?.textContent).toBe("Write Line");
    expect(overviewPanel.querySelectorAll(".wf-activity-summary-grid .wf-activity-meta-item")).toHaveLength(3);
    const executionDetails = container.querySelector<HTMLElement>(".wf-activity-execution-details")!;
    expect(executionDetails.hasAttribute("open")).toBe(false);
    expect(executionDetails.querySelector("summary small")?.textContent).toBe("5 values");
    expect(executionDetails.querySelectorAll(".wf-activity-meta-item")).toHaveLength(5);
    expect(metadataValue(container, "Activity type")).toBe(`${activity.activityType}@${activity.activityTypeVersion}`);
    expect(container.querySelectorAll(".wf-copy-button")).toHaveLength(10);

    const executionIdCopy = container.querySelector<HTMLButtonElement>("[aria-label='Copy activity execution ID']")!;
    writeText.mockRejectedValueOnce(new Error("Clipboard unavailable"));
    executionIdCopy.click();
    await waitFor(() => expect(container.querySelector(".wf-copy-status")?.textContent).toContain("Could not copy activity execution ID."));
    expect(notifications.notify).not.toHaveBeenCalled();
    executionIdCopy.click();

    await waitFor(() => {
      expect(writeText).toHaveBeenCalledWith("ae-1");
      expect(notifications.notify).toHaveBeenCalledWith({ level: "success", title: "Copied activity execution ID." });
      expect(overview.querySelector(".wf-copy-status")).toBeNull();
    });
  });

  it("keeps the execution detail value count in sync when an attempt row is present", async () => {
    vi.mocked(getActivityExecutionInspection).mockResolvedValue({
      ...inspection([]),
      attempt: {
        attemptNumber: 2,
        firstAttemptActivityExecutionId: "ae-first",
        totalAttempts: 3
      }
    });

    const container = render(<WorkflowActivityExecutionDetails context={context} activity={activity} activityCatalog={catalog} />);
    const executionDetails = container.querySelector<HTMLElement>(".wf-activity-execution-details")!;

    await waitFor(() => expect(executionDetails.querySelector("summary small")?.textContent).toBe("6 values"));
    expect(executionDetails.querySelectorAll(".wf-activity-meta-item")).toHaveLength(6);
    expect(metadataValue(container, "Attempt")).toBe("2 of 3");
  });

  it("renders redaction, truncation, permission-hidden, and payload reference markers", async () => {
    vi.mocked(getActivityExecutionInspection).mockResolvedValue(inspection([
      {
        name: "Secret",
        subject: "ActivityInput",
        captureMode: "DiagnosticSnapshot",
        state: "captured",
        type: { typeName: "System.String" },
        capturedAt: "2026-07-09T10:00:01Z",
        snapshot: { kind: "redacted", reason: "sensitive-name", displayName: "Protected value" },
        captureReason: "Diagnostic snapshot captured.",
        isSensitive: true,
        metadata: {}
      },
      {
        name: "Archive",
        subject: "ActivityOutput",
        captureMode: "DiagnosticSnapshot",
        state: "captured",
        type: { typeName: "System.Byte[]" },
        capturedAt: "2026-07-09T10:00:02Z",
        snapshot: {
          kind: "payloadReference",
          referenceKind: "blob",
          referenceId: "rpr_1",
          displayName: "Large file",
          contentType: "application/zip",
          size: 128,
          resolution: { canResolve: false, reason: "Reference resolution is not available in this release." }
        },
        captureReason: "Diagnostic snapshot captured.",
        isSensitive: false,
        metadata: {}
      },
      {
        name: "Hidden",
        subject: "ActivityOutput",
        captureMode: "DiagnosticSnapshot",
        state: "captured",
        type: { typeName: "System.String" },
        capturedAt: "2026-07-09T10:00:03Z",
        snapshot: { kind: "permissionHidden", reason: "missing-permission", requiredPermission: "workflows.runtimeEvidence.viewSnapshots" },
        captureReason: "Hidden.",
        isSensitive: false,
        metadata: {}
      }
    ]));

    const container = render(<WorkflowActivityExecutionDetails context={context} activity={activity} activityCatalog={catalog} />);

    await waitFor(() => expect(container.textContent).toContain("redacted: sensitive-name"));
    expect(container.querySelector(".wf-input-inspection-value")?.textContent).toContain("redacted");
    expect(container.textContent).toContain("Large file");
    expect(container.textContent).toContain("application/zip");
    expect(container.textContent).toContain("Reference resolution is not available in this release.");
    expect(container.textContent).toContain("permission Hidden: missing-permission");
  });
});

it("rejects mismatched run data before resolving any value payload", async () => {
  vi.mocked(getActivityExecutionInspection).mockResolvedValue({ ...inspection([valueEvidence({ payload: "FOREIGN_VALUE" })]), activityExecutionId: "foreign" });
  const container = render(<WorkflowActivityExecutionDetails context={context} activity={activity} activityCatalog={catalog} />);
  await waitFor(() => expect(container.textContent).toContain("identity did not match"));
  expect(container.textContent).not.toContain("FOREIGN_VALUE");
  expect(getActivityExecutionValuePayload).not.toHaveBeenCalled();
});

it("retains confirmed evidence during a same-occurrence refresh and removes it immediately for another occurrence", async () => {
  vi.mocked(getActivityExecutionValuePayload).mockResolvedValue({ payload: "confirmed value" } as Awaited<ReturnType<typeof getActivityExecutionValuePayload>>);
  vi.mocked(getActivityExecutionInspection).mockResolvedValue(inspection([valueEvidence()]));
  const props = { context, activity, activityCatalog: catalog };
  const container = render(<WorkflowActivityExecutionDetails {...props} />);
  await waitFor(() => expect(container.textContent).toContain("confirmed value"));
  const value = container.querySelector(".wf-input-inspection-value");
  let release!: (value: ActivityExecutionInspection) => void;
  vi.mocked(getActivityExecutionInspection).mockImplementationOnce(() => new Promise(resolve => { release = resolve; }));
  rerender(<WorkflowActivityExecutionDetails {...props} refreshKey={1} />);
  expect(container.textContent).toContain("confirmed value");
  expect(container.querySelector(".wf-input-inspection-value")).toBe(value);
  vi.mocked(getActivityExecutionValuePayload).mockResolvedValue({ payload: "reconciled value" } as Awaited<ReturnType<typeof getActivityExecutionValuePayload>>);
  release(inspection([valueEvidence({ evidenceId: "new-evidence" })]));
  await waitFor(() => expect(container.textContent).toContain("reconciled value"));
  rerender(<WorkflowActivityExecutionDetails {...props} activity={{ ...activity, activityExecutionId: "another-occurrence" }} refreshKey={1} />);
  expect(container.textContent).not.toContain("reconciled value");
});

it("lets a slow occurrence inspection finish and coalesces intervening live revisions", async () => {
  const releases: Array<(value: ActivityExecutionInspection) => void> = [];
  vi.mocked(getActivityExecutionInspection).mockImplementation(() => new Promise(resolve => releases.push(resolve)));
  const props = { context, activity, activityCatalog: catalog };
  const container = render(<WorkflowActivityExecutionDetails {...props} />);
  for (let revision = 1; revision <= 5; revision++) rerender(<WorkflowActivityExecutionDetails {...props} refreshKey={revision} />);
  expect(getActivityExecutionInspection).toHaveBeenCalledTimes(1);
  expect(vi.mocked(getActivityExecutionInspection).mock.calls[0][3]?.aborted).toBe(false);
  releases[0](inspection([], ["First confirmed outcome"]));
  await waitFor(() => expect(container.textContent).toContain("First confirmed outcome"));
  await waitFor(() => expect(getActivityExecutionInspection).toHaveBeenCalledTimes(2));
  releases[1](inspection([], ["Newest confirmed outcome"]));
  await waitFor(() => expect(container.textContent).toContain("Newest confirmed outcome"));
  expect(getActivityExecutionInspection).toHaveBeenCalledTimes(2);
});

it.each(["occurrence", "workflow", "endpoint"])("cancels a queued inspection when its %s identity changes", async change => {
  let release!: (value: ActivityExecutionInspection) => void;
  vi.mocked(getActivityExecutionInspection).mockImplementationOnce(() => new Promise(resolve => { release = resolve; }));
  const props = { context, activity, activityCatalog: catalog };
  const container = render(<WorkflowActivityExecutionDetails {...props} />);
  rerender(<WorkflowActivityExecutionDetails {...props} refreshKey={1} />);
  const oldSignal = vi.mocked(getActivityExecutionInspection).mock.calls[0][3];
  const nextActivity = { ...activity, ...(change === "occurrence" ? { activityExecutionId: "new-occurrence" }
    : change === "workflow" ? { workflowExecutionId: "new-run" } : {}) };
  vi.mocked(getActivityExecutionInspection).mockResolvedValue({ ...inspection([], ["Current context outcome"]),
    activityExecutionId: nextActivity.activityExecutionId, workflowExecutionId: nextActivity.workflowExecutionId });
  rerender(<WorkflowActivityExecutionDetails {...props} context={change === "endpoint" ? { ...context } : context} activity={nextActivity} refreshKey={1} />);
  expect(oldSignal?.aborted).toBe(true);
  await waitFor(() => expect(container.textContent).toContain("Current context outcome"));
  release(inspection([], ["Obsolete context outcome"]));
  await new Promise(resolve => setTimeout(resolve, 0));
  expect(container.textContent).not.toContain("Obsolete context outcome");
  expect(getActivityExecutionInspection).toHaveBeenCalledTimes(2);
});

it.each([false, true])("keeps other evidence available when a partial response omits incidents (compact: %s)", async compact => {
  const partial = inspection([], ["Confirmed outcome"]);
  Reflect.deleteProperty(partial, "incidents");
  vi.mocked(getActivityExecutionInspection).mockResolvedValue(partial);
  const container = render(<WorkflowActivityExecutionDetails context={context} activity={activity} activityCatalog={catalog} compact={compact} />);
  await waitFor(() => expect(container.textContent).toContain("Incident details are unavailable for this execution."));
  expect(container.textContent).toContain("Confirmed outcome");
  expect(container.textContent).not.toContain("No incidents recorded for this execution.");
});

it("uses the next occurrence's prepared value immediately after retrying a previous value", async () => {
  const snapshot = valueEvidence({ inputKey: "Value" });
  const prepared: PreparedAttachedExecution = { contextIdentity: runtimeValueContextId(context), workflowExecutionId: activity.workflowExecutionId,
    execution: activity, inspection: inspection([snapshot]), values: new Map([[runtimeValuePayloadKey(snapshot), { status: "failed", error: "Unavailable" }]]) };
  const container = render(<WorkflowActivityExecutionDetails context={context} activity={activity} activityCatalog={catalog} prepared={prepared} />);
  vi.mocked(getActivityExecutionValuePayload).mockResolvedValue({ evidenceId: snapshot.evidenceId!, captureMode: snapshot.captureMode,
    payload: { kind: "string", preview: "Retried previous value" } });
  const retry = [...container.querySelectorAll("button")].find(button => button.textContent === "Retry")!;
  flushSync(() => retry.click());
  await waitFor(() => expect(container.textContent).toContain("Retried previous value"));
  const next = { ...activity, activityExecutionId: "next-occurrence" };
  const nextPrepared: PreparedAttachedExecution = { ...prepared, execution: next,
    inspection: { ...inspection([snapshot]), activityExecutionId: next.activityExecutionId },
    values: new Map([[runtimeValuePayloadKey(snapshot), { status: "ready", payload: { kind: "string", preview: "Prepared next value" } }]]) };
  rerender(<WorkflowActivityExecutionDetails context={context} activity={next} activityCatalog={catalog} prepared={nextPrepared} />);
  expect(container.textContent).toContain("Prepared next value");
  expect(container.textContent).not.toContain("Resolving captured value");
  expect(getActivityExecutionValuePayload).toHaveBeenCalledTimes(1);
  const returningPrepared: PreparedAttachedExecution = { ...prepared, values: new Map([[runtimeValuePayloadKey(snapshot),
    { status: "ready", payload: { kind: "string", preview: "Prepared returning value" } }]]) };
  rerender(<WorkflowActivityExecutionDetails context={context} activity={activity} activityCatalog={catalog} prepared={returningPrepared} />);
  expect(container.textContent).toContain("Prepared returning value");
  expect(container.textContent).not.toContain("Resolving captured value");
  expect(getActivityExecutionValuePayload).toHaveBeenCalledTimes(1);
});

it("requires a fresh sensitive reveal after navigating away and back with prepared evidence", async () => {
  const snapshot = valueEvidence({ inputKey: "Secret", name: "Secret", isSensitive: true });
  const prepare = (value: ActivityExecutionStateSummary): PreparedAttachedExecution => ({ contextIdentity: runtimeValueContextId(context),
    workflowExecutionId: value.workflowExecutionId, execution: value,
    inspection: { ...inspection([snapshot]), activityExecutionId: value.activityExecutionId }, values: new Map() });
  const next = { ...activity, activityExecutionId: "next-occurrence" };
  const container = render(<WorkflowActivityExecutionDetails context={context} activity={activity} activityCatalog={catalog} prepared={prepare(activity)} />);
  vi.mocked(getActivityExecutionValuePayload).mockResolvedValue({ evidenceId: snapshot.evidenceId!, captureMode: snapshot.captureMode,
    payload: { kind: "string", preview: "TOP_SECRET_RAW_VALUE" } });
  const show = [...container.querySelectorAll("button")].find(button => button.textContent === "Show captured value")!;
  flushSync(() => show.click());
  await waitFor(() => expect(container.textContent).toContain("TOP_SECRET_RAW_VALUE"));
  rerender(<WorkflowActivityExecutionDetails context={context} activity={next} activityCatalog={catalog} prepared={prepare(next)} />);
  expect(container.textContent).not.toContain("TOP_SECRET_RAW_VALUE");
  rerender(<WorkflowActivityExecutionDetails context={context} activity={activity} activityCatalog={catalog} prepared={prepare(activity)} />);
  expect(container.textContent).not.toContain("TOP_SECRET_RAW_VALUE");
  expect(container.textContent).toContain("Show captured value");
  expect(getActivityExecutionValuePayload).toHaveBeenCalledTimes(1);
});

describe("WorkflowIncidentList", () => {
  it("renders a full stack trace disclosure when incident metadata includes one", () => {
    const stackTrace = "System.InvalidOperationException: No value\n   at Elsa.Tests.WriteLine.Execute()";
    const container = render(<WorkflowIncidentList incidents={[{ ...incident, metadata: { stackTrace } }]} />);

    const details = container.querySelector(".wf-incident-stacktrace");
    expect(details).not.toBeNull();
    expect(details?.textContent).toContain("System.InvalidOperationException: No value");
    expect(details?.querySelector("pre")?.textContent).toBe(stackTrace);
  });

  it("does not render a stack trace disclosure when none is available", () => {
    const container = render(<WorkflowIncidentList incidents={[incident]} />);

    expect(container.querySelector(".wf-incident-stacktrace")).toBeNull();
    expect(container.querySelector(".wf-incident-technical-details")).not.toBeNull();
    expect(container.textContent).toContain("Input failed to evaluate.");
  });
});

describe("getIncidentStackTrace", () => {
  it("prefers direct stack trace fields over metadata", () => {
    expect(getIncidentStackTrace({
      ...incident,
      stackTrace: "direct stack",
      metadata: { stackTrace: "metadata stack" }
    })).toBe("direct stack");
  });

  it("reads runtime stack trace metadata keys", () => {
    expect(getIncidentStackTrace({
      ...incident,
      metadata: { "runtime.faultStackTrace": "runtime stack" }
    })).toBe("runtime stack");
  });
});

describe("formatSnapshotPayload", () => {
  it("formats structured payloads as readable JSON", () => {
    expect(formatSnapshotPayload({ message: "hello", count: 2 })).toBe("{\n  \"message\": \"hello\",\n  \"count\": 2\n}");
  });
});

describe("buildInstanceCanvas", () => {
  // ForEach whose Body holds a Flowchart with two leaves — the editor's descend policy must apply to
  // run inspection too: entering Body shows the flowchart's contents, not a one-node canvas.
  const innerFlowchart = flowchartNode("fc-inner", [leafNode("wl-1"), leafNode("wl-2")]);
  const foreach = forEachNode("fe-1", innerFlowchart);
  const root = flowchartNode("fc-root", [foreach]);
  const instanceCatalog = [writeLine, flowchartActivity, forEachActivity];

  const definitionVersion: WorkflowDefinitionVersionDetails = {
    id: "def-v1",
    version: "1.0.0",
    definition: { id: "def-1", name: "Test", description: null, createdAt: "2026-07-09T10:00:00Z", lastModifiedAt: "2026-07-09T10:00:00Z" },
    state: { rootActivity: root },
    layout: []
  };

  const instanceDetails = (activities: ActivityExecutionStateSummary[]): WorkflowInstanceDetails => ({
    instance: {} as WorkflowInstanceDetails["instance"],
    activities,
    incidents: []
  });

  function enterForEachBody() {
    const navigated: ScopeFrame[][] = [];
    const canvas = buildInstanceCanvas(definitionVersion, instanceCatalog, instanceDetails([]), null, [], frames => navigated.push(frames));
    const feNode = canvas.nodes.find(node => node.id === "fe-1")!;
    feNode.data.onEnterSlot!(feNode.data.childSlots[0]);
    expect(navigated).toHaveLength(1);
    return navigated[0];
  }

  it("locates secondary root-slot evidence and renders its owning nested graph read-only", () => {
    const root = ifNode("if-root", leafNode("sibling"), innerFlowchart);
    const catalog = [...instanceCatalog, ifActivity];
    const path = findNodeScopePath(root, "wl-2", node => node.nodeId, catalog)!;
    expect(path).not.toBeNull();
    const version = { ...definitionVersion, state: { rootActivity: root } };
    const before = structuredClone(version);
    const canvas = buildInstanceCanvas(version, catalog, instanceDetails([]), null, path, () => {});
    expect(canvas.nodes.map(node => node.id).sort()).toEqual(["wl-1", "wl-2"]);
    expect(canvas.nodes.every(node => node.draggable === false && node.deletable === false)).toBe(true);
    expect(version).toEqual(before);
  });

  it("descends through a single flowchart Body child on slot entry", () => {
    const frames = enterForEachBody();

    // Hidden descent hop through the ForEach, visible leaf frame on the flowchart carrying the crumb.
    expect(frames.map(frame => ({ ownerNodeId: frame.ownerNodeId, label: frame.label }))).toEqual([
      { ownerNodeId: "fe-1", label: "" },
      { ownerNodeId: "fc-inner", label: "For Each / Body" }
    ]);

    const descended = buildInstanceCanvas(definitionVersion, instanceCatalog, instanceDetails([]), null, frames, () => {});
    expect(descended.nodes.map(node => node.id).sort()).toEqual(["wl-1", "wl-2"]);
  });

  it("renders the compact executable BPMN projection with exact incident navigation", () => {
    const child: WorkflowExecutableNode = {
      executableNodeId: "compiled-writer",
      authoredActivityId: "authored-writer",
      activityType: writeLine.activityTypeKey,
      activityTypeVersion: "1.0.0",
      structureKind: null,
      inputBindings: [],
      childSlots: []
    };
    const executable: WorkflowExecutableNode = {
      ...child,
      executableNodeId: "compiled-bpmn",
      authoredActivityId: "authored-bpmn",
      activityType: bpmnActivity.activityTypeKey,
      structureKind: bpmnStructureKind,
      childSlots: [{ name: "Bpmn.Activities", activities: [child] }],
      bpmnStructure: {
        elements: [
          { elementId: "start", elementType: "startEvent" },
          { elementId: "task", elementType: "task", childNodeId: "compiled-writer" },
          { elementId: "end", elementType: "endEvent" }
        ],
        sequenceFlows: [{ flowId: "start-task", sourceRef: "start", targetRef: "task" }]
      }
    };
    const catalog = [...instanceCatalog, bpmnActivity];
    const graph = buildExecutableActivityGraph(executable, catalog);
    const failedActivity = {
      ...activity,
      executableNodeId: child.executableNodeId,
      authoredActivityId: child.authoredActivityId,
      status: "Scheduled",
      startedAt: null,
      completedAt: null,
      incidentIds: [incident.incidentId]
    };
    const details = {
      ...instanceDetails([failedActivity]),
      incidents: [{ ...incident, executableNodeId: child.executableNodeId }]
    };
    const opened: Array<{ incidentId: string; nodeId?: string | null }> = [];
    const canvas = buildInstanceCanvas(
      { ...definitionVersion, state: { rootActivity: graph.root } }, catalog, details,
      failedActivity.activityExecutionId, [], () => {},
      (incidentId, nodeId) => opened.push({ incidentId, nodeId }), details.activities, graph
    );

    expect(canvas.nodes.map(node => node.id)).toEqual(["start", "task", "end"]);
    const task = canvas.nodes.find(node => node.id === "task")!;
    expect(task.data.runtimeNodeId).toBe("authored-writer");
    expect(task.data.runtime).toMatchObject({
      status: "Scheduled", activityExecutionId: activity.activityExecutionId,
      incidentCount: 1, hasBlockingIncident: true, selected: true
    });
    task.data.onIncidentClick!(incident.incidentId);
    expect(opened).toEqual([{ incidentId: incident.incidentId, nodeId: "authored-writer" }]);
    expect(canvas.nodes.find(node => node.id === "start")?.data.runtime).toBeUndefined();
    expect(canvas.nodes.find(node => node.id === "end")?.data.runtime).toBeUndefined();
  });

  it("uses frozen BPMN activity labels in the historical run canvas", () => {
    const bpmnRoot: ActivityNode = {
      nodeId: "bpmn-root",
      activityVersionId: "bpmn@1",
      inputs: [],
      outputs: [],
      structure: {
        kind: bpmnStructureKind,
        schemaVersion: "1.0.0",
        payload: {
          elements: [
            { elementId: "frozen-task", elementType: "task", childNodeId: "node-frozen" },
            { elementId: "named-task", elementType: "task", name: "BPMN element name", childNodeId: "node-named" }
          ],
          sequenceFlows: [],
          activities: [leafNode("node-frozen"), leafNode("node-named")]
        }
      }
    };
    const version: WorkflowDefinitionVersionDetails = {
      ...definitionVersion,
      state: { rootActivity: bpmnRoot },
      activityPresentation: [{ nodeId: "node-frozen", displayName: "Frozen run label" }]
    };

    const canvas = buildInstanceCanvas(version, instanceCatalog, instanceDetails([]), null, [], () => {});

    expect(canvas.nodes.find(node => node.id === "frozen-task")?.data.label).toBe("Frozen run label");
    expect(canvas.nodes.find(node => node.id === "named-task")?.data.label).toBe("BPMN element name");
  });

  it("gives an unsupported scope owner no slot navigation, matching the editor's static placeholder", () => {
    // A leaf activity as root has no structure and no slots, so its designer support is "unsupported"
    // and the viewer renders the one-node placeholder canvas.
    const unsupportedVersion: WorkflowDefinitionVersionDetails = { ...definitionVersion, state: { rootActivity: leafNode("leaf-root") } };
    const navigated: ScopeFrame[][] = [];
    const canvas = buildInstanceCanvas(unsupportedVersion, instanceCatalog, instanceDetails([]), null, [], frames => navigated.push(frames));

    const placeholder = canvas.nodes.find(node => node.id === "leaf-root")!;
    // No child slots → the graph renders no badges, so slot entry is unreachable through the UI…
    expect(placeholder.data.childSlots).toEqual([]);
    // …and even a forced call plans no navigation (planSlotNavigation returns null for a slot the
    // owner does not expose), mirroring the editor's disabled badges on unsupported designers.
    placeholder.data.onEnterSlot!({ id: "bogus", label: "Bogus", property: "bogus", cardinality: "single", mode: "generic", activities: [] });
    expect(navigated).toEqual([]);
  });

  it("attaches run data overlays inside the descended canvas", () => {
    const frames = enterForEachBody();
    const execution: ActivityExecutionStateSummary = { ...activity, executableNodeId: "wl-1", authoredActivityId: "wl-1" };

    const descended = buildInstanceCanvas(definitionVersion, instanceCatalog, instanceDetails([execution]), null, frames, () => {});
    const overlaid = descended.nodes.find(node => node.id === "wl-1")!;
    expect(overlaid.data.runtime?.status).toBe("Completed");
    expect(descended.nodes.find(node => node.id === "wl-2")!.data.runtime).toBeUndefined();
  });

  it("maps an exact activity inspection beyond the summary page onto its authored graph node", async () => {
    const targetIncident = {
      ...incident,
      activityExecutionId: "older-execution",
      executableNodeId: "compiled-wl-1"
    };
    const details: WorkflowInstanceDetails = {
      ...instanceDetails([]),
      instance: { workflowExecutionId: "wf-1" } as WorkflowInstanceDetails["instance"],
      activityNextContinuationToken: "next-activity-page",
      incidents: [targetIncident]
    };
    const exactInspection = {
      ...inspection([]),
      workflowStateEffects: ["outputs"],
      workflowStateEffectReceipts: [{ attemptId: "accepted-attempt", acceptedAt: "2026-07-09T10:00:01Z", transition: "Completion" as const, kinds: ["outputs"] }],
      activityExecutionId: "older-execution",
      workflowExecutionId: "wf-1",
      executableNodeId: "compiled-wl-1",
      authoredActivityId: "wl-1",
      incidents: [{ ...incident, incidentId: targetIncident.incidentId }],
      bookmarks: ["bookmark-1", "bookmark-2"].map(bookmarkId => ({
        bookmarkId,
        resumeTargetId: "target",
        stimulusType: "timer",
        stimulusHash: "sha256:timer",
        createdAt: "2026-07-09T10:00:01Z",
        metadata: {}
      }))
    };
    expect(activityExecutionSummaryFromInspection(exactInspection)).toMatchObject({
      workflowStateEffects: exactInspection.workflowStateEffects,
      workflowStateEffectReceipts: exactInspection.workflowStateEffectReceipts,
      bookmarkCount: 2,
      bookmarkIds: ["bookmark-1", "bookmark-2"]
    });
    const loaded = await loadActiveIncidentActivitySummaries(details, async () => exactInspection);
    const frames = enterForEachBody()!;
    const descended = buildInstanceCanvas(
      definitionVersion,
      instanceCatalog,
      details,
      null,
      frames,
      () => {},
      undefined,
      combineActivityExecutions(details.activities, loaded.activities)
    );

    expect(loaded.incomplete).toBe(false);
    expect(loaded.activities[0]).toMatchObject({
      bookmarkCount: 2,
      bookmarkIds: ["bookmark-1", "bookmark-2"],
      incidentCount: 1,
      incidentIds: [targetIncident.incidentId]
    });
    expect(combineActivityExecutions([
      { ...activity, activityExecutionId: "older-execution", incidentCount: 0, incidentIds: ["stale-id"] }
    ], loaded.activities)[0]).toMatchObject({
      incidentCount: 1,
      incidentIds: [targetIncident.incidentId]
    });
    expect(descended.nodes.find(node => node.id === "wl-1")?.data.runtime).toMatchObject({
      primaryIncidentId: targetIncident.incidentId,
      hasBlockingIncident: true
    });
  });

  it("renders a projected Flowchart connection as a focusable, named run-canvas edge", () => {
    const connectedRoot = flowchartNode("fc-connected", [leafNode("wl-1"), leafNode("wl-2")]);
    connectedRoot.structure = {
      ...connectedRoot.structure!,
      payload: {
        ...connectedRoot.structure!.payload,
        connections: [{ source: { nodeId: "wl-1", port: "Done" }, target: { nodeId: "wl-2" } }]
      }
    };
    const connectedVersion: WorkflowDefinitionVersionDetails = {
      ...definitionVersion,
      state: { rootActivity: connectedRoot },
      layout: [{ nodeId: "wl-1", x: 100, y: 120 }, { nodeId: "wl-2", x: 480, y: 120 }]
    };

    const canvas = buildInstanceCanvas(connectedVersion, instanceCatalog, instanceDetails([]), null, [], () => {});

    expect(canvas.nodes.map(node => ({ id: node.id, position: node.position }))).toEqual([
      { id: "wl-1", position: { x: 100, y: 120 } },
      { id: "wl-2", position: { x: 480, y: 120 } }
    ]);
    expect(canvas.edges).toHaveLength(1);
    expect(canvas.edges[0]).toMatchObject({
      source: "wl-1",
      target: "wl-2",
      sourceHandle: "Done",
      focusable: true,
      ariaRole: "button",
      ariaLabel: "Connection from Write Line (wl-1), Done output, to Write Line (wl-2). Not selected.",
      domAttributes: { "aria-pressed": false }
    });
  });
});


it("keeps captured values unmounted while an activity journal is being inspected until Inputs is opened", async () => {
  vi.mocked(getActivityExecutionInspection).mockResolvedValue(inspection([valueEvidence({ name: "Private input preview", captureMode: "DiagnosticSnapshot", accessState: "visible", snapshot: { kind: "string", preview: "permitted preview", length: 17, truncated: false } })]));
  const container = render(<WorkflowActivityExecutionDetails context={context} activity={activity} activityCatalog={catalog} initialView="events" />);
  await vi.waitFor(() => expect(container.querySelector("[aria-label='Activity journal']")).toBeTruthy());
  expect(container.textContent).not.toContain("Private input preview"); expect(container.textContent).not.toContain("permitted preview");
  expect(getActivityExecutionValuePayload).not.toHaveBeenCalled();
  const inputsTab = container.querySelector<HTMLButtonElement>('[data-tab-id="inputs"]');
  flushSync(() => inputsTab!.click());
  await vi.waitFor(() => expect(container.textContent).toContain("Private input preview"));
  expect(getActivityExecutionValuePayload).not.toHaveBeenCalled();
});
