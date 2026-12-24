import { DialogHost } from "../../src/essentials/Elsa.Studio.Hosting/Client/src/app/ui/dialog/DialogHost";
import { dialogs } from "../../src/essentials/Elsa.Studio.Hosting/Client/src/app/dialogs";
import { setDialogs } from "../../../extensions/Workflows/studio/Elsa.Studio.Workflows/Client/src/shared/dialogs";
import "../../src/essentials/Elsa.Studio.Hosting/Client/src/app/styles.css";
import "../../../extensions/Workflows/studio/Elsa.Studio.Workflows/Client/src/workspaceAppearance.css";
import { ThemeProvider } from "../../src/essentials/Elsa.Studio.Hosting/Client/src/app/components/ThemeProvider";
import { writeAppearancePreferences, type ThemeModePreference } from "../../src/essentials/Elsa.Studio.Hosting/Client/src/app/themes/appearance";
import React, { lazy, Suspense, useMemo, useRef, useState } from "react";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import type {
  StudioActivityDefinitionImplementationEditorProps,
  StudioAiContributionApi,
  StudioEndpointContext,
  StudioExpressionEditorContribution
} from "@elsa-workflows/studio-sdk";
import { createNotificationController } from "@elsa-workflows/studio-sdk";
import { setNotifications } from "../../../extensions/Workflows/studio/Elsa.Studio.Workflows/Client/src/shared/notifications";
import { ToastHost } from "../../src/essentials/Elsa.Studio.Hosting/Client/src/app/ui/feedback/ToastHost";
import { activityGraphDiagnosticFocusEvent } from "../../../extensions/Workflows/studio/Elsa.Studio.Workflows/Client/src/activity-definitions/graph/activityGraphDiagnosticFocus";
import { ActivityGraphImplementationEditor } from "../../../extensions/Workflows/studio/Elsa.Studio.Workflows/Client/src/activity-definitions/graph/ActivityGraphImplementationEditor";
import { WorkflowInstanceDetailsWorkbench } from "../../../extensions/Workflows/studio/Elsa.Studio.Workflows/Client/src/runs/WorkflowInstances";
import { WorkflowExecutableInspectorWorkbench } from "../../../extensions/Workflows/studio/Elsa.Studio.Workflows/Client/src/executables/WorkflowExecutableInspector";
import {
  bpmnActivity,
  collectionActivity,
  flowchartActivity,
  flowchartNode,
  sequenceActivity,
  sequenceNode,
  forEachActivity,
  ifActivity,
  ifNode,
  whileActivity,
  whileNode,
  forEachNode,
  leafNode,
  writeLine
} from "../../../extensions/Workflows/studio/Elsa.Studio.Workflows/Client/src/__tests__/fixtures";
import { JavaScriptExpandedEditor, JavaScriptInlineEditor } from "../../../extensions/ExpressionEditors.JavaScript/studio/Elsa.Studio.ExpressionEditors.JavaScript/Client/src/module";
import type { ActivityCatalogItem, ActivityNode, WorkflowDraft } from "../../../extensions/Workflows/studio/Elsa.Studio.Workflows/Client/src/workflow-model/workflowTypes";
import { collectActivityNodeIds, createActivityNode, getChildSlots } from "../../../extensions/Workflows/studio/Elsa.Studio.Workflows/Client/src/workflow-model/workflowAdapter";
import { builtInPropertyEditors } from "../../src/essentials/Elsa.Studio.Hosting/Client/src/app/propertyEditors";
import { activityGraphLayoutFromDesign } from "../../../extensions/Workflows/studio/Elsa.Studio.Workflows/Client/src/activity-definitions/graph/activityGraphDocumentAdapter";

const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false }, mutations: { retry: false } } });
const WorkflowEditor = lazy(() => import("../../../extensions/Workflows/studio/Elsa.Studio.Workflows/Client/src/editor/WorkflowEditor").then(module => ({ default: module.WorkflowEditor })));
const bpmnDecisionFixture = new URLSearchParams(window.location.search).get("bpmn-decision");
const adaptivePorts = new URLSearchParams(window.location.search).get("adaptive-ports");
const collectionSlotsFixture = new URLSearchParams(window.location.search).get("collection-slots");
function collectionFixtureCatalog(conditions = collectionSlotsFixture === "switch-conditions" || collectionSlotsFixture === "switch-ports") {
  const catalog = collectionActivity(collectionSlotsFixture === "parallel" ? "parallel" : "switch");
  if (conditions) {
    catalog.activityVersionId = "activity-switch-4.1";
    const facet = catalog.designFacets![0] as { schemaVersion: string; payload: { slots: Record<string, unknown>[] } };
    facet.schemaVersion = "2.0.0";
    Object.assign(facet.payload.slots[0], { itemIdProperty: "caseId", conditionProperty: "condition" });
  }
  return catalog;
}
const staleValidationsFixture = new URLSearchParams(window.location.search).get("stale-validations");
const persistFixture = Boolean(adaptivePorts || collectionSlotsFixture || bpmnDecisionFixture || staleValidationsFixture
  || new URLSearchParams(window.location.search).has("runtime-summary"));
const adaptiveStorageKey = `adaptive-ports:${window.location.search}`;

