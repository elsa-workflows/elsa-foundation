import { useCallback, useEffect, useMemo, useRef, useState } from "react";
import {
  applyEdgeChanges,
  applyNodeChanges,
  type EdgeChange,
  type Node,
  type NodeChange
} from "@xyflow/react";
import type { WorkflowNodeData } from "../workflow-model/workflowAdapter";
import type { WorkflowEdge } from "../editor/editorTypes";
import type { GraphDocumentAdapter } from "./graphDocumentAdapter";
import type { GraphCanvasCommitOptions } from "./useGraphCanvasInteractions";

export interface GraphAuthoringCanvasModel {
  nodes: Node<WorkflowNodeData>[];
  edges: WorkflowEdge[];
}

export function useGraphAuthoringCanvas<TDocument>({
  document,
  adapter,
  selectedNodeId = null,
  buildModel,
  applyModel,
  reconcileDocument,
  onChange
}: {
  document: TDocument;
  adapter: GraphDocumentAdapter<TDocument>;
  /**
   * Re-applied whenever the canvas is rebuilt from the document, so a node stays visibly selected
   * across an inspector edit. Read through a ref: making it a dependency would rebuild (and discard
   * uncommitted canvas state) on every selection change.
   */
  selectedNodeId?: string | null;
  buildModel(root: ReturnType<GraphDocumentAdapter<TDocument>["readRoot"]>, layout: ReturnType<GraphDocumentAdapter<TDocument>["readLayout"]>, document: TDocument): GraphAuthoringCanvasModel;
  applyModel(
    document: TDocument,
    nodes: Node<WorkflowNodeData>[],
    edges: WorkflowEdge[],
    options?: GraphCanvasCommitOptions
  ): TDocument;
  reconcileDocument?(previous: TDocument, next: TDocument): TDocument;
  onChange(document: TDocument): void;
}) {
  const selectedNodeIdRef = useRef(selectedNodeId);
  selectedNodeIdRef.current = selectedNodeId;
  const derive = useCallback(
    (source: TDocument): GraphAuthoringCanvasModel => {
      const model = buildModel(adapter.readRoot(source), adapter.readLayout(source), source);
      return {
        ...model,
        nodes: model.nodes.map(node => ({ ...node, selected: node.id === selectedNodeIdRef.current }))
      };
    },
    [adapter, buildModel]
  );
  const initial = useMemo(() => derive(document), [derive, document]);
  const [nodes, setNodes] = useState(initial.nodes);
  const [edges, setEdges] = useState(initial.edges);
  // A second edit can follow before the first one returns through the props.
  const documentRef = useRef(document);

  useEffect(() => {
    documentRef.current = document;
    const model = derive(document);
    setNodes(model.nodes);
    setEdges(model.edges);
  }, [derive, document]);

  const commitDocument = useCallback((candidate: TDocument) => {
    const next = reconcileDocument?.(documentRef.current, candidate) ?? candidate;
    const model = derive(next);
    documentRef.current = next;
    onChange(next);
    setNodes(model.nodes);
    setEdges(model.edges);
  }, [derive, onChange, reconcileDocument]);

  const commitCanvas = useCallback((
    nextNodes: Node<WorkflowNodeData>[],
    nextEdges: WorkflowEdge[] = edges,
    options?: GraphCanvasCommitOptions
  ) => commitDocument(applyModel(documentRef.current, nextNodes, nextEdges, options)), [applyModel, commitDocument, edges]);

  return {
    nodes,
    edges,
    /** The document with every committed edit, also the ones that did not return through the props yet. */
    readDocument: useCallback(() => documentRef.current, []),
    setNodes,
    setEdges,
    onNodesChange: (changes: NodeChange<Node<WorkflowNodeData>>[]) =>
      setNodes(current => applyNodeChanges(changes, current)),
    onEdgesChange: (changes: EdgeChange<WorkflowEdge>[]) =>
      setEdges(current => applyEdgeChanges(changes, current)),
    commitCanvas,
    commitDocument
  };
}
