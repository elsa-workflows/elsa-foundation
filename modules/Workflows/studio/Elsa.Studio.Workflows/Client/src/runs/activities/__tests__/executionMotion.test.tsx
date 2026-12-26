import React from "react";
import { flushSync } from "react-dom";
import { createRoot, type Root } from "react-dom/client";
import type { Node } from "@xyflow/react";
import { afterEach, expect, it, vi } from "vitest";
import type { ActivityExecutionBrowseEntry } from "../../runtimeApi";
import type { WorkflowNodeData } from "../../../workflow-model/workflowAdapter";
import { confirmedExecutionMotionFrame, executionPulseDuration, maxExecutionPulses, useConfirmedExecutionMotion } from "../executionMotion";

function occurrence(nodeId: string, status = "Completed"): ActivityExecutionBrowseEntry {
  return { execution: { activityExecutionId: `occurrence-${nodeId}`, workflowExecutionId: "run", executableNodeId: nodeId,
    authoredActivityId: nodeId, executionSequence: 1, activityType: "Elsa.WriteLine", activityTypeVersion: "1", status, scheduledAt: "2026-10-27T00:00:00Z", metadata: {},
    outcomeNames: status === "Completed" ? ["Done"] : [], parentActivityExecutionId: "parent" }, position: 1, previousActivityExecutionId: null, nextActivityExecutionId: null };
}
function node(id: string): Node<WorkflowNodeData> {
  return { id, position: { x: 0, y: 0 }, data: { label: id, activityVersionId: "1", childSlots: [], acceptsInbound: true, sourcePorts: [],
    runtime: { activityExecutionId: `occurrence-${id}`, incidentCount: 0, hasBlockingIncident: false, selected: false } } };
}
function input() { return { observationRevision: 1, confirmedRevision: 1, workflowExecutionId: "run", nodes: [node("a"), node("b")],
  observations: [occurrence("a"), occurrence("b", "Running")] }; }

it.each(["foreign", "duplicate", "duplicate-binding"])("maps no ambiguous occurrence (%s) to a node", scenario => {
  const value = input();
  expect(confirmedExecutionMotionFrame(value).map(item => item.nodeId)).toEqual(["a", "b"]);
  if (scenario === "duplicate-binding") value.nodes.push({ ...node("b"), id: "another-visible-binding" });
  if (scenario === "foreign") value.observations[1].execution.workflowExecutionId = "foreign-run";
  if (scenario === "duplicate") value.observations.push(value.observations[1]);
  expect(confirmedExecutionMotionFrame(value).map(item => item.nodeId)).toEqual(["a"]);
});

let root: Root | undefined;
let container: HTMLDivElement;
let props: Parameters<typeof useConfirmedExecutionMotion>[0];
function Harness() {
  const motion = useConfirmedExecutionMotion(props);
  return <output>{JSON.stringify(Object.keys(motion.nodePulses))}</output>;
}
function render(overrides: Partial<typeof props> = {}) {
  props = { ...props, ...overrides };
  if (!root) { container = document.createElement("div"); document.body.appendChild(container); root = createRoot(container); }
  flushSync(() => root!.render(<Harness />));
}
// An effect's state update renders on React's scheduler, which uses setImmediate under Node, and that render's effects
// are scheduled the same way. Let a scheduler turn and a timer turn pass twice, in that order, so each assertion sees the
// settled motion however busy the machine is (#6445). One timer turn alone could run before the scheduler's.
async function settled() {
  for (let turn = 0; turn < 2; turn++) {
    await new Promise<void>(resolve => (globalThis as unknown as { setImmediate(callback: () => void): void }).setImmediate(resolve));
    await new Promise(resolve => setTimeout(resolve, 0));
  }
}
function shown() { return JSON.parse(container.textContent!) as string[]; }
afterEach(() => { if (root) { flushSync(() => root!.unmount()); root = undefined; container.remove(); } vi.useRealTimers(); });

it("baselines an existing run, pulses a subsequently confirmed activity once, and never replays it on recovery", async () => {
  props = { ...input(), identity: "scope", enabled: true, ready: true, observations: [occurrence("a")] };
  render(); await settled(); expect(shown()).toEqual([]);
  render({ observations: input().observations }); await settled();
  expect(shown()).toEqual(["b"]);
  render({ enabled: false }); await settled(); expect(shown()).toEqual([]);
  render({ enabled: true }); await settled(); expect(shown()).toEqual([]);
});

it("shows a fresh local run's fast first batch together, but baselines later scope changes", async () => {
  props = { ...input(), identity: "scope", enabled: true, ready: true, animateInitial: true };
  render(); await settled(); expect(shown()).toEqual(["a", "b"]);
  render({ identity: "another-scope" }); await settled(); expect(shown()).toEqual([]);
});

it("bounds a burst and expires the presentation without queuing the skipped history", async () => {
  const nodes = Array.from({ length: 1000 }, (_, index) => node(`n${index}`));
  props = { ...input(), identity: "large", nodes, observations: nodes.map(item => occurrence(item.id)),
    enabled: true, ready: true, animateInitial: true };
  vi.useFakeTimers();
  render(); await vi.waitFor(() => expect(shown()).toHaveLength(maxExecutionPulses));
  flushSync(() => vi.advanceTimersByTime(executionPulseDuration));
  expect(shown()).toEqual([]);
  render(); expect(shown()).toEqual([]);
});

it("waits for a fresh recovered batch and still observes later updates when reads lag polling", async () => {
  props = { ...input(), identity: "scope", enabled: true, ready: true, observations: [occurrence("a")] };
  render(); await settled();
  render({ enabled: false }); await settled();
  render({ enabled: true, observationRevision: 2, confirmedRevision: 1 }); await settled();
  render({ observationRevision: 3, confirmedRevision: 2, observations: input().observations }); await settled();
  expect(shown()).toEqual([]);
  const b = occurrence("b", "Completed"), c = occurrence("c", "Running");
  render({ observationRevision: 5, confirmedRevision: 4, nodes: [...input().nodes, node("c")],
    observations: [occurrence("a"), b, c] }); await settled();
  expect(shown()).toEqual(["b", "c"]);
});