const writeLineCatalog: ActivityCatalogItem = {
  ...writeLine,
  inputs: [{
    referenceKey: "text",
    name: "Text",
    typeName: "System.String",
    displayName: new URLSearchParams(window.location.search).has("long-label")
      ? "Message to include when notifying the customer about their completed order"
      : "Text",
    description: "Text to write.",
    order: 0,
    category: "General",
    isBrowsable: true,
    uiHint: "singleline",
    isWrapped: true,
    defaultSyntax: "Literal"
  }],
  ports: adaptivePorts === "branches" ? [
    { type: "outcome", name: "True", displayName: "True", isBrowsable: true },
    { type: "outcome", name: "False", displayName: "False", isBrowsable: true }
  ] : adaptivePorts === "outcomes" ? ["Approve", "Reject", "Unmatched"].map(name => ({ type: "outcome", name, displayName: name, isBrowsable: true }))
    : [{ name: "Done", displayName: "Done", isBrowsable: true }],
  available: true
};
const runEtlCatalog: ActivityCatalogItem = {
  ...writeLineCatalog, activityVersionId: "run-etl-v1", activityTypeKey: "Elsa.RunEtl", displayName: "Run Etl",
  inputs: [{ referenceKey: "Pipeline", name: "Pipeline", displayName: "Pipeline", typeName: "System.String", isRequired: true }]
};
const missingPipeline = { type: "InputOutput/MissingRequired", path: "write-one/inputs/Pipeline", message: 'Required input "Pipeline" on Run Etl is empty.' };

const denseOutcomeCatalog: ActivityCatalogItem = {
  ...writeLineCatalog,
  activityVersionId: "dense-outcomes-v1",
  ports: Array.from({ length: 30 }, (_, index) => ({ type: "outcome", name: `Case ${index + 1}`, displayName: `Case ${index + 1}` }))
};

const runLayoutFixture = new URLSearchParams(window.location.search).has("run-layout");
const executableIdentityFieldsFixture = new URLSearchParams(window.location.search).has("identity-fields");

const workflowStartFixture = new URLSearchParams(window.location.search).has("workflow-start");
const httpEndpointCatalog: ActivityCatalogItem = {
  ...writeLineCatalog,
  activityVersionId: "http-endpoint-v1",
  activityTypeKey: "Elsa.HttpEndpoint",
  displayName: "Http Endpoint",
  inputs: [
    { name: "CanStartWorkflow", referenceKey: "CanStartWorkflow", displayName: "Start new workflows", typeName: "System.Boolean", isWrapped: true, defaultSyntax: "Literal", isBrowsable: true, tier: "Setting" },
    { name: "Path", referenceKey: "Path", displayName: "Path", typeName: "System.String", isWrapped: true, defaultSyntax: "Literal", isBrowsable: true }
  ]
};

const notifyBuyer: ActivityNode = staleValidationsFixture ? { ...leafNode("write-one"), activityVersionId: runEtlCatalog.activityVersionId, inputs: [] } : workflowStartFixture ? {
  nodeId: "write-one", activityVersionId: "http-endpoint-v1", outputs: [],
  inputs: [
    { referenceKey: "CanStartWorkflow", value: { expressionType: "Literal", value: "true" } },
    { referenceKey: "Path", value: { expressionType: "Literal", value: "/hello" } }
  ]
} : {
  ...leafNode("write-one"),
  inputs: [{
    referenceKey: "text",
    value: { value: "buyer.email", expressionType: "JavaScript" }
  }]
};

