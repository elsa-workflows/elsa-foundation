import { useCallback, useEffect, useRef, useState } from "react";
import { authSessionEndedEvent, authSessionStartedEvent, type StudioEndpointContext } from "@elsa-workflows/studio-sdk";
import { supportsActivityExecutionBrowsing } from "../runs/runtimeApi";
import { findExecutableGraphNodeId, type ExecutableActivityGraph } from "../executables/executableGraph";
import type { ActivityCatalogItem, ActivityExecutionStateSummary } from "../workflow-model/workflowTypes";
import type { ExecutionScopeEntry } from "../runs/activities/executionScope";
import { runtimeValueContextId } from "../runs/activities/RuntimeValueEvidence";
import type { PreparedAttachedExecution } from "./prepareAttachedExecution";

interface SelectionState {
  key: string;
  nodeId: string | null;
  execution: ActivityExecutionStateSummary | null;
  scopes: ExecutionScopeEntry[];
  graph?: ExecutableActivityGraph;
  loading: boolean;
  error: string;
  prepared?: PreparedAttachedExecution;
}

/** Exact selection survives inspector tabs; obsolete or unauthorized evidence never does. */
export function useAttachedExecutionSelection({ context, attachmentId, workflowExecutionId, enabled, nodeId, canvasOwnerId, visibleNodeIds, activityCatalog, observationRevision = 0 }: {
  context: StudioEndpointContext; attachmentId: string; workflowExecutionId: string; enabled: boolean; nodeId: string | null;
  canvasOwnerId?: string; visibleNodeIds?: readonly string[];
  activityCatalog?: readonly ActivityCatalogItem[];
  observationRevision?: number;
}) {
  const key = `${runtimeValueContextId(context)}:${workflowExecutionId}:${attachmentId}`;
  const [state, setState] = useState<SelectionState | null>(null);
  const [authorized, setAuthorized] = useState(true);
  const [pending, setPending] = useState<{
    key: string; nodeId: string; execution: ActivityExecutionStateSummary; graph: ExecutableActivityGraph;
    labelFor(execution: ActivityExecutionStateSummary): string;
  } | null>(null);
  const request = useRef<AbortController | null>(null);
  const focusReadyRequest = useRef<AbortController | null>(null);
  const retrySelection = useRef<(() => Promise<boolean>) | null>(null);
  const visibleNodeKey = JSON.stringify(visibleNodeIds);
  const latestObservationRevision = useRef(observationRevision); latestObservationRevision.current = observationRevision;
  const currentKey = useRef(key); currentKey.current = key;
  const currentNode = useRef(nodeId); currentNode.current = nodeId;
  const active = useRef(enabled && authorized); active.current = enabled && authorized;
  useEffect(() => {
    const revoke = () => { request.current?.abort(); request.current = null; retrySelection.current = null; setAuthorized(false); setPending(null); setState(null); };
    const restore = () => { request.current?.abort(); request.current = null; retrySelection.current = null; setAuthorized(true); setPending(null); setState(null); };
    window.addEventListener(authSessionEndedEvent, revoke);
    window.addEventListener(authSessionStartedEvent, restore);
    return () => {
      window.removeEventListener(authSessionEndedEvent, revoke);
      window.removeEventListener(authSessionStartedEvent, restore);
    };
  }, []);
  useEffect(() => {
    request.current?.abort();
    retrySelection.current = null;
    if (enabled) setState(value => value?.loading ? { ...value, loading: false, error: "" } : value);
    else {
      setState(null);
      setPending(null);
    }
    return () => request.current?.abort();
  }, [enabled, key, nodeId]);

  const choose = useCallback(async (execution: ActivityExecutionStateSummary, graph: ExecutableActivityGraph,
    labelFor: (execution: ActivityExecutionStateSummary) => string, includeSelf = false, label?: string) => {
    if (!active.current || execution.workflowExecutionId !== workflowExecutionId) return false;
    const preparedRevision = latestObservationRevision.current;
    setPending(null);
    request.current?.abort();
    const controller = new AbortController(); request.current = controller;
    const isCurrent = () => active.current && currentKey.current === key && currentNode.current === nodeId && request.current === controller;
    retrySelection.current = () => choose(execution, graph, labelFor, includeSelf, label);
    setState(value => value?.key === key && value.nodeId === nodeId
      ? { ...value, loading: true, error: "" }
      : { key, nodeId, execution: null, scopes: [], loading: true, error: "" });
    let committed = false;
    try {
      if (!await supportsActivityExecutionBrowsing(context)) throw new Error("Execution browsing is unavailable on this host.");
      if (!isCurrent() || controller.signal.aborted) return false;
      const { loadExecutionScope } = await import("../runs/activities/executionScope");
      if (!isCurrent() || controller.signal.aborted) return false;
      const result = await loadExecutionScope(context, workflowExecutionId, execution, {
        graph, includeSelf, label, labelFor, signal: controller.signal, isCurrent
      });
      if (!isCurrent() || controller.signal.aborted) return false;
      const { prepareAttachedExecution } = await import("./prepareAttachedExecution");
      const prepared = await prepareAttachedExecution(context, workflowExecutionId, execution, result, graph, nodeId, controller.signal,
        canvasOwnerId, JSON.parse(visibleNodeKey ?? "null") ?? undefined, activityCatalog);
      if (!isCurrent() || controller.signal.aborted) return false;
      retrySelection.current = null;
      focusReadyRequest.current = controller;
      setState({ key, nodeId, execution, scopes: result.scopes, graph, prepared: { ...prepared, observationRevision: preparedRevision }, loading: false, error: "" });
      committed = true;
      return true;
    } catch (error) {
      if (!isCurrent() || controller.signal.aborted) return false;
      const status = typeof error === "object" && error !== null && "status" in error ? Number(error.status) : 0;
      const denied = status === 401 || status === 403 || status === 404;
      if (denied) retrySelection.current = null;
      setState(value => ({ ...(value?.key === key && value.nodeId === nodeId && !denied ? value : { key, nodeId, execution: null, scopes: [] }), loading: false,
        error: error instanceof Error ? error.message : "Execution context could not be resolved. Retry the selection." }));
      return false;
    } finally {
      if (!committed) controller.abort();
    }
  }, [activityCatalog, canvasOwnerId, context, key, nodeId, visibleNodeKey, workflowExecutionId]);
  useEffect(() => {
    if (!pending) return;
    setPending(null);
    if (pending.key !== key || pending.nodeId !== nodeId || !enabled || !authorized) return;
    void choose(pending.execution, pending.graph, pending.labelFor);
  }, [authorized, choose, enabled, key, nodeId, pending]);
  const current = enabled && authorized && state?.key === key ? state : null;
  return {
    execution: current?.nodeId === nodeId ? current?.execution ?? null : null,
    scopes: current?.scopes ?? [],
    /** The innermost execution of a container on the way to the chosen execution. */
    scopeOf: (nodeId: string | null | undefined) => [...current?.scopes ?? []].reverse().find(item => findExecutableGraphNodeId(current?.graph, item.execution) === nodeId),
    prepared: current?.nodeId === nodeId ? current.prepared : undefined,
    loading: current?.loading ?? false,
    error: current?.error ?? "",
    choose,
    captureFocusOperation: () => {
      const controller = request.current;
      return { token: controller, signal: controller?.signal,
        isReady: () => request.current === controller && focusReadyRequest.current === controller,
        isCurrent: () => active.current && currentKey.current === key && currentNode.current === nodeId && request.current === controller };
    },
    retry: () => retrySelection.current?.(),
    canRetry: Boolean(current?.error && retrySelection.current),
    queue: (execution: ActivityExecutionStateSummary, graph: ExecutableActivityGraph,
      labelFor: (execution: ActivityExecutionStateSummary) => string, targetNodeId: string) => {
      if (!active.current || execution.workflowExecutionId !== workflowExecutionId) return false;
      request.current?.abort(); request.current = null; retrySelection.current = null; setState(null);
      setPending({ key, nodeId: targetNodeId, execution, graph, labelFor });
      return true;
    },
    unavailable: () => {
      request.current?.abort(); request.current = null; retrySelection.current = null; setPending(null);
      setState({ key, nodeId, execution: null, scopes: [], loading: false, error: "This execution scope is unavailable in the current context." });
    },
    clear: () => { request.current?.abort(); request.current = null; retrySelection.current = null; setPending(null); setState(null); }
  };
}

export type AttachedExecutionSelection = ReturnType<typeof useAttachedExecutionSelection>;
