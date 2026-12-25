import type { HTMLAttributes, ReactNode, RefObject } from "react";
import { Network } from "lucide-react";
import { Background, ControlButton, Controls, ReactFlow, type Node, type ReactFlowProps } from "@xyflow/react";
import { GraphOverflowMiniMap } from "./GraphOverflowMiniMap";
import type { WorkflowEdge, WorkflowNodeAvailabilityLookup } from "../editor/editorTypes";
import type { WorkflowNodeData } from "../workflow-model/workflowAdapter";
import type { CollectionSlotAction, WorkflowNodeResize, WorkflowSlotNavigation } from "./contexts";
import {
  WorkflowEdgeActionsContext,
  WorkflowNodeActionsContext,
  WorkflowNodeAvailabilityContext,
  WorkflowNodeResizeContext,
  WorkflowSlotNavigationContext,
  CollectionSlotActionsContext
} from "./contexts";
import type { WorkflowEdgeActions, WorkflowNodeActions } from "./contexts";
import { edgeTypes, nodeTypes } from "./graph";
import { workflowCanvasAriaLabelConfig } from "./workflowAccessibility";
import { RetainFlowViewport } from "./RetainFlowViewport";

export interface GraphAuthoringCanvasProps {
  canvasRef?: RefObject<HTMLDivElement | null>;
  canvasProps?: Omit<HTMLAttributes<HTMLDivElement>, "children">;
  reactFlowProps: ReactFlowProps<Node<WorkflowNodeData>, WorkflowEdge>;
  edgeActions?: WorkflowEdgeActions | null;
  nodeActions?: WorkflowNodeActions | null;
  nodeResize?: WorkflowNodeResize | null;
  availabilityLookup?: WorkflowNodeAvailabilityLookup | null;
  slotNavigation?: WorkflowSlotNavigation | null;
  collectionAction?: CollectionSlotAction | null;
  /** Arranges the activities. Leave it out for a canvas that can't be arranged. */
  onAutoLayout?(): void;
  overlays?: ReactNode;
}

/**
 * Shared controlled canvas surface. Resource hosts own document state and persistence while this
 * component owns the common React Flow primitives, contexts, accessibility, and viewport chrome.
 */
export function GraphAuthoringCanvas({
  canvasRef,
  canvasProps,
  reactFlowProps,
  edgeActions = null,
  nodeActions = null,
  nodeResize = null,
  availabilityLookup = null,
  slotNavigation = null,
  collectionAction = null,
  onAutoLayout,
  overlays
}: GraphAuthoringCanvasProps) {
  const className = ["wf-canvas", canvasProps?.className].filter(Boolean).join(" ");
  return (
    <div {...canvasProps} className={className} ref={canvasRef}>
      <WorkflowEdgeActionsContext.Provider value={edgeActions}>
        <WorkflowNodeActionsContext.Provider value={nodeActions}>
          <WorkflowNodeResizeContext.Provider value={nodeResize}>
          <WorkflowNodeAvailabilityContext.Provider value={availabilityLookup}>
            <WorkflowSlotNavigationContext.Provider value={slotNavigation}>
              <CollectionSlotActionsContext.Provider value={collectionAction}>
              <ReactFlow<Node<WorkflowNodeData>, WorkflowEdge>
                nodeTypes={nodeTypes}
                edgeTypes={edgeTypes}
                minZoom={0.2}
                maxZoom={1.8}
                nodeDragThreshold={5}
                selectionOnDrag
                multiSelectionKeyCode={["Shift", "Meta", "Control"]}
                panActivationKeyCode={null}
                ariaLabelConfig={workflowCanvasAriaLabelConfig}
                defaultEdgeOptions={{ type: "workflow" }}
                {...reactFlowProps}
              >
                <Background gap={18} size={1} />
                <Controls orientation="horizontal" showInteractive={false}>
                  {onAutoLayout ? <ControlButton onClick={onAutoLayout} aria-label="Auto-layout" title="Arrange the activities"><Network aria-hidden="true" /></ControlButton> : null}
                </Controls>
                <RetainFlowViewport />
                <GraphOverflowMiniMap />
              </ReactFlow>
              </CollectionSlotActionsContext.Provider>
            </WorkflowSlotNavigationContext.Provider>
          </WorkflowNodeAvailabilityContext.Provider>
          </WorkflowNodeResizeContext.Provider>
        </WorkflowNodeActionsContext.Provider>
      </WorkflowEdgeActionsContext.Provider>
      {overlays}
    </div>
  );
}