function editorDraft(): WorkflowDraft {
  const composition = new URLSearchParams(window.location.search).get("composition");
  const sequence = composition === "sequence";
  const root = composition === "bpmn" ? createActivityNode(bpmnActivity, "bpmn-root") : sequence
    ? sequenceRootActivity()
    : flowchartNode("flow-root", [notifyBuyer, leafNode("write-two")]);
  if (!sequence && composition !== "bpmn") root.structure!.payload.connections = [{
    id: "flow-write-one-write-two",
    source: { nodeId: "write-one", port: "Done" },
    target: { nodeId: "write-two" }
  }];
  if (runLayoutFixture && composition === "bpmn") {
    root.structure!.payload = {
      activities: [notifyBuyer],
      // Deliberately keep element storage order different from the visual execution order.
      elements: [
        { elementId: "start", elementType: "startEvent" },
        { elementId: "end", elementType: "endEvent" },
        { elementId: "write-task", elementType: "task", childNodeId: "write-one" }
      ],
      sequenceFlows: [
        { flowId: "start-write", sourceRef: "start", targetRef: "write-task" },
        { flowId: "write-end", sourceRef: "write-task", targetRef: "end" }
      ]
    };
  }
  if (adaptivePorts && !sequence) {
    if (composition === "bpmn") {
      root.structure!.payload = { activities: [notifyBuyer, leafNode("write-two")],
        elements: [
          { elementId: "write-one", elementType: "task", childNodeId: "write-one" },
          { elementId: "write-two", elementType: "task", childNodeId: "write-two" }
        ], sequenceFlows: [{ flowId: "flow-write-one-write-two", sourceRef: "write-one", targetRef: "write-two" }] };
    } else {
      root.structure!.payload.activities = [adaptivePorts === "dense" ? { ...notifyBuyer, activityVersionId: denseOutcomeCatalog.activityVersionId } : notifyBuyer, leafNode("write-two"), leafNode("write-three")];
      root.structure!.payload.connections = [{ id: "flow-write-one-write-two",
        source: { nodeId: "write-one", port: adaptivePorts === "branches" ? "True" : adaptivePorts === "outcomes" ? "Approve" : "Done" }, target: { nodeId: "write-two" } },
      ...(adaptivePorts === "branches" ? [{ id: "flow-false", source: { nodeId: "write-one", port: "False" }, target: { nodeId: "write-three" } }] : []),
      ...(adaptivePorts === "outcomes" ? [{ id: "flow-reject", source: { nodeId: "write-one", port: "Reject" }, target: { nodeId: "write-three" } }] : [])];
      if (adaptivePorts === "dense") root.structure!.payload.connections = Array.from({ length: 30 }, (_, index) => ({
        id: `flow-case-${index + 1}`, source: { nodeId: "write-one", port: `Case ${index + 1}` }, target: { nodeId: "write-two" }
      }));
    }
  }
  if (collectionSlotsFixture) {
    const activity = collectionFixtureCatalog();
    const collectionOwner = createActivityNode(activity, "collection-owner");
    if (collectionSlotsFixture === "switch-upgrade") collectionOwner.structure!.payload.cases = [{ match: "Approved", activity: null }];
    if (collectionSlotsFixture === "switch-upgrade" && new URLSearchParams(window.location.search).has("secret-value"))
      collectionOwner.inputs = [{ referenceKey: "Value", value: { expressionType: "Secret", value: { name: "preserved-secret" } } }];
    if (collectionSlotsFixture === "switch-conditions" && new URLSearchParams(window.location.search).has("read-only"))
      collectionOwner.structure!.payload.cases = [{ caseId: "readonly", match: "Approved", condition: { referenceKey: "Case:readonly:Condition", value: { expressionType: "JavaScript", value: "true" } }, activity: null }];
    root.structure!.payload.activities = [collectionOwner];
    if (collectionSlotsFixture === "switch-ports") {
      collectionOwner.structure!.payload.cases = ["Approved", "Rejected"].map((match, index) => ({
        match, caseId: `case-${index}`, activity: null,
        condition: { referenceKey: `Case:case-${index}:Condition`, value: { expressionType: "Literal", value: index === 0 } }
      }));
      root.structure!.payload.activities.push(leafNode("write-one"), leafNode("write-two"));
    }
    if (!sequence) root.structure!.payload.connections = [];
    if (composition === "bpmn") {
      root.structure!.payload.elements = [{ elementId: "collection-element", elementType: "task", childNodeId: "collection-owner" }];
      root.structure!.payload.sequenceFlows = [];
    }
  }
  if (bpmnDecisionFixture) root.structure!.payload = {
    activities: bpmnDecisionFixture === "unbound" ? [] : [{ nodeId: "decision", activityVersionId: "decision-v1", inputs: [], outputs: [], structure: null }],
    elements: [
      { elementId: "decision-element", elementType: bpmnDecisionFixture.startsWith("legacy") ? "task" : "exclusiveGateway",
        ...(bpmnDecisionFixture !== "unbound" ? { childNodeId: "decision" } : {}),
        ...(bpmnDecisionFixture === "legacy-loop" ? { loopCharacteristics: { kind: "standard" } } : {}) },
      { elementId: "high-end", elementType: "endEvent", name: "High" },
      { elementId: "low-end", elementType: "endEvent", name: "Low" }
    ],
    sequenceFlows: [
      { flowId: "high-flow", sourceRef: "decision-element", targetRef: "high-end" },
      { flowId: "low-flow", sourceRef: "decision-element", targetRef: "low-end" }
    ]
  };
  return {
    id: "draft-1",
    definitionId: "definition-1",
    state: { variables: [], rootActivity: root, inputs: [], outputs: [] },
    layout: runLayoutFixture ? [
      { nodeId: "start", x: 100, y: 180 }, { nodeId: "write-task", x: 360, y: 160 }, { nodeId: "end", x: 780, y: 180 }
    ] : bpmnDecisionFixture ? [
      { nodeId: "decision-element", x: 220, y: 200 }, { nodeId: "high-end", x: 480, y: 80 }, { nodeId: "low-end", x: 480, y: 320 }
    ] : collectionSlotsFixture === "switch-ports" ? [
      { nodeId: "collection-owner", x: 120, y: 160 },
      { nodeId: "write-one", x: 540, y: 40 }, { nodeId: "write-two", x: 540, y: 360 }
    ] : adaptivePorts === "outcomes" ? [
      // A User Task-style decision laid out left to right, as the composed User Task journey lays it out (#4064).
      { nodeId: "write-one", x: 100, y: 200 }, { nodeId: "write-two", x: 560, y: 80 }, { nodeId: "write-three", x: 560, y: 320 }
    ] : adaptivePorts ? [
      { nodeId: "write-one", x: 200, y: 80 },
      { nodeId: "write-two", x: adaptivePorts === "offset" ? 305 : 200, y: adaptivePorts === "offset" ? 430 : adaptivePorts === "dense" ? 1100 : 320 },
      { nodeId: "write-three", x: 600, y: 80 }
    ] : [
      { nodeId: "write-one", x: 420, y: 180 },
      { nodeId: "write-two", x: 720, y: 180 }
    ],
    activityPresentation: [{ nodeId: "write-one", displayName: staleValidationsFixture ? "Run Etl" : workflowStartFixture ? "Http Endpoint" : "Notify buyer" }],
    validationErrors: staleValidationsFixture ? [missingPipeline] : []
  };
}

