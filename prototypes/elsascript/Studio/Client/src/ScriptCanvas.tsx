import React, { useEffect, useMemo } from "react";
import { ReactFlow, Background, Handle, Position, useNodesInitialized, useReactFlow, useStore, type Node, type NodeProps, type BuiltInEdge } from "@xyflow/react";
import "@xyflow/react/dist/style.css";
import { FitReadOnlyFlowView, useReadOnlyFlowNodes } from "../../../../../modules/Workflows/studio/Elsa.Studio.Workflows/Client/src/canvas/useReadOnlyFlowCanvas";
import { ReadOnlyFlowControls } from "../../../../../modules/Workflows/studio/Elsa.Studio.Workflows/Client/src/canvas/ReadOnlyFlowControls";
import { RetainFlowViewport } from "../../../../../modules/Workflows/studio/Elsa.Studio.Workflows/Client/src/canvas/RetainFlowViewport";
import { WorkflowActivityNode } from "../../../../../modules/Workflows/studio/Elsa.Studio.Workflows/Client/src/canvas/graph";
import type { WorkflowNodeData } from "../../../../../modules/Workflows/studio/Elsa.Studio.Workflows/Client/src/workflow-model/workflowAdapter";
import "../../../../../modules/Workflows/studio/Elsa.Studio.Workflows/Client/src/styles.css";
import "../../../../../modules/Workflows/studio/Elsa.Studio.Workflows/Client/src/canvas/workflowNodePresentation.css";
import type { Step, Mapping } from "./module";

export type RunMark = { status: string; select(): void };
type Card = Node<{ step:Step; live:boolean; selected:boolean; open?:()=>void; status?: string }, "script">;

function ScriptNode(props: NodeProps<Card>) {
  const {step, selected, live, open, status} = props.data;
  const data: WorkflowNodeData = {
    label:step.label, hasAuthoredLabel:true, activityVersionId:props.id,
    summary:step.line ? `Line ${step.line}` : step.kind, category:"ElsaScript",
    catalogIconName:step.kind === "decision" ? "GitBranch" : step.kind === "parallel" ? "GitFork" :
      step.kind === "loop" ? "Repeat" : step.kind === "call" ? "Code" : "Braces",
    suppressFlowPorts:true, acceptsInbound:false, sourcePorts:[], childSlots:[],
    runtime:status ? {status, selected, hasBlockingIncident:false, incidentCount:0} : undefined
  };
  return <div className="es-card" data-kind={step.kind} data-selected={selected || undefined} data-live={live || undefined}>
    <Handle type="target" position={Position.Left}/>
    <WorkflowActivityNode {...props} selected={selected} data={data}/>
    {open && <button className="nodrag" onClick={open} title={step.label}>{step.label}</button>}
    <Handle type="source" position={Position.Bottom} style={{left:12}}/>
  </div>;
}
const nodeTypes = { script: ScriptNode };

// Edges denote containment. A branch, a loop and a callback must never imply an unconditional next step.
function project(trees:Step[], mapping:Mapping, marks?:Map<Step, RunMark>) {
  const nodes:Card[] = [];
  const edges:BuiltInEdge[] = [];
  let y = 0;
  function visit(step:Step, depth:number, parent?:string) {
    if (!step.label) { step.children.forEach(child => visit(child, depth, parent)); return; }
    const id = "step-" + nodes.length;
    const pos = step.from ?? (step.line ? mapping.starts[step.line-1] + (step.column ?? 1) - 1 : undefined);
    const mark = marks?.get(step);
    const live = mark ? ["Running","Waiting"].includes(mark.status) : step.from != null && mapping.running.some(a => mapping.starts[a.line-1]+a.column-1 === step.from);
    const open = mark?.select ?? (mapping.jump && pos != null ? () => mapping.jump!(pos) : undefined);
    nodes.push({id, type:"script", position:{x:depth*26, y}, data:{step, live, selected:mapping.selected === step, open, status:mark?.status ?? (live ? "Running" : undefined)}});
    if (parent) edges.push({id, type:"smoothstep", pathOptions:{offset:6,borderRadius:3}, source:parent, target:id, style:{stroke:"var(--studio-text-muted)"}});
    y += mark || live ? 114 : 86;
    step.children.forEach(child => visit(child, depth+1, id));
  }
  trees.forEach(tree => { visit(tree,0); y+=14; });
  return {nodes,edges};
}

function Follow({id}:{id?:string}) {
  const ready = useNodesInitialized();
  const { getNode, getViewport, setViewport } = useReactFlow();
  const width = useStore(s => s.width), height = useStore(s => s.height);
  useEffect(() => {
    const node = ready && id ? getNode(id) : null;
    if (!node) return;
    const frame = requestAnimationFrame(() => {
      const {x,y,zoom} = getViewport();
      const left = node.position.x * zoom + x, top = node.position.y * zoom + y;
      const right = left + (node.measured?.width ?? 246) * zoom;
      const bottom = top + (node.measured?.height ?? 70) * zoom;
      // Pan only far enough to reveal the selected occurrence, keeping context visible.
      const dx = left < 8 ? 8-left : Math.min(0,width-8-right);
      const dy = top < 8 ? 8-top : Math.min(0,height-12-bottom);
      if (dx || dy) void setViewport({x:x+dx,y:y+dy,zoom});
    });
    return () => cancelAnimationFrame(frame);
  }, [ready,id,getNode,getViewport,setViewport,width,height]);
  return null;
}

export function ScriptCanvas({trees, mapping, valid, marks}:{trees:Step[]; mapping:Mapping; valid:boolean; marks?:Map<Step, RunMark>}) {
  const {nodes,edges} = useMemo(() => project(trees,mapping,marks), [trees,mapping,marks]);
  const {flowNodes,onNodesChange} = useReadOnlyFlowNodes(nodes);
  const target = nodes.find(n => n.data.selected) ?? nodes.find(n => n.data.live);
  return <div className="es-canvas wf-tokens" data-stale={!valid || undefined}>
    <small>{marks ? "Recorded steps · Lines show nesting" : "Lines show nesting. Pan or zoom to explore."}</small>
    <div className="es-flow">
      <ReactFlow nodes={flowNodes} edges={edges} nodeTypes={nodeTypes} onNodesChange={onNodesChange}
        nodesDraggable={false} nodesConnectable={false} elementsSelectable={false} edgesFocusable={false}
        nodesFocusable={false} edgesReconnectable={false} deleteKeyCode={null} minZoom={0.1} maxZoom={1.6}>
        <Background gap={18} size={1} color="var(--studio-border)"/>
        <ReadOnlyFlowControls nodeCount={flowNodes.length} miniMap={false} showInteractive={false}/>
        <FitReadOnlyFlowView nodeCount={flowNodes.length} miniMap={false} readable/>
        <RetainFlowViewport/>
        <Follow id={target?.id}/>
      </ReactFlow>
    </div>
  </div>;
}
