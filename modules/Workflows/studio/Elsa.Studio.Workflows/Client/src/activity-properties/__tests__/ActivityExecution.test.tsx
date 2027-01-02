import React from "react";
import { flushSync } from "react-dom";
import { createRoot } from "react-dom/client";
import { afterEach, beforeEach, expect, it, vi } from "vitest";
import type { StudioEndpointContext } from "@elsa-workflows/studio-sdk";
import { hasCapabilityLink, resolveCapabilityLink } from "../../shared/capabilities";
import { ActivityExecution, executionTabs, useActivityInspection } from "../ActivityExecution";

vi.mock("../../shared/capabilities", () => ({
  capabilityIds: { workflowDesign: "design" },
  hasCapabilityLink: vi.fn(),
  resolveCapabilityLink: vi.fn(async () => "/from-capability")
}));

const node = { nodeId: "review", activityVersionId: "v1", inputs: [], outputs: [] };
const empty = { characteristics: [] };
const report = { characteristics: [{
  key: "partner.preview", name: "Supports preview", description: "Can this be previewed?",
  answer: "Unknown", hasConflict: true, steps: [
    { depth: 0, answer: "Yes", reason: "Local work.", conflict: false, claims: [] },
    { depth: 1, nodeId: "child", type: "Example.Check", slot: "If.Then", answer: "Unknown",
      reason: "Sources disagree.", conflict: true, claims: [
        { provider: "Acme", answer: "Yes", reason: "Simulation available." },
        { provider: "Contoso", answer: "No", reason: "Requires a live connection." }
      ] }
  ]
}] };

const postJson = vi.fn();
const context = { http: { postJson } } as unknown as StudioEndpointContext;
const props = { context, activity: node, label: "Review", names: [{ nodeId: "child", displayName: "Confirm" }], reveal: vi.fn() };
const container = document.createElement("div");
let root: ReturnType<typeof createRoot>;

beforeEach(() => { root = createRoot(container); });

function render(element: React.ReactElement) {
  flushSync(() => root.render(element));
}

afterEach(() => {
  flushSync(() => root.unmount());
  postJson.mockReset();
  vi.clearAllMocks();
});

function Inspector({ active }: { active: boolean }) {
  const available = useActivityInspection(context);
  const tabs = executionTabs(available, active, props);
  return <>{tabs.map(tab => <div key={tab.id}>{tab.label}{tab.content}</div>)}</>;
}

it("offers the tab only with a capability and sends nothing before selection", async () => {
  vi.mocked(hasCapabilityLink).mockResolvedValue(true);
  expect(executionTabs(false, true, props)).toEqual([]);
  render(<Inspector active={false} />);
  await vi.waitFor(() => expect(container.textContent).toBe("Execution"));
  expect(postJson).not.toHaveBeenCalled();
  postJson.mockResolvedValue(empty);
  render(<Inspector active />);
  await vi.waitFor(() => expect(container.textContent).toContain("no execution characteristics"));
  expect(resolveCapabilityLink).toHaveBeenCalledWith(context, "design", "activity-inspection");
});

it("shows a partner conflict and navigates to the contributing activity using its authored name", async () => {
  postJson.mockResolvedValue(report);
  render(<ActivityExecution {...props} />);
  await vi.waitFor(() => expect(container.textContent).toContain("Conflict"));
  expect(container.textContent).toContain("Supports preview");
  expect(container.textContent).toContain("Then · Confirm");
  expect(container.querySelector("details")?.textContent).toContain("Acme");
  expect(container.querySelector("details")?.textContent).toContain("Requires a live connection.");
  container.querySelector("button")!.click();
  expect(props.reveal).toHaveBeenCalledWith("child");
});

it("cancels the previous request and ignores late responses for the same node after an edit", async () => {
  let finish!: (value: typeof report) => void;
  postJson.mockReturnValueOnce(new Promise(resolve => { finish = resolve; })).mockResolvedValueOnce(empty);
  render(<ActivityExecution {...props} />);
  await vi.waitFor(() => expect(postJson).toHaveBeenCalledTimes(1));
  const edited = { ...node, Condition: { typeName: "Boolean", expression: { type: "Literal", value: false } } };
  render(<ActivityExecution {...props} activity={edited} />);
  await vi.waitFor(() => expect(container.textContent).toContain("no execution characteristics"));
  expect(postJson.mock.calls[0][2].signal.aborted).toBe(true);
  expect(postJson.mock.calls[1][1].activity.inputs[0].value.value).toBe(false);
  finish(report);
  await new Promise(resolve => setTimeout(resolve, 0));
  expect(container.textContent).not.toContain("Conflict");
});

it("recovers from a failed inspection without exposing the server error body", async () => {
  postJson.mockRejectedValueOnce(new Error("sensitive")).mockResolvedValueOnce(report);
  render(<ActivityExecution {...props} />);
  await vi.waitFor(() => expect(container.textContent).toContain("Try again"));
  expect(container.textContent).not.toContain("sensitive");
  container.querySelector("button")!.click();
  await vi.waitFor(() => expect(container.textContent).toContain("Supports preview"));
});