const rootSlots = new URLSearchParams(window.location.search).get("root-slots");
const slotAssignment = new URLSearchParams(window.location.search).get("slot-assignment");
function sequenceRootActivity(): ActivityNode {
  if (rootSlots) return ifNode("if-root", rootSlots === "empty" ? null : leafNode("then-sibling"), rootSlots === "filled" ? sequenceNode("else-sequence", [leafNode("else-leaf")]) : null);
  if (slotAssignment) {
    const loop = whileNode("while", null);
    return slotAssignment === "root" ? loop : sequenceNode("sequence-root", [loop]);
  }
  return sequenceNode("sequence-root", [
    notifyBuyer,
    forEachNode("loop", sequenceNode("body", [leafNode("nested")])),
    leafNode("write-two")
  ]);
}

function activityGraphSequenceValue(): StudioActivityDefinitionImplementationEditorProps["value"] {
  if (persistFixture) {
    const draft = editorDraft();
    return { payload: { rootActivity: draft.state.rootActivity, variables: [], outputMappings: [], outcomeMappings: [] }, layout: activityGraphLayoutFromDesign(draft.layout) };
  }
  return {
    payload: {
      rootActivity: new URLSearchParams(window.location.search).get("composition") === "bpmn" ? createActivityNode(bpmnActivity, "bpmn-root") : sequenceRootActivity(),
      variables: [],
      outputMappings: [],
      outcomeMappings: []
    },
    layout: []
  };
}

const expressionEditors: StudioExpressionEditorContribution[] = [{
  id: "browser.javascript-expression-editor",
  supports: context => context.syntax === "JavaScript",
  surfaces: { inline: JavaScriptInlineEditor, expanded: JavaScriptExpandedEditor }
}];

const paletteTheme = new URLSearchParams(window.location.search).get("palette-theme");
if (paletteTheme) writeAppearancePreferences({ themeId: paletteTheme, mode: (new URLSearchParams(window.location.search).get("appearance") ?? "light") as ThemeModePreference, navigation: "left" });

export function ActivityDuplicateEditorFixture() {
  return paletteTheme ? <ThemeProvider><ActivityDuplicateEditorFixtureContent /></ThemeProvider> : <ActivityDuplicateEditorFixtureContent />;
}

function ActivityDuplicateEditorFixtureContent() {
  const [notifications] = useState(() => {
    const controller = createNotificationController();
    controller.setScope("editor-fixture");
    setNotifications(controller.api);
    return controller;
  });
  const instanceHost = new URLSearchParams(window.location.search).get("host") === "instance";
  const executableHost = new URLSearchParams(window.location.search).get("host") === "executable";
  const motionFixture = new URLSearchParams(window.location.search).has("execution-motion");
  const live = useRef({ status: "Running", disconnected: false });
  const context = useMemo(() => createEditorContext(instanceHost || motionFixture ? live.current : undefined), [instanceHost, motionFixture]);
  const activityHost = new URLSearchParams(window.location.search).get("host") === "activity";
  const ai = useMemo(() => ({
    promptActions: { list: () => {
      const params = new URLSearchParams(window.location.search);
      if (params.get("host") === "executable" && params.has("toolbar-explain")) return [{
        id: "weaver.workflows.explain-executable",
        label: "Explain executable",
        createPrompt: context => ({ message: "Explain this executable", mode: "enqueue", attachments: [], context })
      }];
      return params.has("toolbar-explain") ? [{ id: "weaver.workflows.explain-instance", label: "Explain run", createPrompt: () => ({ message: "Explain this run", mode: "enqueue", attachments: [] }) }] : [];
    } },
    providerAvailability: { get: () => false, subscribe: () => () => undefined },
    dispatchPrompt: () => undefined
  } as unknown as StudioAiContributionApi), []);

  setDialogs(dialogs);
  return (
    <div className={`activity-duplicate-editor${instanceHost || executableHost ? " wf-page wf-page--run-workbench" : ""}${executableHost ? " wf-page--executable-inspector" : ""}`} data-testid="activity-duplicate-editor">
      <DialogHost />
      {instanceHost || motionFixture ? <div aria-label="Fixture runtime controls"><button onClick={() => { live.current.status = "Completed"; }}>Complete fixture execution</button>
        <button onClick={() => { live.current.disconnected = true; }}>Disconnect fixture reads</button><button onClick={() => { live.current.disconnected = false; }}>Reconnect fixture reads</button></div> : null}
      <QueryClientProvider client={queryClient}>
        {executableHost ? <WorkflowExecutableInspectorWorkbench context={context} ai={ai} artifactId="editor-artifact" sourceReferenceId={null} onSelectReference={() => undefined} runInputEditors={[]} /> : instanceHost ? <WorkflowInstanceDetailsWorkbench context={context} ai={ai} workflowExecutionId="editor-execution" initialHistorySearch="?view=diagram" expressionEditors={expressionEditors} navigate={() => undefined} /> : activityHost
          ? <ControlledActivityGraphFixture context={context} />
          : <Suspense fallback={<p role="status">Loading workflow designer…</p>}><WorkflowEditor
              context={context}
              definitionId="definition-1"
              ai={ai}
              propertyEditors={workflowStartFixture ? builtInPropertyEditors : []}
              expressionEditors={expressionEditors}
              runInputEditors={[]}
              workflowDesignerPanels={[]}
              autosaveEnabledByDefault={Boolean(staleValidationsFixture)}
              onBack={() => undefined}
            /></Suspense>}
      </QueryClientProvider>
      <ToastHost controller={notifications} navigate={path => window.history.pushState({}, "", path)} />
    </div>
  );
}

