import React from "react";
import { flushSync } from "react-dom";
import { createRoot, type Root } from "react-dom/client";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { createContributionRegistry, type StudioEndpointContext, type StudioTestStimulusEditorContribution } from "@elsa-workflows/studio-sdk";
import { ApiCapabilityUnavailableError, capabilityIds } from "../../shared/capabilities";
import type { WorkflowTestRunState, WorkflowTestRunWaitDraftState } from "../../editor/editorTypes";
import type { TestRunObservation } from "../useTestRunObservation";

const publishingMocks = vi.hoisted(() => ({
  deliver: vi.fn(),
  getRun: vi.fn(),
  getInstance: vi.fn(),
  getWaits: vi.fn(),
  stop: vi.fn()
}));
vi.mock("../../publishing/publishingApi", () => ({
  deliverWorkflowTestRunWaitEvent: publishingMocks.deliver,
  getWorkflowTestRun: publishingMocks.getRun,
  getWorkflowTestRunWaits: publishingMocks.getWaits,
  stopWorkflowTestRun: publishingMocks.stop
}));
vi.mock("../../runs/runtimeApi", () => ({ getWorkflowInstance: publishingMocks.getInstance }));

import { WorkflowTestRunControls } from "../WorkflowTestRunControls";

let active: { root: Root; container: HTMLElement } | null = null;

beforeEach(() => {
  vi.useRealTimers();
  publishingMocks.deliver.mockReset();
  publishingMocks.getRun.mockReset();
  publishingMocks.getInstance.mockReset();
  publishingMocks.getWaits.mockReset();
  publishingMocks.stop.mockReset();
  publishingMocks.getWaits.mockResolvedValue({ waits: [customWait] });
  publishingMocks.getRun.mockResolvedValue({ ...testRun.view, status: "DispatchAccepted", workflowExecutionId: "execution-1" });
  publishingMocks.getInstance.mockResolvedValue({ instance: { workflowExecutionId: "execution-1", status: "Running" } });
  publishingMocks.stop.mockResolvedValue(testRun.view);
});

afterEach(() => {
  if (active) {
    flushSync(() => active!.root.unmount());
    active.container.remove();
    active = null;
  }
  vi.useRealTimers();
});

