import React, { useEffect, useMemo } from "react";
import {
  ReactFlow,
  Background,
  Handle,
  Position,
  useNodesInitialized,
  useReactFlow,
  useStore,
  type Node,
  type NodeProps,
  BaseEdge,
  getSmoothStepPath,
  type Edge,
  type EdgeProps,
} from "@xyflow/react";
import "@xyflow/react/dist/style.css";
import {
  FitReadOnlyFlowView,
  useReadOnlyFlowNodes,
} from "../../../../../modules/Workflows/studio/Elsa.Studio.Workflows/Client/src/canvas/useReadOnlyFlowCanvas";
import { ReadOnlyFlowControls } from "../../../../../modules/Workflows/studio/Elsa.Studio.Workflows/Client/src/canvas/ReadOnlyFlowControls";
import { RetainFlowViewport } from "../../../../../modules/Workflows/studio/Elsa.Studio.Workflows/Client/src/canvas/RetainFlowViewport";
import { WorkflowActivityNode } from "../../../../../modules/Workflows/studio/Elsa.Studio.Workflows/Client/src/canvas/graph";
import type { WorkflowNodeData } from "../../../../../modules/Workflows/studio/Elsa.Studio.Workflows/Client/src/workflow-model/workflowAdapter";
import "../../../../../modules/Workflows/studio/Elsa.Studio.Workflows/Client/src/styles.css";
import "../../../../../modules/Workflows/studio/Elsa.Studio.Workflows/Client/src/canvas/workflowNodePresentation.css";
import type { Step, Mapping } from "./module";
import { ChevronRight, Play } from "lucide-react";
import { layout, type Placement } from "./scriptLayout";
import { useScriptGroups } from "./useScriptGroups";
import { presentation, type Groups } from "./diagramModel";

export type RunMark = { status: string; select(): void };
type Card = Node<
  { placement: Placement; live: boolean; selected: boolean; open?: () => void; status?: string },
  "script"
>;
type Connector = Edge<{ join: boolean }, "connector">;

function ScriptNode(props: NodeProps<Card>) {
  const { placement, selected, live, open, status } = props.data;
  const { kind, step, title, group } = placement;
  const visual = step && presentation(step);
  const data: WorkflowNodeData = {
    label: title,
    hasAuthoredLabel: true,
    activityVersionId: props.id,
    summary: step?.line ? `Line ${step.line}` : step?.kind,
    category: "ElsaScript",
    catalogIconName: visual?.icon,
    suppressFlowPorts: true,
    acceptsInbound: false,
    sourcePorts: [],
    childSlots: [],
    runtime: status ? { status, selected, hasBlockingIncident: false, incidentCount: 0 } : undefined,
  };
  return (
    <div
      className={kind === "activity" ? "es-card" : "es-marker es-" + kind}
      data-kind={step?.kind}
      data-tint={visual?.tint}
      data-selected={selected || undefined}
      data-live={live || undefined}
    >
      <Handle type="target" position={Position.Top} />
      {kind === "activity" ? (
        <WorkflowActivityNode {...props} selected={selected} data={data} />
      ) : (
        <span title={kind === "start" ? step?.label : title}>
          {kind === "start" && <Play size={12} fill="currentColor" />}
          {title}
        </span>
      )}
      {open && (
        <button className="nodrag" onClick={open} title={step?.label}>
          {title}
        </button>
      )}
      {group && (
        <button
          className="nodrag es-toggle"
          onClick={group.toggle}
          aria-expanded={group.expanded}
          aria-label={(group.expanded ? "Collapse " : "Expand ") + title}
        >
          <ChevronRight size={16} />
        </button>
      )}
      <Handle type="source" position={Position.Bottom} />
    </div>
  );
}

function BranchConnector(props: EdgeProps<Connector>) {
  // A short branch must descend past its taller neighbour before turning towards the join.
  const [path] = getSmoothStepPath({
    ...props,
    centerY: props.data?.join ? props.targetY - 18 : undefined,
    offset: 5,
    borderRadius: 5,
  });
  return (
    <BaseEdge id={props.id} path={path} style={{ stroke: "var(--studio-text-muted)", strokeWidth: 1.45 }} />
  );
}

const nodeTypes = { script: ScriptNode };
const edgeTypes = { connector: BranchConnector };