function ControlledActivityGraphFixture({ context }: { context: StudioEndpointContext }) {
  const [value, setValue] = useState<StudioActivityDefinitionImplementationEditorProps["value"]>(() => persistFixture && sessionStorage.getItem(adaptiveStorageKey)
    ? JSON.parse(sessionStorage.getItem(adaptiveStorageKey)!) : activityGraphSequenceValue());
  const readOnly = new URLSearchParams(window.location.search).has("read-only");
  const [diagnosticResult, setDiagnosticResult] = useState("");
  return <><ActivityGraphImplementationEditor
    context={context}
    definitionId="definition-1"
    draftId="draft-1"
    revision={1}
    providerKey="elsa.activity-graph"
    providerSchemaVersion="2"
    manifestFingerprint="sha256:browser-activity-duplicate"
    contract={{ contractSchemaVersion: "1", inputs: [], outputs: [], outcomes: [] }}
    propertyEditors={[]}
    expressionEditors={expressionEditors}
    graphAuthoringPanels={[]}
    historyResetKey="draft-1:activity-sequence"
    value={value}
    readOnly={readOnly}
    onChange={next => { setValue(next); if (persistFixture) sessionStorage.setItem(adaptiveStorageKey, JSON.stringify(next)); }}
  />{rootSlots && readOnly ? <><button onClick={() => document.querySelector("[data-provider-diagnostic-focus-root]")!.dispatchEvent(new CustomEvent(activityGraphDiagnosticFocusEvent, {
    cancelable: true, detail: { location: { referenceKey: "else-leaf" }, complete: (result: { kind: string }) => setDiagnosticResult(result.kind) }
  }))}>Focus Else diagnostic</button><output data-testid="diagnostic-result">{diagnosticResult}</output></> : null}{slotAssignment || rootSlots ? <output hidden data-testid="activity-graph-payload">{JSON.stringify(value.payload)}</output> : null}</>;
}

