import { flushSync } from "react-dom";
import { createRoot, type Root } from "react-dom/client";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { WorkflowRuntimePanel } from "../workflow-editor/editorPanels";
import { AttachedTestRunControls } from "../workflow-editor/AttachedTestRunControls";
import type { EditorRunCanvas } from "../workflow-editor/useEditorRunCanvas";
import type { WorkflowInstanceSummary, WorkflowTestRunView } from "../workflowTypes";
import type { TestRunObservation } from "../workflow-editor/useTestRunObservation";

let container: HTMLDivElement;
let root: Root;
const receipt: WorkflowTestRunView = {
  testRunId: "test-run-exact", definitionId: "definition-1", definitionVersionId: "draft:1",
  artifactId: "artifact/exact value", workflowExecutionId: "execution-exact",
  status: "DispatchAccepted", commandDispatchStatus: "Accepted"
};

function observation(status: string, extra: Partial<TestRunObservation> = {}, instance: Partial<WorkflowInstanceSummary> = {}): TestRunObservation {
  return {
    details: { instance: { status, workflowExecutionId: receipt.workflowExecutionId, artifactId: receipt.artifactId, ...instance } },
    status: "connected", waits: [], waitsLoading: false, waitsError: "", error: "",
    ...extra
  } as TestRunObservation;
}

beforeEach(() => {
  container = document.createElement("div"); document.body.appendChild(container);
  root = createRoot(container);
});
afterEach(() => { flushSync(() => root.unmount()); container.remove(); vi.restoreAllMocks(); });