describe("Workflow Test Run controls", () => {
  it.each(["Completed", "Faulted", "Cancelled"])("hides empty waiting controls after confirmed %s execution", async status => {
    publishingMocks.getInstance.mockResolvedValue({ instance: { workflowExecutionId: "execution-1", status } });
    const container = render({ stimulusEditors: [] });
    await vi.waitFor(() => expect(container.querySelector(".wf-test-run-execution-state")?.textContent).toContain(status));
    expect(container.querySelector(".wf-test-run-waits")).toBeNull();
    expect(container.textContent).not.toContain("Stop Test Run");
  });

  it("shows waiting triggers only when there are any, or when they could not be loaded", async () => {
    let fail!: (error: Error) => void;
    publishingMocks.getWaits.mockImplementation(() => new Promise((_, reject) => { fail = reject; }));
    const container = render({ stimulusEditors: [] });
    await vi.waitFor(() => expect(container.textContent).toContain("Stop Test Run"));
    expect(container.querySelector(".wf-test-run-waits")).toBeNull();
    fail(new Error("Waiting trigger read failed"));
    await vi.waitFor(() => expect(container.textContent).toContain("Waiting trigger read failed"));
    expect(container.querySelector(".wf-test-run-waits")).not.toBeNull();
  });

  it("reuses a custom stimulus editor for supported waits and retries uncertain delivery with the same UUID", async () => {
    publishingMocks.deliver
      .mockRejectedValueOnce(new Error("connection dropped"))
      .mockResolvedValueOnce({ status: "Delivered" });
    publishingMocks.getInstance.mockResolvedValue({ instance: { workflowExecutionId: "execution-1", status: "Suspended" } });
    let releaseWaits!: (result: { waits: typeof customWait[] }) => void;
    const pendingWaits = new Promise<{ waits: typeof customWait[] }>(resolve => { releaseWaits = resolve; });
    publishingMocks.getWaits.mockImplementation(() => pendingWaits);
    const onRunViewUpdated = vi.fn();
    let savedWaitState: WorkflowTestRunWaitDraftState | undefined;
    const onWaitDraftUpdated = vi.fn((_waitId: string, state: WorkflowTestRunWaitDraftState) => { savedWaitState = state; });
    const editors = createContributionRegistry<StudioTestStimulusEditorContribution>();
    editors.add(customWaitEditor);
    const container = render({ stimulusEditors: editors.list(), onRunViewUpdated, onWaitDraftUpdated });
    await vi.waitFor(() => expect(container.querySelector(".wf-test-run-execution-state")?.textContent).toContain("Waiting"));
    // Runtime status can already be Waiting while the separate waits request is still loading.
    expect(container.querySelector("input[aria-label='Custom wait payload']")).toBeNull();
    releaseWaits({ waits: [customWait] });
    const { input, form: waitForm } = await waitForCustomEditor(container);
    changeValue(input, '{"orderId":"wait-123"}');
    flushSync(() => waitForm.dispatchEvent(new Event("submit", { bubbles: true, cancelable: true })));
    await vi.waitFor(() => {
      expect(container.textContent).toContain("outcome is uncertain");
      expect(waitForm.querySelector<HTMLButtonElement>("button[type='submit']")?.disabled).toBe(false);
      expect(savedWaitState?.attempt?.deliveryId).toBeTruthy();
    });

    flushSync(() => active!.root.unmount());
    container.remove();
    active = null;
    const restored = render({
      stimulusEditors: editors.list(),
      onRunViewUpdated,
      onWaitDraftUpdated,
      testRun: { ...testRun, waitDrafts: { "wait-1": savedWaitState! } }
    });
    const { input: restoredInput, form: restoredForm } = await waitForCustomEditor(restored);
    expect(restoredInput.value).toBe('{"orderId":"wait-123"}');
    publishingMocks.getWaits.mockResolvedValue({ waits: [] });
    publishingMocks.getRun.mockResolvedValue({ ...testRun.view, activityCount: 5 });
    flushSync(() => restoredForm.dispatchEvent(new Event("submit", { bubbles: true, cancelable: true })));
    await vi.waitFor(() => expect(restored.textContent).toContain("Event delivered"));
    expect(publishingMocks.deliver).toHaveBeenCalledTimes(2);
    const firstRequest = publishingMocks.deliver.mock.calls[0]?.[2];
    const secondRequest = publishingMocks.deliver.mock.calls[1]?.[2];
    expect(firstRequest).toMatchObject({ waitId: "wait-1", modeId: "custom-wake", data: { orderId: "wait-123" } });
    expect(firstRequest.deliveryId).toMatch(/^[0-9a-f]{8}-[0-9a-f]{4}-4[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$/i);
    expect(secondRequest.deliveryId).toBe(firstRequest.deliveryId);
    expect(onRunViewUpdated).toHaveBeenCalledWith(expect.objectContaining({ workflowExecutionId: "execution-1", activityCount: 5 }));
    expect(restored.textContent).toContain("Event delivered");
  });

  it("offers no stop or waiting triggers once the Test Run expired", async () => {
    const container = render({ stimulusEditors: [], expired: true });
    await new Promise(resolve => setTimeout(resolve, 50));
    expect([...container.querySelectorAll("button")].map(button => button.textContent)).not.toContain("Stop Test Run");
    expect(container.querySelector(".wf-test-run-waits")).toBeNull();
  });

  it("treats an expired observation as ended", () => {
    const container = render({ stimulusEditors: [], observation: observationStub("expired") });
    expect([...container.querySelectorAll("button")].map(button => button.textContent)).not.toContain("Stop Test Run");
    expect(container.querySelector(".wf-test-run-waits")).toBeNull();
  });

  it("offers Reconnect for a disconnected observation only while the Test Run has not expired", () => {
    let container = render({ stimulusEditors: [], observation: observationStub("disconnected") });
    expect([...container.querySelectorAll("button")].map(button => button.textContent)).toContain("Reconnect execution");
    flushSync(() => active!.root.unmount()); active!.container.remove(); active = null;
    container = render({ stimulusEditors: [], observation: observationStub("disconnected"), expired: true });
    expect([...container.querySelectorAll("button")].map(button => button.textContent)).not.toContain("Reconnect execution");
  });

  it("stops a Test Run and refreshes its view", async () => {
    const stoppedView = { ...testRun.view, status: "Stopped" };
    publishingMocks.stop.mockResolvedValue(testRun.view);
    const onRunViewUpdated = vi.fn();
    const container = render({ stimulusEditors: [], onRunViewUpdated });

    const button = [...container.querySelectorAll<HTMLButtonElement>("button")].find(item => item.textContent === "Stop Test Run")!;
    await vi.waitFor(() => expect(button.disabled).toBe(false));
    publishingMocks.getRun.mockResolvedValue(stoppedView);
    flushSync(() => button.dispatchEvent(new MouseEvent("click", { bubbles: true })));
    await vi.waitFor(() => expect(onRunViewUpdated).toHaveBeenCalledWith(stoppedView));
    expect(publishingMocks.stop).toHaveBeenCalledWith(expect.anything(), "test-run-1");
    expect(publishingMocks.getRun).toHaveBeenCalledWith(expect.anything(), "test-run-1");
  });

  it("shows Waiting for an active wait and refreshes the wait list while the root is Running", async () => {
    publishingMocks.getInstance.mockResolvedValue({ instance: { workflowExecutionId: "execution-1", status: "Running" } });
    const container = render({ stimulusEditors: [] });
    // One observer loads both sources; mounting controls must not duplicate the initial wait read.
    await vi.waitFor(() => {
      const text = container.querySelector(".wf-test-run-execution-state")?.textContent;
      expect(text).toBeTruthy();
      expect(text).toContain("Waiting");
    });
    const initialWaitReads = publishingMocks.getWaits.mock.calls.length;
    expect(initialWaitReads).toBe(1);

    await vi.waitFor(() => expect(publishingMocks.getWaits.mock.calls.length).toBeGreaterThan(initialWaitReads), { timeout: 5000, interval: 50 });
  });

  it("stops polling when the host does not expose workflow instance status", async () => {
    vi.useFakeTimers();
    publishingMocks.getInstance.mockRejectedValue(new ApiCapabilityUnavailableError(capabilityIds.runtime, "workflow-instance"));
    render({ stimulusEditors: [] });
    await flushEffects();

    expect(publishingMocks.getInstance).toHaveBeenCalledTimes(1);
    await vi.advanceTimersByTimeAsync(8000);
    expect(publishingMocks.getInstance).toHaveBeenCalledTimes(1);
  });
});

const customWait = {
  waitId: "wait-1",
  nodeId: "authored-event-node",
  label: "Custom event wait",
  driverId: "Contoso.CustomWake",
  isAvailable: true,
  modes: [{ modeId: "custom-wake", label: "Wake custom", description: "A module-owned wait mode.", isDefault: true, configurationSchema: { type: "object" } }]
};

const customWaitEditor: StudioTestStimulusEditorContribution = {
  id: "contoso.test-drive.custom-wait",
  supports: ({ option, mode }) => option.driverId === "Contoso.CustomWake" && mode.modeId === "custom-wake",
  component: ({ draft, controlProps, onChange, disabled }) => <input {...controlProps} aria-label="Custom wait payload" value={draft} disabled={disabled} onChange={event => onChange(event.currentTarget.value)} />,
  validate: ({ draft }) => { try { JSON.parse(draft); return undefined; } catch { return "Invalid JSON"; } },
  serialize: ({ draft }) => JSON.parse(draft)
};

const testRun: WorkflowTestRunState = {
  draftSignature: "draft-signature",
  view: { testRunId: "test-run-1", definitionId: "definition-1", definitionVersionId: "draft:1", status: "DispatchAccepted", workflowExecutionId: "execution-1" },
  startLabel: "Custom event wait",
  workflowInputNames: ["existing-input"],
  driverActionResult: { contributionId: "test-editor", value: { kind: "http-exchange", body: "retained" } }
};

function observationStub(status: string) {
  return { identity: `stub-${status}`, status, value: null, details: null, waits: [], waitsLoading: false, waitsError: "", error: "",
    revision: 0, refresh: vi.fn(), refreshWaits: vi.fn(), acceptView: vi.fn(), isCurrent: () => true, updateValue: vi.fn() } as unknown as TestRunObservation;
}

function render(overrides: Partial<React.ComponentProps<typeof WorkflowTestRunControls>> = {}) {
  const container = document.createElement("div");
  document.body.appendChild(container);
  const root = createRoot(container);
  active = { root, container };
  flushSync(() => root.render(<WorkflowTestRunControls
    context={{ baseUrl: "https://studio.example/elsa/api", http: {} } as StudioEndpointContext}
    testRun={testRun}
    stimulusEditors={[]}
    onRunViewUpdated={vi.fn()}
    {...overrides}
  />));
  return container;
}

function changeValue(element: HTMLInputElement, value: string) {
  const setter = Object.getOwnPropertyDescriptor(HTMLInputElement.prototype, "value")?.set;
  setter?.call(element, value);
  flushSync(() => element.dispatchEvent(new Event("change", { bubbles: true })));
}

async function waitForCustomEditor(container: HTMLElement) {
  return vi.waitFor(() => {
    const input = container.querySelector<HTMLInputElement>("input[aria-label='Custom wait payload']");
    const form = input?.closest("form");
    if (!(input instanceof HTMLInputElement) || !(form instanceof HTMLFormElement))
      throw new Error("The custom wait editor and form are not mounted yet.");
    expect(input.disabled).toBe(false);
    expect(form.querySelector<HTMLButtonElement>("button[type='submit']")?.disabled).toBe(false);
    return { input, form };
  });
}

async function flushEffects(turns = 10) {
  for (let i = 0; i < turns; i++) {
    await Promise.resolve();
    flushSync(() => undefined);
  }
}
