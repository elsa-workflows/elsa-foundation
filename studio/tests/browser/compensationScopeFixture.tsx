import { useState } from "react";
import type { Node } from "@xyflow/react";
import { CompensationScopeDesigner } from "../../../extensions/Workflows/studio/Elsa.Studio.Workflows/Client/src/compensation/CompensationScopeDesigner";
import {
  compensationScopeStructureKind,
  readCompensationSteps,
  withCompensationSteps
} from "../../../extensions/Workflows/studio/Elsa.Studio.Workflows/Client/src/compensation/compensationScope";
import type { WorkflowNodeData } from "../../../extensions/Workflows/studio/Elsa.Studio.Workflows/Client/src/workflow-model/workflowAdapter";
import type { ActivityNode } from "../../../extensions/Workflows/studio/Elsa.Studio.Workflows/Client/src/workflow-model/workflowTypes";

// Two reservations with handlers, then a confirmation that has none.
const labels: Record<string, string> = {
  reserve: "Reserve inventory",
  release: "Release inventory",
  deliver: "Reserve delivery",
  cancel: "Cancel delivery",
  confirm: "Confirm order"
};

function leaf(nodeId: string): ActivityNode {
  return { nodeId, activityVersionId: `${nodeId}-v1`, inputs: [], outputs: [] };
}

const initialScope: ActivityNode = {
  nodeId: "scope",
  activityVersionId: "scope-v1",
  inputs: [],
  outputs: [],
  structure: {
    kind: compensationScopeStructureKind,
    schemaVersion: "1.0.0",
    payload: {
      steps: [
        { name: "Reserve inventory", activity: leaf("reserve"), compensation: leaf("release") },
        { name: "Reserve delivery", activity: leaf("deliver"), compensation: leaf("cancel") },
        { name: "Confirm order", activity: leaf("confirm"), compensation: null }
      ]
    }
  }
};

function canvasNodes(): Node<WorkflowNodeData>[] {
  return Object.entries(labels).map(([id, label]) => ({
    id,
    type: "workflowActivity",
    position: { x: 0, y: 0 },
    data: { label, activityVersionId: `${id}-v1`, activityTypeKey: `Elsa.${label.replaceAll(" ", "")}`, childSlots: [], acceptsInbound: true, sourcePorts: [] }
  }));
}

export function CompensationScopeFixture({ readOnly }: { readOnly: boolean }) {
  const [scope, setScope] = useState(initialScope);
  const [selected, setSelected] = useState<string | null>(null);
  const [status, setStatus] = useState("");
  const [requested, setRequested] = useState("");

  return <main className="wf-tokens" style={{ display: "flex", flexDirection: "column", height: "100vh", background: "var(--studio-bg)" }}>
    <h1 style={{ position: "absolute", left: -10000 }}>Compensation scope fixture</h1>
    <CompensationScopeDesigner
      owner={scope}
      nodes={canvasNodes()}
      selectedNodeId={selected}
      readOnly={readOnly}
      onSelect={setSelected}
      onChangeSteps={(edit, nextStatus) => {
        setScope(current => withCompensationSteps(current, edit(readCompensationSteps(current))));
        setStatus(nextStatus);
      }}
      onRequestActivity={target => setRequested(`${target.kind}:${target.index}`)}
    />
    {/* What the host received, for the spec to read; hidden, so it is not part of the page under test. */}
    <div hidden>
      <output data-testid="fixture-status">{status}</output>
      <output data-testid="fixture-requested">{requested}</output>
      <output data-testid="fixture-steps">{readCompensationSteps(scope).map(step => step.name).join("|")}</output>
    </div>
  </main>;
}