export function createEditorContext(live?: { status: string; disconnected: boolean }): StudioEndpointContext {
  let draft = persistFixture && new URLSearchParams(window.location.search).get("host") !== "activity" && sessionStorage.getItem(adaptiveStorageKey)
    ? JSON.parse(sessionStorage.getItem(adaptiveStorageKey)!) as WorkflowDraft : editorDraft();
  const runCanvas = new URLSearchParams(window.location.search).get("run-canvas");
  const runExpiresAt = new URLSearchParams(window.location.search).get("run-expires-at");
  const hostPersistenceMode = new URLSearchParams(window.location.search).get("host-persistence-mode");
  const iterationFixture = new URLSearchParams(window.location.search).has("iteration-provenance");
  const motionFixture = new URLSearchParams(window.location.search).has("execution-motion");
  const paletteFixtures: ActivityCatalogItem[] = new URLSearchParams(window.location.search).has("palette-context") ? [
    bpmnActivity,
    { ...writeLineCatalog, activityVersionId: "decision-v1", activityTypeKey: "Elsa.BpmnDecision", displayName: "BPMN Decision", category: "BPMN", inputs: [{
      referenceKey: "Outcome", name: "Outcome", typeName: "System.String", displayName: "Outcome", order: 0,
      isBrowsable: true, isWrapped: true, defaultSyntax: "Literal"
    }], paletteHints: { containerModes: ["bpmn"], description: "BPMN Decision is intended for a gateway in a BPMN Process." } },
    { ...writeLineCatalog, activityVersionId: "complete-v1", activityTypeKey: "Elsa.Complete", displayName: "Complete", paletteHints: { resourceKinds: ["activity-definition-graph"] } }
  ] : [];
  const catalog = [writeLineCatalog, ...(staleValidationsFixture ? [runEtlCatalog] : []), flowchartActivity, sequenceActivity, forEachActivity, ...(slotAssignment ? [whileActivity] : []), ...(rootSlots ? [ifActivity] : []), ...paletteFixtures, ...((adaptivePorts || collectionSlotsFixture || runLayoutFixture) && !bpmnDecisionFixture ? [bpmnActivity] : []), ...(adaptivePorts === "dense" ? [denseOutcomeCatalog] : []), ...(workflowStartFixture ? [httpEndpointCatalog] : []), ...(collectionSlotsFixture ? [collectionFixtureCatalog(), ...(collectionSlotsFixture === "switch-upgrade" ? [collectionFixtureCatalog(true)] : [])] : [])];
  const validationReads: boolean[] = [];
  (window as Window & { staleValidationReads?: boolean[] }).staleValidationReads = validationReads;
  const hasEtl = () => !!draft.state.rootActivity && collectActivityNodeIds(draft.state.rootActivity, catalog).has("write-one");
  const compiled = (node: ActivityNode): object => ({
    executableNodeId: `exec-${node.nodeId}`, authoredActivityId: node.nodeId,
    activityType: catalog.find(item => item.activityVersionId === node.activityVersionId)?.activityTypeKey ?? "unknown",
    activityTypeVersion: "1.0.0", inputBindings: [], structureKind: node.structure?.kind,
    childSlots: getChildSlots(node, catalog).map(slot => ({ name: `${catalog.find(item => item.activityVersionId === node.activityVersionId)?.activityTypeKey.split(".").at(-1)}.${slot.id.split(":").at(-1)!.replace(/^./, value => value.toUpperCase())}`, activities: slot.activities.map(compiled) })),
    ...(node.structure?.kind === "elsa.bpmn.structure" ? { bpmnStructure: {
      elements: (node.structure.payload.elements as Array<{ childNodeId?: string }>).map(element => ({ ...element, ...(element.childNodeId ? { childNodeId: `exec-${element.childNodeId}` } : {}) })),
      sequenceFlows: node.structure.payload.sequenceFlows
    } } : {}),
    ...(node.structure?.kind === "elsa.flowchart.structure" ? { connections: node.structure.payload.connections } : {})
  });
  const runtimeNodes: Array<{ node: ActivityNode; parent: string | null }> = [];
  const visit = (node: ActivityNode, parent: string | null) => {
    runtimeNodes.push({ node, parent });
    getChildSlots(node, catalog).forEach(slot => slot.activities.forEach(child => visit(child, node.nodeId)));
  };
  visit(draft.state.rootActivity!, null);
  const predecessors = new Map<string, string>();
  for (const { node } of runtimeNodes) for (const slot of getChildSlots(node, catalog))
    slot.activities.forEach((child, index) => { if (index > 0) predecessors.set(child.nodeId, slot.activities[index - 1].nodeId); });
  const records = runtimeNodes.flatMap(({ node, parent }) => Array.from({ length: runCanvas === "repeated" && node.nodeId === "write-one" ? 10 : 1 }, (_, index) => ({
    activityExecutionId: `activity-exec-${node.nodeId}${runCanvas === "repeated" && node.nodeId === "write-one" ? `-${index + 1}` : ""}`,
    workflowExecutionId: "editor-execution", executableNodeId: `exec-${node.nodeId}`, authoredActivityId: node.nodeId,
    activityType: catalog.find(item => item.activityVersionId === node.activityVersionId)?.activityTypeKey ?? "unknown", activityTypeVersion: "1.0.0",
    parentActivityExecutionId: parent ? `activity-exec-${parent}` : null,
    ...(iterationFixture && node.nodeId === "write-one" ? { iterationId: `iteration-${index + 1}`,
      provenance: { parentActivityExecutionId: parent ? `activity-exec-${parent}` : null, iterationId: `iteration-${index + 1}` } } : {}),
    ...(motionFixture ? { outcomeNames: ["Done"], provenance: { parentActivityExecutionId: parent ? `activity-exec-${parent}` : null,
      schedulingActivityExecutionId: `activity-exec-${predecessors.get(node.nodeId) ?? parent}`,
      schedulingCause: draft.state.rootActivity?.structure?.kind === "elsa.sequence.structure" ? "ActivityCompletion" : "continuation" } } : {}),
    scheduledAt: "2026-10-27T10:00:00Z", status: runCanvas === "incident" && node.nodeId === "write-two" ? "Faulted" : "Completed", metadata: {}, position: index + 1
  })));
  const observedRecords = () => records.filter(record => !motionFixture || live?.status !== "Running" || record.authoredActivityId === draft.state.rootActivity?.nodeId || record.authoredActivityId === "write-one")
    .map(record => live && !motionFixture ? { ...record, status: live.status } : record);
  const incident = { incidentId: "incident-write-two", workflowExecutionId: "editor-execution", activityExecutionId: "activity-exec-write-two",
    executableNodeId: "exec-write-two", severity: "Error", status: "Active", failureType: "ActivityFailed", message: "Second activity failed in its exact execution.",
    createdAt: "2026-10-27T10:00:00Z", isBlocking: true, metadata: {} };
  // Opt-in deterministic history protocol for Timeline interaction controls only.
  const historyFixture = new URLSearchParams(window.location.search).has("timeline-entries");
  const historyEvents = records.map((record, index) => ({
    historyEventId: `fixture-history-${index + 1}`, workflowExecutionId: "editor-execution", sequence: index + 1, schemaVersion: 1,
    name: "ActivityCompleted", category: "ActivityLifecycle", authority: "CommittedTransition",
    activityExecutionId: record.activityExecutionId, executableNodeId: record.executableNodeId,
    occurredAt: record.scheduledAt, recordedAt: record.scheduledAt, metadata: {}
  }));
  const historyCoverage = { state: "captured", policyId: "browser-fixture", policyVersion: 1,
    supportedKinds: ["ActivityCompleted"], capturedFromStart: true, hasGaps: false,
    firstSequence: 1, lastSequence: historyEvents.length, settledSequence: historyEvents.length, purgedThroughSequence: 0 };
  const runView = { testRunId: "editor-test", definitionId: draft.definitionId, definitionVersionId: "draft-1", artifactId: "editor-artifact", workflowExecutionId: "editor-execution", status: "Dispatched", ...(runExpiresAt ? { expiresAt: runExpiresAt } : {}) };
  return {
    baseUrl: "browser-activity-duplicate-editor",
    http: {
      getJson: async (url: string) => {
        if (hostPersistenceMode && url === "/runtime/workflows/persistence-mode") return { persistenceMode: hostPersistenceMode };
        if (live?.disconnected && url.startsWith("/runtime/")) { (window as Window & { droppedFixtureReads?: number }).droppedFixtureReads = ((window as Window & { droppedFixtureReads?: number }).droppedFixtureReads ?? 0) + 1; throw new Error("Fixture connection dropped"); }
        if (url === "/capabilities") {
          return {
            capabilities: [
              ...(runCanvas ? [
                { id: "elsa.api.publishing", contractVersion: "1", links: [
                  { rel: "workflow-draft-test-run-options", href: "publishing/draft-options" },
                  { rel: "workflow-draft-test-runs", href: "publishing/draft-runs" },
                  { rel: "workflow-test-run-status", href: "publishing/test-runs/{testRunId}", templated: true },
                  { rel: "workflow-test-run-waits", href: "publishing/test-runs/{testRunId}/waits", templated: true }
                ] },
                { id: "elsa.api.runtime", contractVersion: "1", links: [
                  ...(hostPersistenceMode ? [{ rel: "runtime-persistence-mode", href: "runtime/workflows/persistence-mode" }] : []),
                  { rel: "workflow-instance", href: "runtime/workflows/instances/{workflowExecutionId}", templated: true },
                  ...(historyFixture ? [
                    { rel: "workflow-history-page", href: "runtime/workflows/instances/{workflowExecutionId}/fixture-history", templated: true },
                    { rel: "workflow-history-event", href: "runtime/workflows/instances/{workflowExecutionId}/fixture-history/{historyEventId}", templated: true }
                  ] : []),
                  { rel: "workflow-executable", href: "runtime/workflows/executables/{artifactId}", templated: true },
                  { rel: "activity-execution", href: "runtime/workflows/instances/{workflowExecutionId}/activities/{activityExecutionId}", templated: true },
                  { rel: "activity-executions", href: "runtime/workflows/instances/{workflowExecutionId}/activity-executions", templated: true }
                ] }
              ] : []),
              {
                id: "elsa.api.workflow-design",
                contractVersion: "1",
                links: [{ rel: "workflow-definitions", href: "design/workflows/definitions" },
                  ...(persistFixture ? [{ rel: "workflow-drafts", href: "design/workflows/drafts/{draftId}", templated: true }] : []),
                  ...(staleValidationsFixture ? [{ rel: "workflow-draft-validations", href: "design/workflows/drafts/{draftId}/validations", templated: true }] : [])]
              },
              {
                id: "elsa.api.activity-design",
                contractVersion: "1",
                links: [{ rel: "activity-catalog", href: "design/activities/catalog" },
                  ...(collectionSlotsFixture === "switch-upgrade" ? [{ rel: "recommended-activity-definitions", href: "design/activities/definitions/picker" }] : [])]
              },
              {
                id: "elsa.api.expressions",
                contractVersion: "1",
                links: [{ rel: "expression-descriptors", href: "expressions/descriptors" }]
              }
            ]
          };
        }
        if (staleValidationsFixture && url === "/design/workflows/drafts/draft-1/validations") {
          const present = hasEtl(); validationReads.push(present);
          return { errors: present ? [{ code: missingPipeline.type, message: missingPipeline.message, nodeId: "write-one", member: "inputs/Pipeline" }] : [] };
        }
        if (url === "/design/workflows/definitions/definition-1") {
          return {
            definition: {
              id: "definition-1",
              name: new URLSearchParams(window.location.search).has("toolbar-long-name") ? "Order processing and customer notification across all regional fulfillment centers" : "Order confirmation",
              description: "Notifies the buyer.",
              createdAt: "2026-10-14T00:00:00Z",
              lastModifiedAt: "2026-10-14T00:00:00Z",
              deletedAt: null,
              draftId: "draft-1",
              latestVersionId: "version-1",
              latestVersion: "1.0.0",
              versionCount: 1
            },
            draft,
            versions: []
          };
        }
        if (collectionSlotsFixture === "switch-upgrade" && url.startsWith("/design/activities/definitions/picker?")) {
          return {
            items: catalog.filter(item => item.activityVersionId !== "activity-switch-4.1").map(item => ({
              definitionId: `recommended-${item.activityVersionId}`, activityTypeKey: item.activityTypeKey,
              tenantId: null, category: item.category, displayName: item.displayName, description: null,
              versionId: item.activityVersionId, version: "1.0.0", isAvailable: true, unavailableReason: null
            })),
            nextOffset: null
          };
        }
        if (url === "/design/activities/catalog") {
          return { activities: catalog };
        }
        if (url === "/expressions/descriptors") {
          return {
            items: [
              { type: "Literal", displayName: "Literal", editingMode: "literal" },
              { type: "JavaScript", displayName: "JavaScript", editingMode: "text" }
            ]
          };
        }
        if (historyFixture && url.startsWith("/runtime/workflows/instances/editor-execution/fixture-history/")) {
          const id = decodeURIComponent(url.split("/fixture-history/")[1]);
          const event = historyEvents.find(item => item.historyEventId === id);
          if (!event) throw new Error("Unknown fixture history event");
          return { coverage: historyCoverage, event, readAt: "2026-10-27T10:00:01Z" };
        }
        if (historyFixture && url.startsWith("/runtime/workflows/instances/editor-execution/fixture-history?")) {
          const query = new URL(url, "http://fixture").searchParams;
          const items = historyEvents.filter(event => !query.get("activityExecutionId") || event.activityExecutionId === query.get("activityExecutionId"));
          return { coverage: historyCoverage, items, upperSequence: historyEvents.length, scannedThroughSequence: historyEvents.length,
            scannedCount: historyEvents.length, nextContinuationToken: null, catchUpToken: null, scopeComplete: true, readAt: "2026-10-27T10:00:01Z" };
        }
        if (runCanvas && url === "/runtime/workflows/instances/editor-execution") return {
          instance: { workflowExecutionId: "editor-execution", artifactId: "editor-artifact", definitionId: "definition-1", definitionVersionId: "draft-1",
            createdAt: "2026-10-27T10:00:00Z", status: live?.status ?? "Completed", activityCount: 3 },
          activities: new URLSearchParams(window.location.search).has("timeline-entries") ? observedRecords() : [],
          incidents: runCanvas === "incident" ? [incident] : [], persistenceMode: "Balanced", inspectionGranularity: "boundary-level"
        };
        if (runCanvas && url === "/runtime/workflows/executables/editor-artifact") return {
          artifactId: "editor-artifact", artifactHash: executableIdentityFieldsFixture ? `sha256:${"abcdef0123456789".repeat(4)}` : "fixture-artifact-hash", createdAt: "2026-10-27T10:00:00Z",
          rootActivityType: draft.state.rootActivity!.activityVersionId, rootActivityVersion: "1.0.0",
          nodeCount: runtimeNodes.length, resumeTargetCount: 0, references: [], rootActivity: compiled(draft.state.rootActivity!),
          ...(executableIdentityFieldsFixture ? {
            chosenReference: { sourceReferenceId: "fixture-reference", selection: "requested", layout: draft.layout },
            references: [{
              sourceReferenceId: "fixture-reference",
              artifactId: "editor-artifact",
              sourceKind: "definition",
              definitionId: "definition-reference-0123456789abcdef0123456789abcdef",
              definitionVersionId: "definition-version-reference-0123456789abcdef0123456789abcdef",
              artifactVersion: "1.0.0",
              createdAt: "2026-10-27T10:00:00Z",
              scope: "Published"
            }]
          } : live ? { chosenReference: { sourceReferenceId: "fixture-reference", selection: "requested", ...((adaptivePorts || runLayoutFixture) ? { layout: draft.layout } : {}), activityPresentation: draft.activityPresentation?.map(item => ({ ...item, executableNodeId: `exec-${item.nodeId}` })) } } : {})
        };
        if (runCanvas && url.startsWith("/runtime/workflows/instances/editor-execution/activity-executions?")) {
          if (new URLSearchParams(window.location.search).has("evidence-latency")) await new Promise(resolve => setTimeout(resolve, 400));
          const query = new URL(url, "http://fixture").searchParams;
          const node = query.get("executableNodeId"), parent = query.get("parentActivityExecutionId"), ancestor = query.get("ancestorActivityExecutionId");
          const filtered = observedRecords().filter(record => (!node || record.executableNodeId === node) && (!parent || record.parentActivityExecutionId === parent)
            && (!ancestor || record.parentActivityExecutionId === ancestor));
          const anchor = query.get("anchorActivityExecutionId");
          const items = filtered.map((execution, index) => ({ execution, position: index + 1,
            ...(execution.iterationId ? { iterationPosition: index + 1 } : {}),
            ...(motionFixture ? { attempt: null } : {}), previousActivityExecutionId: filtered[index - 1]?.activityExecutionId ?? null, nextActivityExecutionId: filtered[index + 1]?.activityExecutionId ?? null }));
          return { totalCount: items.length, previousCursor: null, nextCursor: null,
            items: query.get("limit") === "1" ? [anchor ? items.find(item => item.execution.activityExecutionId === anchor) : items.at(-1)].filter(Boolean) : items };
        }
        if (runCanvas && url.startsWith("/runtime/workflows/instances/editor-execution/activities/")) {
          const id = decodeURIComponent(url.split("/activities/")[1]);
          const execution = observedRecords().find(record => record.activityExecutionId === id);
          if (!execution) throw new Error("Unknown activity execution");
          return { ...execution, executionSequence: execution.position,
            provenance: execution.provenance ?? { parentActivityExecutionId: execution.parentActivityExecutionId, metadata: {} },
            bookmarks: [], incidents: runCanvas === "incident" && execution.authoredActivityId === "write-two" ? [incident] : [], outcomeNames: execution.status !== "Completed" ? [] : ["Done"], valueSnapshots: [{ name: "Text", inputKey: "text", subject: "ActivityInput",
              captureMode: "DiagnosticSnapshot", snapshot: { kind: "string", preview: `Current: ${execution.position}` },
              capturedAt: execution.scheduledAt, captureReason: "Captured by fixture policy", isSensitive: false, metadata: {} },
              ...(live?.status === "Completed" ? [{ name: "Receipt", outputKey: "receipt", subject: "ActivityOutput", captureMode: "DiagnosticSnapshot",
                snapshot: { kind: "string", preview: `Completion receipt: ${execution.position}` }, capturedAt: execution.scheduledAt,
                captureReason: "Captured on completion", isSensitive: false, metadata: {} }] : [])] };
        }
        if (runCanvas && url === "/publishing/test-runs/editor-test") return runView;
        if (runCanvas && url === "/publishing/test-runs/editor-test/waits") return { waits: [] };
        throw new Error(`Unexpected editor fixture request: ${url}`);
      },
      postJson: async (url: string) => {
        if (runCanvas && url === "/publishing/draft-options") return { options: [] };
        return {};
      },
      putJson: async (_url: string, body: unknown) => {
        if (persistFixture) {
          if (staleValidationsFixture === "slow-save") await new Promise(resolve => setTimeout(resolve, 2200));
          draft = { ...draft, ...body as object };
          if (staleValidationsFixture) draft.validationErrors = hasEtl() ? [missingPipeline] : [];
          sessionStorage.setItem(adaptiveStorageKey, JSON.stringify(draft));
        }
        return draft;
      },
      requestJson: async (url: string) => runCanvas && url === "/publishing/draft-runs" ? runView : {},
      deleteJson: async () => undefined
    }
  } as unknown as StudioEndpointContext;
}
