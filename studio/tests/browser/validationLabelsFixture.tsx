import React, { useState } from "react";
import { createEndpointContext } from "@elsa-workflows/studio-sdk";
import { StudioEditorPage } from "@elsa-workflows/studio-ui";
import { useTestRunObservation } from "../../../extensions/Workflows/studio/Elsa.Studio.Workflows/Client/src/test-runs/useTestRunObservation";
import { WorkflowRuntimePanel } from "../../../extensions/Workflows/studio/Elsa.Studio.Workflows/Client/src/editor/editorPanels";
import {
  createValidationActivityLabels,
  humanizeValidationErrors
} from "../../../extensions/Workflows/studio/Elsa.Studio.Workflows/Client/src/validation/validationActivityLabels";
import { toEditorIssues } from "../../../extensions/Workflows/studio/Elsa.Studio.Workflows/Client/src/validation/validationIssues";
import { flowchartStructureKind } from "../../../extensions/Workflows/studio/Elsa.Studio.Workflows/Client/src/workflow-model/flowchartStartNode";
import type {
  ActivityCatalogItem,
  ActivityNode,
  ValidationError,
  WorkflowDraft,
  WorkflowTestRunView
} from "../../../extensions/Workflows/studio/Elsa.Studio.Workflows/Client/src/workflow-model/workflowTypes";

const writeLine: ActivityCatalogItem = {
  activityVersionId: "write-line-v1",
  activityTypeKey: "Elsa.Activities.Console.WriteLine",
  version: "1.0.0",
  category: "Console",
  displayName: "Write Line",
  executionType: "Task",
  inputs: [{ referenceKey: "text", name: "Text", displayName: "Text" }],
  outputs: []
};

const namedId = "writeline-22ab948a";
const unnamedId = "writeline-7b09879d";

function activity(nodeId: string): ActivityNode {
  return { nodeId, activityVersionId: writeLine.activityVersionId, inputs: [], outputs: [] };
}

const rootActivity: ActivityNode = {
  nodeId: "root",
  activityVersionId: "flowchart-v1",
  inputs: [],
  outputs: [],
  structure: {
    kind: flowchartStructureKind,
    schemaVersion: "1",
    payload: {
      activities: [activity(namedId), activity(unnamedId)],
      connections: [{ source: { nodeId: namedId }, target: { nodeId: unnamedId } }],
      startNodeId: namedId
    }
  }
};

const draft: WorkflowDraft = {
  id: "draft-1",
  definitionId: "definition-1",
  sourceVersionId: null,
  state: { rootActivity },
  layout: [],
  activityPresentation: [{ nodeId: namedId, displayName: "Say hello" }],
  validationErrors: []
};

const catalogByVersion = new Map([[writeLine.activityVersionId, writeLine]]);
const activityLabels = createValidationActivityLabels({
  root: rootActivity,
  presentation: draft.activityPresentation,
  catalogByVersion
});

const warningFooter = new URLSearchParams(window.location.search).get("warnings") === "1";

const rawErrors: ValidationError[] = warningFooter ? [
  {
    type: "CompensationScope/ReplaySafeStep",
    message: "\"Charge card\" is marked safe to repeat, so if the process stops before Elsa records its attempt, recovery may not know whether it ran. If this is demo-only logging, no action is needed. If it performs a real external operation, replace it with an External activity and make retries safe with an idempotency key.",
    path: "scope/steps/0",
    severity: "Warning"
  },
  {
    type: "CompensationScope/ReplaySafeHandler",
    message: "The compensation of \"Charge card\" is marked safe to repeat, so if the process stops before Elsa records its attempt, recovery may run the undo again. If this is demo-only logging, no action is needed. If it performs a real external operation, replace it with an External activity and make the undo safe to retry with an idempotency key.",
    path: "scope/steps/0",
    severity: "Warning"
  }
] : [
  {
    type: "InputOutput/MissingRequired",
    message: `Required input 'Text' on activity '${namedId}' is missing or empty.`,
    path: `${namedId}/inputs/text`
  },
  {
    type: "Structure/DisconnectedNode",
    message: `Activity '${unnamedId}' is not connected to any other activity.`,
    path: unnamedId
  }
];

const rawReason = `VF-ACT-003: Activity node '${namedId}' omits required input 'text', which has no pinned default. Every published input must lower to exactly one canonical binding.`;

const context = createEndpointContext(`${window.location.origin}/rejected-fixture-api`);

export function ValidationLabelsFixture() {
  const errors = humanizeValidationErrors(rawErrors, activityLabels);
  const [testRun, setTestRun] = useState<WorkflowTestRunView>({
    testRunId: "test-run-1",
    definitionId: "definition-1",
    definitionVersionId: "draft:1",
    status: "Rejected",
    reason: rawReason
  });
  const runState = { draftSignature: "draft", view: testRun, endpointContext: context };
  const observation = useTestRunObservation({ context, testRun: runState, onRunViewUpdated: setTestRun });

  return (
    <main className="wf-editor validation-labels-fixture" data-testid="validation-labels-fixture">
      <StudioEditorPage title="Greeting" subject="workflow" issues={toEditorIssues(errors, { activityLabels, onSelectNode: () => {} })} />
      <WorkflowRuntimePanel
        testRun={runState}
        context={context}
        onRunViewUpdated={setTestRun}
        observation={observation}
        onOpenRun={() => {}}
        activityLabels={activityLabels}
      />
    </main>
  );
}
