import React, { useEffect, useMemo } from "react";
import { ReactFlow, Background, Handle, Position, useNodesInitialized, useReactFlow, useStore, type Node, type NodeProps, type BuiltInEdge } from "@xyflow/react";
import "@xyflow/react/dist/style.css";
import { FitReadOnlyFlowView, useReadOnlyFlowNodes } from "../../../../../studio/src/essentials/Elsa.Studio.Workflows/Client/src/workflow-editor/useReadOnlyFlowCanvas";
import { ReadOnlyFlowControls } from "../../../../../studio/src/essentials/Elsa.Studio.Workflows/Client/src/workflow-editor/ReadOnlyFlowControls";
import { RetainFlowViewport } from "../../../../../studio/src/essentials/Elsa.Studio.Workflows/Client/src/graph-authoring/RetainFlowViewport";
import type { Step, Mapping } from "./module";

type Card = Node<{ step:Step; live:boolean; selected:boolean; open?:()=>void }, "script">;
function ScriptNode({data:{step, selected, live, open}}: NodeProps<Card>) {
  const title = step.label + (step.line ? " · Line " + step.line : "");
  return <div className="es-card" data-kind={step.kind} data-selected={selected || undefined} data-live={live || undefined}>
    <Handle type="target" position={Position.Left}/>
    {open ? <button className="nodrag" onClick={open} title={title}>{step.label}</button> : <span title={title}>{step.label}</span>}
    {live && <strong className="es-live">Active</strong>}
    {step.line && <small>L{step.line}</small>}
    <Handle type="source" position={Position.Bottom} style={{left:12}}/>
  </div>;
}
const nodeTypes = { script: ScriptNode };

// Edges denote containment. A branch, a loop and a callback must never imply an unconditional next step.
function project(trees:Step[], mapping:Mapping) {
  const nodes:Card[] = [];
  const edges:BuiltInEdge[] = [];
  let y = 0;
  function visit(step:Step, depth:number, parent?:string) {
    if (!step.label) { step.children.forEach(child => visit(child, depth, parent)); return; }
    const id = "step-" + nodes.length;
    const pos = step.from ?? (step.line ? mapping.starts[step.line-1] + (step.column ?? 1) - 1 : undefined);
    const live = step.from != null && mapping.running.some(a => mapping.starts[a.line-1]+a.column-1 === step.from);
    const open = mapping.jump && pos != null ? () => mapping.jump!(pos) : undefined;
    nodes.push({id, type:"script", position:{x:depth*26, y}, data:{step, live, selected:mapping.selected === step, open}});
    if (parent) edges.push({id, type:"smoothstep", pathOptions:{offset:6,borderRadius:3}, source:parent, target:id, style:{stroke:"var(--studio-text-muted)"}});
    y += 52;
    step.children.forEach(child => visit(child, depth+1, id));
  }
  trees.forEach(tree => { visit(tree,0); y+=14; });
  return {nodes,edges};
}

function Follow({id}:{id?:string}) {
  const ready = useNodesInitialized();
  const { getNode, getViewport, setCenter } = useReactFlow();
  const width = useStore(s => s.width), height = useStore(s => s.height);
  useEffect(() => {
    const node = ready && id ? getNode(id) : null;
    if (!node) return;
    const {x,y,zoom} = getViewport();
    const left = node.position.x * zoom + x, top = node.position.y * zoom + y;
    if (left < 0 || top < 0 || left + 248*zoom > width || top + 42*zoom > height-50)
      void setCenter(node.position.x+124, node.position.y+21, {zoom});
  }, [ready,id,getNode,getViewport,setCenter,width,height]);
  return null;
}

export function ScriptCanvas({trees, mapping, valid}:{trees:Step[]; mapping:Mapping; valid:boolean}) {
  const {nodes,edges} = useMemo(() => project(trees,mapping), [trees,mapping]);
  const {flowNodes,onNodesChange} = useReadOnlyFlowNodes(nodes);
  const target = nodes.find(n => n.data.live) ?? nodes.find(n => n.data.selected);
  return <div className="es-canvas" data-stale={!valid || undefined}>
    <small>Lines show nesting. Pan or zoom to explore.</small>
    <div className="es-flow">
      <ReactFlow nodes={flowNodes} edges={edges} nodeTypes={nodeTypes} onNodesChange={onNodesChange}
        nodesDraggable={false} nodesConnectable={false} elementsSelectable={false} edgesFocusable={false}
        nodesFocusable={false} edgesReconnectable={false} deleteKeyCode={null} minZoom={0.1} maxZoom={1.6}>
        <Background gap={18} size={1} color="var(--studio-border)"/>
        <ReadOnlyFlowControls nodeCount={flowNodes.length} miniMap={false} showInteractive={false}/>
        <FitReadOnlyFlowView nodeCount={flowNodes.length} miniMap={false} minReadableZoom={0.9}/>
        <RetainFlowViewport/>
        <Follow id={target?.id}/>
      </ReactFlow>
    </div>
  </div>;
}