describe("Runtime panel information hierarchy", () => {
  it("keeps pending cancellation visible until Runtime confirms a terminal execution", () => {
    flushSync(() => root.render(<WorkflowRuntimePanel testRun={{ ...receipt, status: "StopRequested" }} observation={observation("Running")} onOpenRun={() => {}} />));
    expect(container.querySelector(".studio-status-chip")?.textContent).toBe("Stopping");
    expect(container.querySelector(".wf-runtime-outcome")?.textContent).toContain("Waiting for runtime confirmation");
    flushSync(() => root.render(<WorkflowRuntimePanel testRun={{ ...receipt, status: "StopRequested" }} observation={observation("Cancelled")} onOpenRun={() => {}} />));
    expect(container.querySelector(".studio-status-chip")?.textContent).toBe("Cancelled");
  });

  it("reports a stopped prepared test without a root as stopped", () => {
    flushSync(() => root.render(<WorkflowRuntimePanel testRun={{ ...receipt, status: "Stopped", workflowExecutionId: null }} onOpenRun={() => {}} />));
    expect(container.querySelector(".studio-status-chip")?.textContent).toBe("Stopped");
    expect(container.querySelector(".wf-runtime-outcome")?.textContent).not.toContain("Waiting");
  });

  it("reports an Ephemeral completion without exposing an execution link", () => {
    flushSync(() => root.render(<WorkflowRuntimePanel testRun={{ ...receipt, status: "CompletedWithoutRecord", workflowExecutionId: null }} onOpenRun={() => {}} />));
    expect(container.querySelector(".studio-status-chip")?.textContent).toBe("Completed");
    expect(container.querySelector(".wf-runtime-outcome")?.textContent).toContain("completed without an execution record");
    expect([...container.querySelectorAll("button")].map(button => button.textContent)).not.toContain("Open run");
  });

  it.each([["DispatchDeferred", "Deferred"], ["DispatchRejected", "Rejected"], ["FutureState", "FutureState"]])("does not label %s as accepted", (status, expected) => {
    flushSync(() => root.render(<WorkflowRuntimePanel testRun={{ ...receipt, status, commandDispatchStatus: null }} onOpenRun={() => {}} />));
    expect(container.querySelector(".studio-status-chip")?.textContent).toBe(expected);
    expect(container.querySelector(".wf-runtime-outcome")?.textContent).not.toContain("Test accepted");
  });

  it("prefers observed runtime counts and incidents over an earlier dispatch receipt", () => {
    flushSync(() => root.render(<WorkflowRuntimePanel testRun={{ ...receipt, activityCount: 0, incidentCount: 0 }}
      observation={observation("Completed", {}, { activityCount: 9, incidentCount: 3 })} onOpenRun={() => {}} />));
    expect(container.querySelector(".wf-runtime-incident-warning")?.textContent).toContain("3 incidents");
    expect(container.textContent).toContain("9 activities");
    expect(container.textContent).not.toContain("0 incidents");
  });

  it("leaves counts a host does not report out of Run details", () => {
    flushSync(() => root.render(<WorkflowRuntimePanel testRun={receipt} observation={observation("Completed", {}, { activityCount: null, incidentCount: null })} onOpenRun={() => {}} />));
    expect(container.querySelector(".wf-runtime-details button[aria-expanded]")?.textContent).toContain("Run details");
    expect(container.textContent).not.toMatch(/\d+ activit|\d+ incident/);
  });

  it("leads with confirmed execution and reveals exact copyable IDs on demand", async () => {
    const writeText = vi.fn().mockResolvedValue(undefined);
    Object.defineProperty(navigator, "clipboard", { configurable: true, value: { writeText } });
    flushSync(() => root.render(<WorkflowRuntimePanel testRun={receipt} observation={observation("Completed")} onOpenRun={() => {}} />));
    expect(container.querySelector(".wf-runtime-outcome")?.textContent).toContain("completed");
    const disclosure = container.querySelector<HTMLButtonElement>(".wf-runtime-details button[aria-expanded]")!;
    expect(disclosure).not.toBeNull();
    expect(disclosure.textContent).toContain("Run details");
    expect(disclosure.getAttribute("aria-expanded")).toBe("false");
    const body = document.getElementById(disclosure.getAttribute("aria-controls")!)!;
    expect(body.hidden).toBe(true);
    flushSync(() => disclosure.click());
    expect(body.hidden).toBe(false);
    const copy = container.querySelector<HTMLButtonElement>('button[aria-label="Copy Executable ID"]')!;
    flushSync(() => copy.click());
    await vi.waitFor(() => expect(writeText).toHaveBeenCalledWith(receipt.artifactId));
  });

  it("offers exact resource navigation without presenting unavailable counts as zero", () => {
    const onOpenRun = vi.fn();
    flushSync(() => root.render(<WorkflowRuntimePanel testRun={receipt} onOpenRun={onOpenRun} />));
    const run = [...container.querySelectorAll<HTMLButtonElement>("button")].find(button => button.textContent === "Open run")!;
    expect(run).toBeTruthy(); flushSync(() => run.click());
    expect(onOpenRun).toHaveBeenCalledWith("execution-exact");
    const artifact = container.querySelector<HTMLAnchorElement>('a[href*="/workflows/executables/"]')!;
    expect(artifact?.getAttribute("href")).toContain("/workflows/executables/artifact%2Fexact%20value");
    expect(container.textContent).not.toContain("Available on linked Run");
    expect(container.textContent).not.toMatch(/0 activities|0 incidents/);
    expect(container.querySelector(".wf-runtime-outcome")?.textContent).toContain("Waiting for execution status");
  });

  it.each(["Faulted", "Cancelled", "Suspended", "Running"])("uses confirmed %s execution rather than the dispatch receipt", status => {
    flushSync(() => root.render(<WorkflowRuntimePanel testRun={receipt} observation={observation(status)} onOpenRun={() => {}} />));
    expect(container.querySelector(".wf-runtime-card .studio-status-chip")?.textContent).toBe(status === "Suspended" ? "Waiting" : status);
    if (status === "Faulted") expect(container.querySelector(".wf-runtime-incident-warning")).not.toBeNull();
  });

  it("keeps an earlier draft warning outside the disclosure", () => {
    flushSync(() => root.render(<WorkflowRuntimePanel testRun={{ view: receipt, draftSignature: "old" }} currentDraftSignature="new" observation={observation("Completed")} onOpenRun={() => {}} />));
    const warning = container.querySelector(".wf-test-drive-stale");
    expect(warning?.textContent).toContain("earlier draft snapshot");
    expect(warning?.closest(".studio-technical-details")).toBeNull();
  });

  it("does not imply a missing incident count is zero when Runtime reports a fault", () => {
    flushSync(() => root.render(<WorkflowRuntimePanel testRun={receipt} observation={observation("Faulted")} onOpenRun={() => {}} />));
    expect(container.querySelector(".wf-runtime-incident-warning")?.textContent).toContain("runtime issue");
    expect(container.textContent).not.toContain("0 incidents");
  });

  it("qualifies last confirmed state when following is paused", () => {
    flushSync(() => root.render(<WorkflowRuntimePanel testRun={receipt} observation={observation("Running", { status: "paused" })} onOpenRun={() => {}} />));
    expect(container.querySelector(".wf-runtime-outcome")?.textContent).toContain("Last confirmed");
    expect(container.querySelector(".wf-runtime-outcome")?.textContent).toContain("paused");
  });

  it("shows expired evidence rather than a successful dispatch badge", () => {
    flushSync(() => root.render(<WorkflowRuntimePanel testRun={{ ...receipt, status: "Expired" }} onOpenRun={() => {}} />));
    expect(container.querySelector(".wf-runtime-card .studio-status-chip")?.textContent).toBe("Expired");
    expect(container.querySelector(".wf-runtime-outcome")?.textContent).toContain("expired");
  });

  it("stops offering the run page and incident review once the Test Run's expiry passes", async () => {
    vi.useFakeTimers({ now: new Date("2026-12-08T12:00:00Z") });
    try {
      const buttons = () => [...container.querySelectorAll("button")].map(button => button.textContent);
      const opened = vi.fn();
      flushSync(() => root.render(<WorkflowRuntimePanel testRun={{ ...receipt, expiresAt: "2026-12-08T12:30:00Z" }}
        observation={observation("Faulted", {}, { incidentCount: 1 })} onOpenRun={opened} />));
      expect(buttons()).toEqual(expect.arrayContaining(["Open run", "Review incidents"]));

      await vi.advanceTimersByTimeAsync(30 * 60_000);
      await vi.waitFor(() => expect(container.querySelector(".wf-runtime-card .studio-status-chip")?.textContent).toBe("Expired"));
      expect(buttons()).not.toContain("Open run");
      expect(buttons()).not.toContain("Review incidents");
      expect(container.querySelector(".wf-runtime-outcome")?.textContent).toContain("Start a new Test Run");
      expect(container.querySelector(".wf-runtime-incident-warning")?.textContent).toContain("recorded 1 incident.");
      expect(container.querySelector(".wf-runtime-incident-warning")?.textContent).not.toContain("linked Run");
      expect(opened).not.toHaveBeenCalled();
    } finally { vi.useRealTimers(); }
  });

  it("treats a new deadline that has already passed as expired in the same render", () => {
    flushSync(() => root.render(<WorkflowRuntimePanel testRun={{ ...receipt, expiresAt: "2099-01-01T00:00:00Z" }} observation={observation("Completed")} onOpenRun={() => {}} />));
    expect([...container.querySelectorAll("button")].map(button => button.textContent)).toContain("Open run");
    flushSync(() => root.render(<WorkflowRuntimePanel testRun={{ ...receipt, testRunId: "later", expiresAt: "2000-01-01T00:00:00Z" }} observation={observation("Completed")} onOpenRun={() => {}} />));
    expect(container.querySelector(".wf-runtime-card .studio-status-chip")?.textContent).toBe("Expired");
    expect([...container.querySelectorAll("button")].map(button => button.textContent)).not.toContain("Open run");
  });

  it("treats an expiry already in the past as expired on the first render", () => {
    flushSync(() => root.render(<WorkflowRuntimePanel testRun={{ view: { ...receipt, expiresAt: "2000-01-01T00:00:00Z" }, draftSignature: "draft" }}
      observation={observation("Completed")} onOpenRun={() => {}} />));
    expect(container.querySelector(".wf-runtime-card .studio-status-chip")?.textContent).toBe("Expired");
    expect([...container.querySelectorAll("button")].map(button => button.textContent)).not.toContain("Open run");
  });

  it("does not offer to show an expired Test Run's execution on the canvas", () => {
    const attach = vi.fn();
    const canvas = { eligible: true, attached: false, stale: false, snapshotView: false, loading: false, details: null,
      repeated: false, error: "", attach } as unknown as EditorRunCanvas;
    flushSync(() => root.render(<AttachedTestRunControls canvas={canvas} />));
    expect([...container.querySelectorAll("button")].map(button => button.textContent)).toContain("Show execution");
    flushSync(() => root.render(<AttachedTestRunControls canvas={{ ...canvas, stale: true }} expired />));
    expect(container.querySelectorAll("button")).toHaveLength(0);
    expect(attach).not.toHaveBeenCalled();
  });
});
