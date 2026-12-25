import { useEffect, useRef, useState } from "react";
import type { Node } from "@xyflow/react";
import type { ActivityExecutionBrowseEntry } from "../runtimeApi";
import type { WorkflowNodeData } from "../../workflow-model/workflowAdapter";
import type { ExecutionObservationStatus } from "../useExecutionObservation";

const maxVisibleMotionNodes = 512;
export const maxExecutionPulses = 48;
export const executionPulseDuration = 900;
interface MotionNode { nodeId: string; signature: string }
interface MotionInput {
  workflowExecutionId: string;
  nodes: Node<WorkflowNodeData>[];
  observations: ActivityExecutionBrowseEntry[];
}
/** A conservative mapping of committed exact occurrences to visible nodes. */
export function confirmedExecutionMotionFrame({ workflowExecutionId, nodes, observations }: MotionInput): MotionNode[] {
  const occurrences = new Map<string, ActivityExecutionBrowseEntry>();
  const duplicates = new Set<string>();
  for (const entry of observations) {
    const id = entry.execution.activityExecutionId;
    if (occurrences.has(id)) duplicates.add(id);
    if (entry.execution.workflowExecutionId === workflowExecutionId) occurrences.set(id, entry);
  }
  const visibleOccurrences = new Map<string, number>();
  for (const node of nodes) if (node.data.runtime?.activityExecutionId) {
    const id = node.data.runtime.activityExecutionId;
    visibleOccurrences.set(id, (visibleOccurrences.get(id) ?? 0) + 1);
  }
  const frame: MotionNode[] = [];
  for (const node of nodes.slice(0, maxVisibleMotionNodes)) {
    const id = node.data.runtime?.activityExecutionId;
    const entry = id && !duplicates.has(id) && visibleOccurrences.get(id) === 1 ? occurrences.get(id) : undefined;
    const runtimeId = node.data.runtimeNodeId ?? node.id;
    if (!entry || entry.execution.executableNodeId !== runtimeId && entry.execution.authoredActivityId !== runtimeId) continue;
    frame.push({ nodeId: node.id, signature: JSON.stringify([id, entry.execution.status]) });
  }
  return frame;
}

type MotionState = { identity: string; token: number; expiresAt: number; nodePulses: Record<string, string> };
const emptyMotion: MotionState = { identity: "", token: 0, expiresAt: 0, nodePulses: {} };

/** Pulses newly confirmed updates; it is neither a history queue nor a clock for workflow execution. */
export function useConfirmedExecutionMotion({ identity, enabled, ready, animateInitial = false, observationStatus = "connected", observationRevision, confirmedRevision, workflowExecutionId, ...input }: MotionInput & {
  identity: string; enabled: boolean; ready: boolean; animateInitial?: boolean; observationStatus?: ExecutionObservationStatus;
  observationRevision: number; confirmedRevision: number | null;
}) {
  const observing = enabled && observationStatus === "connected";
  const frame = JSON.stringify(confirmedExecutionMotionFrame({ ...input, workflowExecutionId }));
  const tracker = useRef<{ identity: string; signatures: Map<string, string> } | null>(null);
  const continuity = useRef<{ identity: string; minimumRevision: number; suspendedAt: number | null } | null>(null);
  const [state, setState] = useState(emptyMotion);
  const sequence = useRef(0);
  const initialRun = useRef<string | null>(null);
  useEffect(() => {
    if (continuity.current?.identity !== identity)
      continuity.current = { identity, minimumRevision: observationRevision, suspendedAt: null };
    const connection = continuity.current;
    if (!observing || tracker.current?.identity !== identity) {
      tracker.current = null;
      setState(previous => previous.identity ? emptyMotion : previous);
    }
    if (!observing) {
      if (observationStatus !== "loading") { connection.suspendedAt = observationRevision; initialRun.current = workflowExecutionId; }
      return;
    }
    if (connection.suspendedAt !== null) {
      connection.minimumRevision = Math.max(connection.minimumRevision, connection.suspendedAt + 1);
      connection.suspendedAt = null;
    }
    // Reconnection can publish Runtime before the retained canvas batch has caught up. Baseline only
    // a read started after that observation boundary; it need not catch every later polling tick.
    if (!ready || confirmedRevision === null || confirmedRevision < connection.minimumRevision) return;
    const current = JSON.parse(frame) as MotionNode[];
    const previous = tracker.current;
    const firstBatch = animateInitial && initialRun.current !== workflowExecutionId;
    initialRun.current = workflowExecutionId;
    const changedNodes = current.filter(node => previous ? previous.signatures.get(node.nodeId) !== node.signature : firstBatch);
    // Consume the whole confirmed batch, including entries beyond the visual cap; never queue a later replay.
    tracker.current = { identity, signatures: new Map(current.map(node => [node.nodeId, node.signature])) };
    if (!changedNodes.length) return;
    const token = ++sequence.current;
    const pulse = `${identity}:${token}`;
    setState({ identity, token, expiresAt: Date.now() + executionPulseDuration,
      nodePulses: Object.fromEntries(changedNodes.slice(0, maxExecutionPulses).map(node => [node.nodeId, pulse])) });
  }, [animateInitial, confirmedRevision, frame, identity, observationRevision, observationStatus, observing, ready, workflowExecutionId]);
  useEffect(() => {
    if (!state.identity) return;
    const expire = () => setState(value => value.identity === state.identity && value.token === state.token ? emptyMotion : value);
    const remaining = state.expiresAt - Date.now();
    if (remaining <= 0) { expire(); return; }
    const timer = setTimeout(expire, remaining);
    return () => clearTimeout(timer);
  }, [state.expiresAt, state.identity, state.token]);
  return state.identity === identity && observing && state.expiresAt > Date.now() ? state : emptyMotion;
}

export function decorateExecutionMotion(nodes: Node<WorkflowNodeData>[], motion: ReturnType<typeof useConfirmedExecutionMotion>) {
  const decorated = nodes.map(node => node.data.executionPulse === motion.nodePulses[node.id] ? node
    : { ...node, data: { ...node.data, executionPulse: motion.nodePulses[node.id] } });
  return decorated.every((node, index) => node === nodes[index]) ? nodes : decorated;
}