function project(trees: Step[], mapping: Mapping, expansion: Groups, marks?: Map<Step, RunMark>) {
  const graph = layout(trees, !!marks, expansion);
  const nodes: Card[] = graph.nodes.map((placement) => {
    const { step, id, x, y, width } = placement;
    const pos =
      step?.from ?? (step?.line ? mapping.starts[step.line - 1] + (step.column ?? 1) - 1 : undefined);
    const mark = step && marks?.get(step);
    const live = mark
      ? ["Running", "Waiting"].includes(mark.status)
      : step?.from != null &&
        mapping.running.some((a) => mapping.starts[a.line - 1] + a.column - 1 === step.from);
    const open = mark?.select ?? (mapping.jump && pos != null ? () => mapping.jump!(pos) : undefined);
    return {
      id,
      type: "script",
      width,
      position: { x, y },
      data: {
        placement,
        live,
        selected: !!step && mapping.selected === step,
        open,
        status: mark?.status ?? (live ? "Running" : undefined),
      },
    };
  });
  const edges: Connector[] = graph.links.map(({ source, target, join }) => ({
    id: source + "-" + target,
    type: "connector",
    source,
    target,
    data: { join },
  }));
  return { nodes, edges };
}

function Follow({ id }: { id?: string }) {
  const ready = useNodesInitialized();
  const { getNode, getViewport, setViewport } = useReactFlow();
  const width = useStore((s) => s.width),
    height = useStore((s) => s.height);
  useEffect(() => {
    const node = ready && id ? getNode(id) : null;
    if (!node) return;
    const frame = requestAnimationFrame(() => {
      const { x, y, zoom } = getViewport();
      const left = node.position.x * zoom + x,
        top = node.position.y * zoom + y;
      const right = left + (node.measured?.width ?? 246) * zoom;
      const bottom = top + (node.measured?.height ?? 70) * zoom;
      // Pan only far enough to reveal the selected occurrence, keeping context visible.
      const dx = left < 8 ? 8 - left : Math.min(0, width - 8 - right);
      const dy = top < 8 ? 8 - top : Math.min(0, height - 12 - bottom);
      if (dx || dy) void setViewport({ x: x + dx, y: y + dy, zoom });
    });
    return () => cancelAnimationFrame(frame);
  }, [ready, id, getNode, getViewport, setViewport, width, height]);
  return null;
}

export function ScriptCanvas({
  trees,
  activities,
  mapping,
  valid,
  marks,
}: {
  trees: Step[];
  activities?: Record<string, Step>;
  mapping: Mapping;
  valid: boolean;
  marks?: Map<Step, RunMark>;
}) {
  const expansion = useScriptGroups(activities);
  const { nodes, edges } = useMemo(
    () => project(trees, mapping, expansion, marks),
    [trees, mapping, expansion, marks],
  );
  const { flowNodes, onNodesChange } = useReadOnlyFlowNodes(nodes);
  const target = nodes.find((n) => n.data.selected) ?? nodes.find((n) => n.data.live);
  return (
    <div className="es-canvas wf-tokens" data-stale={!valid || undefined}>
      <small>
        {marks
          ? "Recorded steps · Select a card to inspect its source"
          : "Workflow structure · Pan or zoom to explore"}
      </small>
      <div className="es-flow">
        <ReactFlow
          nodes={flowNodes}
          edges={edges}
          nodeTypes={nodeTypes}
          edgeTypes={edgeTypes}
          onNodesChange={onNodesChange}
          nodesDraggable={false}
          nodesConnectable={false}
          elementsSelectable={false}
          edgesFocusable={false}
          nodesFocusable={false}
          edgesReconnectable={false}
          deleteKeyCode={null}
          minZoom={0.1}
          maxZoom={1.6}
        >
          <Background gap={18} size={1} color="var(--studio-border)" />
          <ReadOnlyFlowControls nodeCount={flowNodes.length} miniMap={false} showInteractive={false} />
          <FitReadOnlyFlowView
            nodeCount={flowNodes.length}
            miniMap={false}
            readable
            focusNodeId={target?.id ?? nodes[0]?.id}
          />
          <RetainFlowViewport />
          <Follow id={target?.id} />
        </ReactFlow>
      </div>
    </div>
  );
}
