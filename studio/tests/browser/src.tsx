import { ActivityIconsFixture } from "./activityIconsFixture";
import { ActivityInputEvidenceFixture } from "./activityInputEvidenceFixture";
import React, { Suspense, lazy, useCallback, useEffect, useMemo, useRef, useState } from "react";
import { createRoot } from "react-dom/client";
import { createPortal } from "react-dom";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { ActivityPropertiesPanel } from "../../../extensions/Workflows/studio/Elsa.Studio.Workflows/Client/src/activity-properties/ActivityPropertiesPanel";
import { ActivityDefinitionsPage } from "../../../extensions/Workflows/studio/Elsa.Studio.Workflows/Client/src/activity-definitions/ActivityDefinitionsPage";
import { ActivityUpgradeWorkbenchPage } from "../../../extensions/Workflows/studio/Elsa.Studio.Workflows/Client/src/activity-upgrades/ActivityUpgradeWorkbenchPage";
import { Elsa3ReusableImportPage } from "../../../extensions/Elsa3/studio/Elsa.Studio.Elsa3Import/Client/src/Elsa3ReusableImportPage";
import {
  activityGraphImplementationEditorContribution,
  activityGraphSchema2ImplementationEditorContribution
} from "../../../extensions/Workflows/studio/Elsa.Studio.Workflows/Client/src/activity-definitions/graph/activityGraphContribution";
import { ActivityDefinitionCreateDialog } from "../../../extensions/Workflows/studio/Elsa.Studio.Workflows/Client/src/activity-definitions/ActivityDefinitionCreateDialog";
import { ActivityDefinitionDraftCodeView } from "../../../extensions/Workflows/studio/Elsa.Studio.Workflows/Client/src/activity-definitions/ActivityDefinitionDraftCodeView";
import { ActivityDefinitionDiagnosticsPanel } from "../../../extensions/Workflows/studio/Elsa.Studio.Workflows/Client/src/activity-definitions/ActivityDefinitionDiagnosticsPanel";
import { ActivityDefinitionTestRunDialog } from "../../../extensions/Workflows/studio/Elsa.Studio.Workflows/Client/src/activity-definitions/ActivityDefinitionTestRunDialog";
import { ActivityDefinitionAuthoringTabsHostContext } from "../../../extensions/Workflows/studio/Elsa.Studio.Workflows/Client/src/activity-definitions/activityDefinitionAuthoringTabsHost";
import { WorkflowLazyBoundary } from "../../../extensions/Workflows/studio/Elsa.Studio.Workflows/Client/src/shared/WorkflowLazyBoundary";
import { WorkflowRuntimePanel } from "../../../extensions/Workflows/studio/Elsa.Studio.Workflows/Client/src/editor/editorPanels";
import { WorkflowCanvasToolsHostContext, WorkflowEditorToolbar, WorkflowEditorToolbarFrame } from "../../../extensions/Workflows/studio/Elsa.Studio.Workflows/Client/src/editor/WorkflowEditorToolbar";
import { StudioBreadcrumbs } from "@elsa-workflows/studio-ui";
import { builtInPropertyEditors } from "../../src/essentials/Elsa.Studio.Hosting/Client/src/app/propertyEditors";
import { Download, ListTree, Package, PackageOpen, Play, Sparkles, Upload } from "lucide-react";
import { PanelTabList } from "../../../extensions/Workflows/studio/Elsa.Studio.Workflows/Client/src/shared/PanelTabList";
import { WorkflowDefinitions } from "../../../extensions/Workflows/studio/Elsa.Studio.Workflows/Client/src/definitions/WorkflowDefinitions";
import { useWorkflowDefinitionBrowseSession } from "../../../extensions/Workflows/studio/Elsa.Studio.Workflows/Client/src/definitions/workflowDefinitionBrowseSession";
import { setDialogs } from "../../../extensions/Workflows/studio/Elsa.Studio.Workflows/Client/src/shared/dialogs";
import { setNotifications } from "../../../extensions/Workflows/studio/Elsa.Studio.Workflows/Client/src/shared/notifications";
import { dialogs } from "../../src/essentials/Elsa.Studio.Hosting/Client/src/app/dialogs";
import { DialogHost } from "../../src/essentials/Elsa.Studio.Hosting/Client/src/app/ui/dialog/DialogHost";
import { createLocalNotificationStorage } from "../../src/essentials/Elsa.Studio.Hosting/Client/src/app/notificationStorage";
import { ToastHost } from "../../src/essentials/Elsa.Studio.Hosting/Client/src/app/ui/feedback/ToastHost";
import { NotificationCenter } from "../../src/essentials/Elsa.Studio.Hosting/Client/src/app/ui/feedback/NotificationCenter";
import { useRunDetailLayout } from "../../../extensions/Workflows/studio/Elsa.Studio.Workflows/Client/src/runs/useRunDetailLayout";
import {
  createEndpointContext,
  createNotificationController,
  type StudioActivityDescriptor,
  type StudioAiContributionApi,
  type StudioEndpointContext,
  type StudioExpressionDescriptor,
  type StudioExpressionEditorContribution,
  type StudioExpressionToolingClient
} from "@elsa-workflows/studio-sdk";
import type {
  ActivityCatalogItem,
  ActivityExecutionStateSummary,
  ActivityNode,
  WorkflowDraft,
  WorkflowTestRunView
} from "../../../extensions/Workflows/studio/Elsa.Studio.Workflows/Client/src/workflow-model/workflowTypes";
import { listActivities, listRecommendedActivityDefinitions, useFullActivityDefinitionVersion } from "../../../extensions/Workflows/studio/Elsa.Studio.Workflows/Client/src/activity-definitions/activityDesignApi";
import { runExecutable } from "../../../extensions/Workflows/studio/Elsa.Studio.Workflows/Client/src/runs/runtimeApi";
import { flowchartStructureKind } from "../../../extensions/Workflows/studio/Elsa.Studio.Workflows/Client/src/workflow-model/flowchartStartNode";
import { canonicalizeStateForWire, expandStateFromWire } from "../../../extensions/Workflows/studio/Elsa.Studio.Workflows/Client/src/workflow-model/activityInputWire";
import { getDraft, updateDraft } from "../../../extensions/Workflows/studio/Elsa.Studio.Workflows/Client/src/workflow-model/workflowDesignApi";
import { createActivityNode, getActivityDisplay, sequenceStructureKind, type ChildSlot } from "../../../extensions/Workflows/studio/Elsa.Studio.Workflows/Client/src/workflow-model/workflowAdapter";
import { decorateReusableCatalog, projectRecommendedPalette } from "../../../extensions/Workflows/studio/Elsa.Studio.Workflows/Client/src/editor/useWorkflowEditorData";
import { ActivityPalettePanel } from "../../../extensions/Workflows/studio/Elsa.Studio.Workflows/Client/src/canvas/ActivityPalettePanel";
import { InspectorPanel } from "../../../extensions/Workflows/studio/Elsa.Studio.Workflows/Client/src/activity-properties/InspectorPanel";
import { ActivityVersionChangeDialog } from "../../../extensions/Workflows/studio/Elsa.Studio.Workflows/Client/src/editor/version-change/ActivityVersionChangeDialog";
import { PublicationReviewDialog } from "../../../extensions/Workflows/studio/Elsa.Studio.Workflows/Client/src/publishing/PublicationReviewDialog";
import { createPublicationReview, type PublicationReviewState, type PublicationVersionSelection } from "../../../extensions/Workflows/studio/Elsa.Studio.Workflows/Client/src/publishing/publicationReview";
import type { PublicationIntent } from "../../../extensions/Workflows/studio/Elsa.Studio.Workflows/Client/src/publishing/publishingApi";
import { JavaScriptExpandedEditor, JavaScriptInlineEditor } from "../../../extensions/ExpressionEditors.JavaScript/studio/Elsa.Studio.ExpressionEditors.JavaScript/Client/src/module";
import { LiquidExpandedEditor, LiquidInlineEditor } from "../../../extensions/ExpressionEditors.Liquid/studio/Elsa.Studio.ExpressionEditors.Liquid/Client/src/module";
import { ConnectionPickerEditor } from "../../../extensions/Connections/studio/Elsa.Studio.Connections/Client/src/ConnectionPickerEditor";
import { SecretPickerEditor } from "../../../extensions/Secrets/studio/Elsa.Studio.Secrets/Client/src/SecretPickerEditor";
import {
  applyActivityVersionChange,
  findActivityOccurrence,
  validateActivityVersionChangePrecondition
} from "../../../extensions/Workflows/studio/Elsa.Studio.Workflows/Client/src/editor/version-change/activityVersionChangeModel";
import { WorkflowActivityExecutionDetails } from "../../../extensions/Workflows/studio/Elsa.Studio.Workflows/Client/src/runs/WorkflowInstances";
import type {
  ActivityDefinitionDraftView,
  ActivityDefinitionVersionView
} from "../../../extensions/Workflows/studio/Elsa.Studio.Workflows/Client/src/activity-definitions/activityDefinitionTypes";
import { getTheme, themeTokenNames } from "../../src/essentials/Elsa.Studio.Hosting/Client/src/app/themes/presets";
import { applyMaterialVariables } from "../../src/essentials/Elsa.Studio.Hosting/Client/src/app/components/ThemeProvider";
import "../../src/essentials/Elsa.Studio.Hosting/Client/src/app/ui/tokens.css";
import "../../src/essentials/Elsa.Studio.Hosting/Client/src/app/ui/forms/Field.css";
import "../../src/essentials/Elsa.Studio.Hosting/Client/src/app/ui/disclosure/disclosure.css";
import "../../../extensions/Workflows/studio/Elsa.Studio.Workflows/Client/src/styles.css";
import "../../../extensions/Secrets/studio/Elsa.Studio.Secrets/Client/src/styles.css";
import "../../../extensions/Connections/studio/Elsa.Studio.Connections/Client/src/styles.css";
import "./fixture.css";

const searchParams = new URLSearchParams(window.location.search);
const ActivityGraphImplementationEditor = lazy(() => import("../../../extensions/Workflows/studio/Elsa.Studio.Workflows/Client/src/activity-definitions/graph/ActivityGraphImplementationEditor").then(module => ({ default: module.ActivityGraphImplementationEditor })));
const ActivityGraphPublicInterfaceEditor = lazy(() => import("../../../extensions/Workflows/studio/Elsa.Studio.Workflows/Client/src/activity-definitions/graph/ActivityGraphImplementationEditor").then(module => ({ default: module.ActivityGraphPublicInterfaceEditor })));
const scrollingFixture = searchParams.get("mode") === "scroll";
const dictionaryFixture = searchParams.get("mode") === "dictionary";
const scalarInputsFixture = searchParams.get("mode") === "scalar-inputs";
const secretReferenceFixture = searchParams.get("mode") === "secret-reference";
const connectionReferenceFixture = searchParams.get("mode") === "connection-reference";
const referenceFixture = secretReferenceFixture || connectionReferenceFixture;
const lazyBoundaryFixture = searchParams.get("mode") === "lazy-boundary";
const inputEvidenceFixture = searchParams.get("mode") === "input-evidence";
const runDetailFixture = searchParams.get("mode") === "run-detail" || inputEvidenceFixture;
const moveDefinitionsFixture = searchParams.get("mode") === "move-definitions";
const folderRestructureFixture = searchParams.get("mode") === "folder-restructure";
const moveDefinitionsFailureFixture = moveDefinitionsFixture && searchParams.get("move") === "failure";
const moveDefinitionsFolderSourceFixture = moveDefinitionsFixture && searchParams.get("source") === "folder";
const elsa3ReusableImportFixture = window.location.pathname.startsWith("/workflows/activity-definitions/import-elsa3");
const activityUpgradeFixture = window.location.pathname.startsWith("/workflows/activity-definitions/upgrades");
const activityDefinitionsFixture = searchParams.get("mode") === "activity-definitions" ||
  (window.location.pathname.startsWith("/workflows/activity-definitions") && !elsa3ReusableImportFixture && !activityUpgradeFixture);
const reusableBoundaryFixture = searchParams.get("mode") === "reusable-boundary";
const versionChangeFixture = searchParams.get("mode") === "version-change";
const activityInspectorTabsFixture = searchParams.get("mode") === "activity-inspector-tabs";
const validationLabelsFixture = searchParams.get("mode") === "validation-labels"
  || searchParams.get("mode") === "validation-labels-before";
const publicationReviewFixture = searchParams.get("mode") === "publication-review";
const workflowPublishChoiceFixture = searchParams.get("mode") === "workflow-publish-choice";
const activityGraphAuthoringFixture = searchParams.get("mode") === "activity-definition-graph-authoring";
const activityIconsFixture = searchParams.get("mode") === "activity-icons";
const activityDuplicateFixture = searchParams.get("mode") === "activity-duplicate";
const activityDuplicateEditorFixture = searchParams.get("mode") === "activity-duplicate-editor";
const navPlacementFixture = searchParams.get("mode") === "nav-placement";
const navBeforeFixture = searchParams.get("mode") === "nav-before";
const homeDashboardFixture = searchParams.get("mode") === "home-dashboard";
const homeFixture = searchParams.get("mode") === "home" || searchParams.get("mode") === "home-before";
const settingsBeforeFixture = searchParams.get("mode") === "settings-before";
const settingsFixture = searchParams.get("mode") === "settings";
const userMenuFixture = searchParams.get("mode") === "user-menu";
const expressionCodeIntelligenceFixture = searchParams.get("mode") === "expression-code-intelligence";
const expressionToolingUnavailable = searchParams.get("tooling") === "unavailable";
const expressionFieldCount = Math.max(1, Math.min(50, Number(searchParams.get("fields") ?? 1)));
const referenceJavaScriptExpression = `formatTotal(total)${" + total".repeat(248)}`;
const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });

function DirectWorkflowDefinitions({ context, ai }: { context: StudioEndpointContext; ai: StudioAiContributionApi }) {
  const session = useWorkflowDefinitionBrowseSession(context);
  return <WorkflowDefinitions context={context} ai={ai} onOpen={() => undefined} session={session} />;
}
const endpointContext = createEndpointContext(window.location.origin);

const DeferredWorkflowPanel = lazy(() => new Promise<{ default: React.ComponentType }>(resolve => {
  window.setTimeout(() => resolve({ default: () => <section aria-label="Deferred workflow designer">Workflow designer ready</section> }), 3_000);
}));

function WorkflowToolbarFixture() {
  const [status, setStatus] = useState("");
  const [autosave, setAutosave] = useState(true);
  const [runStatus, setRunStatus] = useState("");
  const [selectedAction, setSelectedAction] = useState("");
  const selectAction = (label: string) => () => setSelectedAction(label);
  return (
    <main className="wf-editor browser-toolbar-workbench">
      <WorkflowEditorToolbar
        name={searchParams.get("name") ?? "Policy Renewal"}
        status={status}
        saving={status.startsWith("Autosaving")}
        busy={false}
        autosaveEnabled={autosave}
        onAutosaveChange={setAutosave}
        canUndo
        canRedo={false}
        canAutoLayout
        onUndo={selectAction("Undo")}
        onRedo={selectAction("Redo")}
        onAutoLayout={selectAction("Auto-layout")}
        onBack={selectAction("Definitions")}
        onSave={selectAction("Save")}
        onPublish={mode => selectAction(mode === "publish" ? "Publish" : "Review & publish")()}
        onRun={selectAction("Test Run")}
        canRun
        runTitle="Run a transient test of the current design"
        moreActions={[
          { label: "Weaver", actions: [
            { label: "Review risks", icon: <Sparkles size={15} />, disabled: true, title: "Weaver is unavailable", onSelect: selectAction("Review risks") },
            { label: "Propose update", icon: <Sparkles size={15} />, onSelect: selectAction("Propose update") }
          ] },
          { label: "Import & export", actions: [
            { label: "Export JSON", icon: <Download size={15} />, onSelect: selectAction("Export JSON") },
            { label: "Export artifact", icon: <PackageOpen size={15} />, disabled: true, title: "Publish this workflow first", onSelect: selectAction("Export artifact") },
            { label: "Import BPMN", icon: <Upload size={15} />, onSelect: selectAction("Import BPMN") },
            { label: "Export BPMN", icon: <Download size={15} />, onSelect: selectAction("Export BPMN") }
          ] }
        ]}
      />
      {runStatus ? <WorkflowRuntimePanel testRun={toolbarTestRun(runStatus)} onOpenRun={selectAction("Open run")} /> : null}
      <section className="browser-toolbar-controls" aria-label="Toolbar test controls">
        <label>Save status<select aria-label="Save status" value={status} onChange={event => setStatus(event.target.value)}>
          {["", "Autosaving...", "Autosaved", "Saving before review...", "Workflow organization updated", "Published to an unusually long publication channel"].map(value => <option key={value} value={value}>{value || "Empty"}</option>)}
        </select></label>
        <label>Test Run status<select aria-label="Test Run status" value={runStatus} onChange={event => setRunStatus(event.target.value)}>
          {["", "accepted", "rejected", "incidents", "runtime-issue", "stale"].map(value => <option key={value} value={value}>{value || "None"}</option>)}
        </select></label>
        <p>Selected action: {selectedAction || "None"}</p>
      </section>
    </main>
  );
}

function toolbarTestRun(state: string): WorkflowTestRunView {
  return {
    testRunId: "toolbar-test-run", definitionId: "toolbar-definition", definitionVersionId: "draft:1",
    status: state === "rejected" ? "Rejected" : "DispatchAccepted",
    commandDispatchStatus: state === "runtime-issue" ? "AcceptedButFaulted" : "Accepted",
    incidentCount: state === "incidents" ? 2 : 0
  };
}

function ActivityDefinitionRoutesFixture() {
  setDialogs(dialogs);
  const [notifications] = useState(() => {
    const controller = createNotificationController();
    setNotifications(controller.api);
    return controller;
  });
  const [path, setPath] = useState(() => `${window.location.pathname}${window.location.search}`);
  useEffect(() => {
    const sync = () => setPath(`${window.location.pathname}${window.location.search}`);
    window.addEventListener("popstate", sync);
    return () => window.removeEventListener("popstate", sync);
  }, []);
  const navigate = (nextPath: string) => {
    window.history.pushState({}, "", nextPath);
    window.dispatchEvent(new PopStateEvent("popstate"));
  };
  const route = path.startsWith("/workflows/activity-definitions/upgrades")
    ? <ActivityUpgradeWorkbenchPage context={endpointContext} navigateToStudioPath={navigate} />
    : <QueryClientProvider client={queryClient}><ActivityDefinitionsPage context={endpointContext} activityEditors={() => [activityGraphImplementationEditorContribution]} runtime={{ identity: { tenantId: "browser-tenant", subject: "browser-author" }, activityDefinitions: { localRecovery: { enabled: true, ttlMinutes: 30 } } }} navigateToStudioPath={navigate} /></QueryClientProvider>;
  return <>
    {route}
    <ToastHost controller={notifications} navigate={navigate} />
    <DialogHost />
  </>;
}

function ActivityDefinitionGraphAuthoringFixture() {
  const [draft, setDraft] = useState<ActivityDefinitionDraftView>(browserGraphAuthoringDraft());
  const [activeView, setActiveView] = useState<"designer" | "public-interface" | "code">("designer");
  const [authoringTabsHost, setAuthoringTabsHost] = useState<HTMLDivElement | null>(null);
  const [authoringViewHost, setAuthoringViewHost] = useState<HTMLDivElement | null>(null);
  const [canvasToolsHost, setCanvasToolsHost] = useState<HTMLElement | null>(null);
  const [createOpen, setCreateOpen] = useState(false);
  const [testRunOpen, setTestRunOpen] = useState(false);
  const [createdMessage, setCreatedMessage] = useState("");
  const updateImplementation = (value: { payload: unknown; layout: ActivityDefinitionDraftView["layout"] }) =>
    setDraft(current => ({
      ...current,
      provider: { ...current.provider, payload: value.payload },
      layout: value.layout,
      validation: null
    }));
  const implementationProps = {
    context: endpointContext,
    definitionId: draft.definitionId,
    draftId: draft.draftId,
    revision: draft.revision,
    providerKey: draft.provider.providerKey,
    providerSchemaVersion: draft.provider.schemaVersion,
    manifestFingerprint: draft.provider.manifestFingerprint,
    contract: draft.contract,
    propertyEditors: [],
    expressionEditors: expressionCodeEditors,
    graphAuthoringPanels: [],
    historyResetKey: `${draft.draftId}:${draft.provider.schemaVersion}`,
    value: { payload: draft.provider.payload, layout: draft.layout },
    readOnly: false,
    onChange: updateImplementation
  };
  const validation = {
    draftId: draft.draftId,
    revision: draft.revision,
    isValid: false,
    validatedAt: "2026-07-28T00:00:00Z",
    diagnostics: [
      browserGraphDiagnostic("activity.contract.outcome-required", "Error", "/contract/outcomes"),
      browserGraphDiagnostic("activity.graph.outcome-mapping-required", "Error", "/outcomeMappings"),
      browserGraphDiagnostic("activity.graph.node-incomplete", "Warning", "/rootActivity/structure"),
      browserGraphDiagnostic("activity.graph.provider-note", "Info", "/provider", "elsa.activity-graph")
    ]
  } satisfies NonNullable<ActivityDefinitionDraftView["validation"]>;
  const authoringTabsHostContext = useMemo(() => ({
    activeView,
    designerPanelId: "browser-graph-designer-panel",
    designerTabId: "browser-graph-designer-tab",
    setTablistHost: setAuthoringTabsHost,
    setCenterViewHost: setAuthoringViewHost
  }), [activeView]);
  const authoringTabs = authoringTabsHost ? createPortal(
    <nav className="ad-authoring-view-tabs" role="tablist" aria-label="Activity Definition authoring views">
      {([
        ["designer", "Designer", "browser-graph-designer-panel"],
        ["public-interface", "Public Interface", "browser-graph-public-interface-panel"],
        ["code", "Code", "browser-graph-code-panel"]
      ] as const).map(([id, label, panelId]) => (
        <button
          key={id}
          id={id === "designer" ? "browser-graph-designer-tab" : `browser-graph-${id}-tab`}
          type="button"
          role="tab"
          aria-controls={panelId}
          aria-selected={activeView === id}
          onClick={() => setActiveView(id)}
        >
          {label}
        </button>
      ))}
    </nav>,
    authoringTabsHost
  ) : null;
  const authoringViewPanels = authoringViewHost ? createPortal(<>
    <section
      id="browser-graph-public-interface-panel"
      role="tabpanel"
      aria-label="Public Interface"
      aria-labelledby="browser-graph-public-interface-tab"
      hidden={activeView !== "public-interface"}
    >
      <Suspense fallback={<p role="status">Loading public interface…</p>}><ActivityGraphPublicInterfaceEditor {...implementationProps} /></Suspense>
    </section>
    <section
      id="browser-graph-code-panel"
      role="tabpanel"
      aria-label="Code"
      aria-labelledby="browser-graph-code-tab"
      hidden={activeView !== "code"}
    >
      <ActivityDefinitionDraftCodeView
        draft={draft}
        readOnly={false}
        canUndo={false}
        canRedo={false}
        onApply={setDraft}
        onUndo={() => {}}
        onRedo={() => {}}
        onBufferStateChange={() => {}}
      />
    </section>
  </>, authoringViewHost) : null;

  return (
    <QueryClientProvider client={queryClient}>
      <main className={`ad-page ad-draft-editor is-graph-designer wf-editor${activeView !== "designer" ? " is-interface-workspace" : ""}`} aria-label="Activity Definition graph authoring fixture">
        <div className="ad-draft-editor-toolbar">
          <WorkflowEditorToolbarFrame
            className="ad-workbench-header"
            identity={<StudioBreadcrumbs
              items={[{ href: "/workflows/activity-definitions", label: "Activity Definitions" }]}
              current={<span className="wf-editor-title"><strong role="heading" aria-level={1}>Browser graph activity</strong><span className="wf-chip">Draft</span></span>}
            />}
            metadata={<span>Unsaved changes</span>}
            actions={<div className="ad-header-actions ad-authoring-toolbar-actions">
              <span ref={setCanvasToolsHost} className="wf-canvas-command-host" />
              <button type="button" onClick={() => setCreateOpen(true)}>New activity definition</button>
              <button type="button" onClick={() => setTestRunOpen(true)}>Test Run</button>
              <button type="button">Save now</button>
              <details className="ad-authoring-history"><summary>History</summary></details>
              <details className="ad-authoring-advanced"><summary>Advanced</summary></details>
              <button
                type="button"
                onClick={() => setDraft(current => ({
                  ...current,
                  provider: {
                    ...current.provider,
                    schemaVersion: current.provider.schemaVersion === "2" ? "1" : "2"
                  }
                }))}
              >
                {draft.provider.schemaVersion === "2" ? "Preview legacy schema" : "Return to schema 2"}
              </button>
            </div>}
          />
        </div>
        {createdMessage ? <p role="status">{createdMessage}</p> : null}
        <section className="ad-designer-view">
          <section className="ad-implementation-shell" aria-label="Provider implementation editor">
            <WorkflowCanvasToolsHostContext.Provider value={canvasToolsHost}>
              <ActivityDefinitionAuthoringTabsHostContext.Provider value={authoringTabsHostContext}>
                <Suspense fallback={<p role="status">Loading graph designer…</p>}><ActivityGraphImplementationEditor {...implementationProps} /></Suspense>
              </ActivityDefinitionAuthoringTabsHostContext.Provider>
            </WorkflowCanvasToolsHostContext.Provider>
          </section>
        </section>
        {authoringTabs}
        {authoringViewPanels}
        <ActivityDefinitionDiagnosticsPanel
          validation={validation}
          canReturn={false}
          onFocus={async diagnostic => ({
            kind: "focused",
            announcement: `Focused ${diagnostic.code}.`
          })}
          onReturn={() => {}}
        />
        {createOpen ? <ActivityDefinitionCreateDialog
          context={endpointContext}
          activityEditors={[activityGraphSchema2ImplementationEditorContribution]}
          onClose={() => setCreateOpen(false)}
          onCreated={created => {
            setCreateOpen(false);
            setCreatedMessage(`Created ${created.definition.displayName}.`);
          }}
        /> : null}
        {testRunOpen ? <ActivityDefinitionTestRunDialog
          context={endpointContext}
          draft={draft}
          definitionLabel="Browser graph activity"
          inputEditors={[]}
          prepareExactRevision={async onPhase => {
            onPhase("validating");
            return {
              revision: draft.revision,
              validation: { ...validation, isValid: true, diagnostics: [] }
            };
          }}
          onFocusDiagnostic={async () => ({ kind: "unsupported", announcement: "No diagnostic location." })}
          onClose={() => setTestRunOpen(false)}
          onOpenRun={() => {}}
        /> : null}
      </main>
    </QueryClientProvider>
  );
}

function browserGraphAuthoringDraft(): ActivityDefinitionDraftView {
  const withInputBinding = searchParams.get("bindings") === "true";
  const withEmptyInputBinding = searchParams.get("bindings") === "empty" || searchParams.get("bindings") === "empty-javascript";
  const isSequence = searchParams.get("graph") === "sequence";
  const hasInputBindingInput = withInputBinding || withEmptyInputBinding;
  return {
    draftId: "activity-graph-authoring-draft",
    definitionId: "activity-graph-authoring-definition",
    tenantId: "browser-tenant",
    revision: 3,
    sourceVersionId: null,
    status: "active",
    contract: {
      contractSchemaVersion: "1",
      inputs: hasInputBindingInput ? [{
        referenceKey: "customer-id",
        name: "CustomerId",
        displayName: "Customer ID",
        type: { alias: "String", collectionKind: "Single" }
      }, {
        referenceKey: "order-id",
        name: "OrderId",
        displayName: "Order ID",
        type: { alias: "String", collectionKind: "Single" }
      }] : [],
      outputs: [],
      outcomes: [
        { referenceKey: "accepted", name: "Accepted", isEmitted: true },
        { referenceKey: "declined", name: "Declined", isEmitted: true }
      ]
    },
    provider: {
      providerKey: "elsa.activity-graph",
      schemaVersion: "2",
      manifestFingerprint: "sha256:browser-graph-authoring",
      payload: {
        rootActivity: {
          nodeId: "root",
          activityVersionId: isSequence ? "sequence-v1" : "flowchart-v1",
          inputs: [],
          outputs: [],
          structure: {
            kind: isSequence ? sequenceStructureKind : flowchartStructureKind,
            schemaVersion: "1",
            payload: {
              activities: hasInputBindingInput ? [{
                nodeId: "write-line-1",
                activityVersionId: "write-line-v1",
                inputs: [],
                outputs: [],
                ...(withInputBinding ? { message: {
                  typeName: "System.String",
                  expression: {
                    type: "JavaScript",
                    value: {
                      language: "JavaScript",
                      source: "args.customer",
                      resultType: { alias: "String", collectionKind: "Single" },
                      parameters: { customer: { kind: "WorkflowRequest", memberKey: "customer-id", path: null } },
                      options: {},
                      capabilityProfile: "binding-readonly-v1"
                    }
                  }
                } } : {}),
                structure: null
              }] : [],
              connections: []
            }
          }
        },
        variables: [],
        outputMappings: [],
        outcomeMappings: []
      }
    },
    layout: [],
    validation: null,
    createdAt: "2026-07-28T00:00:00Z",
    updatedAt: "2026-07-28T00:00:00Z",
    presentationLabel: "Browser graph"
  };
}

function browserGraphDiagnostic(
  code: string,
  severity: "Error" | "Warning" | "Info",
  jsonPointer: string,
  providerKey?: string
) {
  return {
    code,
    severity,
    message: `${code} browser diagnostic`,
    subject: {
      kind: "ActivityDefinitionDraft",
      id: "activity-graph-authoring-draft",
      revision: 3
    },
    location: { jsonPointer, providerKey },
    metadata: {}
  };
}

const expressionDescriptors: StudioExpressionDescriptor[] = [
  { type: "Input", displayName: "Input", editingMode: "reference" },
  { type: "JavaScript", displayName: "JavaScript", editingMode: "text" },
  { type: "Liquid", displayName: "Liquid", editingMode: "text" },
  { type: "Literal", displayName: "Literal", editingMode: "literal" },
  { type: "Object", displayName: "Object", editingMode: "structured" },
  { type: "Secret", displayName: "Secret", editingMode: "reference" },
  { type: "Variable", displayName: "Variable", editingMode: "reference" }
];

const expressionCodeEditors: StudioExpressionEditorContribution[] = [
  {
    id: "browser.javascript-expression-editor",
    supports: context => context.syntax === "JavaScript",
    surfaces: { inline: JavaScriptInlineEditor, expanded: JavaScriptExpandedEditor }
  },
  {
    id: "browser.liquid-expression-editor",
    supports: context => context.syntax === "Liquid",
    surfaces: { inline: LiquidInlineEditor, expanded: LiquidExpandedEditor }
  }
];

const expressionToolingReadiness = {
  authoringContextRequests: 0,
  catalogRequests: 0,
  completionRequests: 0,
  validationRequests: 0
};
(window as Window & { expressionToolingReadiness?: typeof expressionToolingReadiness })
  .expressionToolingReadiness = expressionToolingReadiness;

const expressionToolingFixture: StudioExpressionToolingClient = {
  async describe() {
    return { state: "supported-empty", contractVersion: 1, expressionType: "", data: [] };
  },
  async getCatalog(document, authoringContext) {
    expressionToolingReadiness.catalogRequests++;
    return {
      state: "ready",
      contractVersion: 1,
      expressionType: document.expressionType,
      contextVersion: authoringContext.version,
      data: { symbols: authoringContext.rootSymbols ?? [] }
    };
  },
  async getValueShape(document) {
    return { state: "unavailable", contractVersion: 1, expressionType: document.expressionType };
  },
  async getAuthoringContext(document) {
    expressionToolingReadiness.authoringContextRequests++;
    if (expressionToolingUnavailable) {
      return {
        state: "unavailable",
        contractVersion: 1,
        expressionType: document.expressionType
      };
    }
    const rootSymbols = [
      { id: "input:total", name: "total", kind: "value" as const, documentation: "The workflow total." },
      { id: "function:formatTotal", name: "formatTotal", kind: "function" as const, documentation: "Formats the workflow total.", signatures: [{ label: "formatTotal(value)", parameters: [] }] }
    ];
    return {
      state: "ready",
      contractVersion: 1,
      expressionType: document.expressionType,
      contextVersion: `browser-context-${document.sourceVersion}`,
      data: {
        version: `browser-context-${document.sourceVersion}`,
        capabilities: {
          highlighting: true,
          completion: true,
          hover: true,
          signatures: true,
          formatting: false,
          localDiagnostics: true,
          semanticValidation: true
        },
        rootSymbols,
        workflowInputs: rootSymbols.slice(0, 1),
        visibleVariables: [],
        visibleActivityOutputs: []
      }
    };
  },
  async getCompletions(document, authoringContext) {
    expressionToolingReadiness.completionRequests++;
    return {
      // Exercise the catalog fallback as well as the direct completion request. The production
      // benchmark can therefore prove both metadata paths are warm before it records samples.
      state: "unavailable",
      contractVersion: 1,
      expressionType: document.expressionType,
      contextVersion: authoringContext.version
    };
  },
  async getHover(document, authoringContext) {
    return {
      state: "ready",
      contractVersion: 1,
      expressionType: document.expressionType,
      contextVersion: authoringContext.version,
      data: { contents: "Formats the workflow total." }
    };
  },
  async validate(document, authoringContext) {
    expressionToolingReadiness.validationRequests++;
    return {
      state: "supported-empty",
      contractVersion: 1,
      expressionType: document.expressionType,
      contextVersion: authoringContext.version,
      data: {
        documentId: document.id,
        sourceVersion: document.sourceVersion,
        contextVersion: authoringContext.version,
        diagnostics: [{
          severity: "warning",
          code: "BROWSER001",
          message: "Reference browser diagnostic.",
          range: { start: { line: 1, column: 1 }, end: { line: 1, column: 2 } },
          documentId: document.id,
          sourceVersion: document.sourceVersion,
          contextVersion: authoringContext.version
        }]
      }
    };
  },
  invalidateAuthorization() {},
  dispose() {}
};

const descriptor: StudioActivityDescriptor = {
  typeName: "Elsa.Activities.Http.Activities.HttpEndpoint",
  displayName: "HTTP Endpoint",
  inputs: [{
    name: "Path",
    typeName: "System.String",
    displayName: "Path",
    description: "The route handled by this endpoint.",
    order: 0,
    category: "General",
    isBrowsable: true,
    uiHint: "singleline",
    isWrapped: true,
    defaultSyntax: "Literal"
  }],
  outputs: [],
  ports: []
};

const dictionaryDescriptor: StudioActivityDescriptor = {
  typeName: "Elsa.Activities.Http.Activities.HttpRequest",
  displayName: "HTTP Request",
  inputs: [{
    name: "Headers",
    typeName: "System.Collections.Generic.IDictionary`2[System.String,System.String]",
    displayName: "Headers",
    description: "Headers sent with the request.",
    order: 0,
    category: "General",
    isBrowsable: true,
    isWrapped: true,
    defaultSyntax: "Literal",
    uiSpecifications: {
      dictionary: {
        keyLabel: "Header name",
        valueLabel: "Header value",
        keyPlaceholder: "Content-Type",
        valuePlaceholder: "application/json",
        keyComparison: "ordinalIgnoreCase"
      }
    }
  }],
  outputs: [],
  ports: []
};

const scalarInputDescriptor: StudioActivityDescriptor = {
  typeName: "Contoso.RegisterRenewal",
  displayName: "Register renewal",
  inputs: [
    { name: "PolicyReference", displayName: "Policy reference", typeName: "System.String" },
    { name: "ProposedPremium", displayName: "Proposed premium", typeName: "System.Decimal" },
    { name: "RenewalCount", displayName: "Renewal count", typeName: "System.Int32" },
    { name: "Rate", displayName: "Rate", typeName: "System.Double" },
    { name: "Duration", displayName: "Duration", typeName: "System.TimeSpan" },
    { name: "Priority", displayName: "Priority", typeName: "System.String", uiSpecifications: { options: [{ label: "Normal", value: "normal" }, { label: "High", value: "high" }] } },
    { name: "Identifier", displayName: "Identifier", typeName: "System.Guid" },
    { name: "Notes", displayName: "Notes", typeName: "System.String", uiHint: "multiline" },
    { name: "References", displayName: "References", typeName: "System.String", collectionKind: "List", uiHint: "singleline" }
  ].map(input => ({ ...input, isWrapped: true, defaultSyntax: "Literal", isBrowsable: true })),
  outputs: [],
  ports: []
};

const secretReferenceDescriptor: StudioActivityDescriptor = {
  ...scalarInputDescriptor,
  inputs: [
    ...scalarInputDescriptor.inputs,
    { name: "ApiToken", displayName: "API token", typeName: "System.String", uiHint: "singleline", isWrapped: true, defaultSyntax: "Literal", isBrowsable: true }
  ]
};

const connectionReferenceDescriptor: StudioActivityDescriptor = {
  ...scalarInputDescriptor,
  displayName: "Send HTTP Request",
  inputs: [{ name: "Connection", displayName: "Connection", typeName: "ConnectionReference", uiHint: "connection-picker",
    connectionType: "http", isWrapped: true, defaultSyntax: "Connection", isBrowsable: true }]
};

const connectionPickerContext = createEndpointContext(searchParams.get("backend") ?? window.location.origin);
const connectionPickerExpressionEditor: StudioExpressionEditorContribution = {
  id: "browser.connection-reference-editor",
  presentsField: true,
  order: 100,
  supports: context => context.syntax === "Connection" || context.descriptor.uiHint === "connection-picker",
  surfaces: { inline: props => <ConnectionPickerEditor {...props} endpointContext={connectionPickerContext} /> },
  createDefaultValue: () => null
};

const scalarInputValues: Record<string, unknown> = {
  PolicyReference: "abc", ProposedPremium: 100.5, RenewalCount: 1, Rate: 0.5,
  Duration: "00:00:30", Priority: "normal", Identifier: "", Notes: "", References: []
};

const secretPickerExpressionEditor: StudioExpressionEditorContribution = {
  id: "browser.secret-reference-editor",
  presentsField: true,
  order: 100,
  supports: context => context.syntax === "Secret",
  surfaces: {
    inline: props => <SecretPickerEditor {...props} endpointContext={endpointContext} />
  },
  createDefaultValue: () => null
};

function Fixture() {
  const [notifications] = useState(() => {
    if (!dictionaryFixture) return null;
    const controller = createNotificationController();
    setNotifications(controller.api);
    return controller;
  });
  const activeScalarDescriptor = connectionReferenceFixture ? connectionReferenceDescriptor
    : secretReferenceFixture ? secretReferenceDescriptor : scalarInputDescriptor;
  const [activity, setActivity] = useState<ActivityNode>({
    nodeId: "http-endpoint-1",
    activityVersionId: "http-endpoint-v1",
    ...(scalarInputsFixture || referenceFixture ? Object.fromEntries(activeScalarDescriptor.inputs.map(input => [
      input.name[0]!.toLowerCase() + input.name.slice(1),
      { typeName: input.typeName, expression: input.name === "Connection"
        ? { type: "Connection", value: null }
        : input.name === "ApiToken"
          ? { type: "Secret", value: null }
          : { type: "Literal", value: scalarInputValues[input.name] } }
    ])) : {}),
    inputs: scalarInputsFixture || referenceFixture ? [] : [{ referenceKey: "Path", value: { value: "/orders", expressionType: "Literal" } }],
    outputs: [],
    structure: null,
    ...(dictionaryFixture ? {
      headers: {
        typeName: "System.Collections.Generic.IDictionary`2[System.String,System.String]",
        expression: {
          type: "Literal",
          value: {
            Accept: "application/json",
            "X-Correlation-Id": "{{ correlationId }}",
            "Cache-Control": "no-cache",
            "User-Agent": "Elsa Studio",
            "X-Region": "eu-west",
            "X-Trace": "enabled"
          }
        }
      }
    } : {})
  });
  const [inspectorOpen, setInspectorOpen] = useState(true);

  const activeDescriptor = scalarInputsFixture
    ? scalarInputDescriptor
    : connectionReferenceFixture
      ? connectionReferenceDescriptor
      : secretReferenceFixture
        ? secretReferenceDescriptor
        : dictionaryFixture
          ? dictionaryDescriptor
          : descriptor;

  return (
    <main className="wf-editor browser-fixture">
      {notifications ? <ToastHost controller={notifications} navigate={() => {}} /> : null}
      <div className="browser-fixture-copy">
        <h1>Workflow designer</h1>
        <p>The inspector intentionally clips its own content to reproduce the original stacking defect.</p>
      </div>
      <aside className={`wf-inspector browser-inspector${scalarInputsFixture || referenceFixture ? " browser-inspector--scalar" : ""}${scrollingFixture ? " browser-inspector--scroll" : ""}`} aria-label="Activity inspector">
        <h2>{activeDescriptor.displayName}</h2>
        {scalarInputsFixture ? null : <div className="browser-inspector-spacer" aria-hidden="true" />}
        {secretReferenceFixture ? (
          <button type="button" onClick={() => setInspectorOpen(open => !open)}>
            {inspectorOpen ? "Close inspector" : "Open inspector"}
          </button>
        ) : null}
        {inspectorOpen ? (
          <ActivityPropertiesPanel
            activity={activity}
            descriptor={activeDescriptor}
            editors={scalarInputsFixture || referenceFixture ? builtInPropertyEditors : []}
            expressionEditors={connectionReferenceFixture ? [connectionPickerExpressionEditor]
              : secretReferenceFixture ? [secretPickerExpressionEditor] : []}
            expressionDescriptors={connectionReferenceFixture
              ? [{ type: "Connection", displayName: "Connection", editingMode: "reference" }, ...expressionDescriptors]
              : expressionDescriptors}
            expressionDescriptorStatus="ready"
            descriptorStatus="ready"
            visibleVariables={[]}
            scopeStatus="ready"
            onChange={nextActivity => {
              if (!secretReferenceFixture) {
                setActivity(nextActivity);
                return;
              }
              const wireState = JSON.parse(JSON.stringify(canonicalizeStateForWire({ rootActivity: nextActivity })));
              setActivity(expandStateFromWire(wireState).rootActivity!);
            }}
          />
        ) : null}
        {scrollingFixture ? <div className="browser-inspector-tail" aria-hidden="true" /> : null}
      </aside>
    </main>
  );
}

function ExpressionCodeIntelligenceFixture() {
  const [focusInputRequest, setFocusInputRequest] = useState(0);
  const source = searchParams.has("multiline") ? "const value = 1;\nreturn value;" : referenceJavaScriptExpression;
  const manyFields = expressionFieldCount > 1;
  const expressionDescriptor = useMemo<StudioActivityDescriptor>(() => manyFields ? {
    ...descriptor,
    inputs: Array.from({ length: expressionFieldCount }, (_, index) => ({
      ...descriptor.inputs[0]!,
      name: `Expression${index + 1}`,
      displayName: `Expression ${index + 1}`,
      order: index
    }))
  } : descriptor, [manyFields]);
  const [activity, setActivity] = useState<ActivityNode>(() => ({
    nodeId: "expression-code-browser-activity",
    activityVersionId: "expression-code-browser-v1",
    ...(manyFields
      ? {
          ...Object.fromEntries(Array.from({ length: expressionFieldCount }, (_, index) => [
            `expression${index + 1}`,
            {
              typeName: "System.String",
              expression: {
                type: index < 10 ? "JavaScript" : "Literal",
                value: index < 10 ? referenceJavaScriptExpression : `Ordinary value ${index + 1}`
              }
            }
          ])),
          inputs: []
        }
      : {
          path: { typeName: "System.String", expression: { type: "JavaScript", value: source } },
          inputs: []
        }),
    outputs: [],
    structure: null
  }));
  // Draft state is recreated for every authored change in the real editor. The benchmark must retain
  // that identity churn rather than accidentally measuring a frozen workflow-state object.
  const expressionWorkflowState = {
    inputs: [{ name: "total", typeName: "System.Decimal" }],
    rootActivity: activity
  };

  return (
    <main className="wf-editor browser-fixture">
      <h1>Expression code intelligence</h1>
      {searchParams.has("validation-focus") ? <button type="button" onClick={() => setFocusInputRequest(request => request + 1)}>Go to Path input</button> : null}
      <aside className="wf-inspector browser-inspector" aria-label="Activity inspector">
        <h2>Expression activity</h2>
        <ActivityPropertiesPanel
          activity={activity}
          descriptor={expressionDescriptor}
          draftId="browser-expression-draft"
          expressionTooling={expressionToolingFixture}
          workflowState={expressionWorkflowState}
          editors={[]}
          expressionEditors={expressionCodeEditors}
          expressionDescriptors={expressionDescriptors}
          expressionDescriptorStatus="ready"
          descriptorStatus="ready"
          visibleVariables={[]}
          scopeStatus="ready"
          focusInputKey={focusInputRequest ? "Path" : undefined}
          focusInputRequest={focusInputRequest || undefined}
          onChange={setActivity}
        />
      </aside>
    </main>
  );
}

const activityInspectorTabDescriptor: StudioActivityDescriptor = {
  typeName: "Contoso.Browser.LongRunningActivity",
  displayName: "Long running browser activity",
  inputs: Array.from({ length: 18 }, (_, index) => ({
    name: `Input${index + 1}`,
    displayName: `Long input ${index + 1}`,
    typeName: "System.String",
    description: "A representative configurable input that makes the Inputs panel independently scrollable.",
    order: index,
    category: "Inputs",
    isBrowsable: true,
    isWrapped: true,
    defaultSyntax: "Literal"
  })),
  outputs: [
    { name: "Status", displayName: "Status", typeName: "System.Int32", isBrowsable: true },
    { name: "Response", displayName: "Response", typeName: "System.String", isBrowsable: true }
  ],
  ports: []
};

const activityInspectorTabNode: ActivityNode = {
  nodeId: "browser-long-running-activity",
  activityVersionId: "browser-long-running-v1",
  inputs: activityInspectorTabDescriptor.inputs.map(input => ({
    referenceKey: input.name,
    value: { value: `Browser value for ${input.displayName}`, expressionType: "Literal" }
  })),
  outputs: [],
  structure: {
    kind: "elsa.sequence.structure",
    schemaVersion: "1.0.0",
    payload: {
      variables: [{
        referenceKey: "browserVariable",
        name: "Browser variable",
        type: { typeName: "System.String", isCollection: false }
      }]
    }
  }
};

const activityInspectorTabSlots: ChildSlot[] = [{
  id: "browser-long-running.structure:body",
  label: "Body",
  property: "body",
  cardinality: "single",
  mode: "sequence",
  activities: []
}];

function ActivityInspectorTabsFixture() {
  const [activeOuterPanel, setActiveOuterPanel] = useState<"inspector" | "runtime" | "artifacts">("inspector");
  const [activeTabId, setActiveTabId] = useState<React.ComponentProps<typeof InspectorPanel>["activeTabId"]>("inputs");
  const [activity, setActivity] = useState(activityInspectorTabNode);
  const [presentation, setPresentation] = useState({
    nodeId: activityInspectorTabNode.nodeId,
    displayName: "",
    description: ""
  });

  return (
    <main className="wf-editor browser-fixture">
      <h1>Activity inspector tabs</h1>
      <aside
        className="wf-inspector browser-inspector"
        aria-label="Activity inspector"
        style={{ width: "264px", height: "510px", padding: 0 }}
      >
        <div className="wf-panel-title">
          <PanelTabList
            label="Inspector panel tabs"
            tabs={[
              { id: "inspector", title: "Inspector", order: 0, icon: <ListTree size={15} />, render: () => null },
              { id: "runtime", title: "Runtime", order: 5, icon: <Play size={15} />, render: () => null },
              { id: "artifacts", title: "Artifacts", order: 10, icon: <Package size={15} />, render: () => null }
            ]}
            activeTabId={activeOuterPanel}
            onSelect={tabId => setActiveOuterPanel(tabId as "inspector" | "runtime" | "artifacts")}
          />
        </div>
        {activeOuterPanel === "inspector" ? (
          <InspectorPanel
            context={endpointContext}
            selectedNode={activity}
            selectedNodeLabel="Long running browser activity"
            selectedActivityType={activityInspectorTabDescriptor.typeName}
            selectedPresentation={presentation}
            selectedDescriptor={activityInspectorTabDescriptor}
            selectedNodeAvailability={{
              state: "RemovedFromCatalog",
              layer: "Catalog",
              referenceKind: "ActivityType",
              reason: "This fixture activity is intentionally unavailable."
            }}
            selectedReusableDefinitionId="browser-definition"
            selectedSlots={activityInspectorTabSlots}
            inspectingScopeOwner
            catalog={[]}
            selectedSupportsScopedVariables
            propertyEditors={[]}
            expressionEditors={[]}
            expressionDescriptors={expressionDescriptors}
            expressionDescriptorStatus="ready"
            descriptorStatus="ready"
            onRetryExpressionDescriptors={() => undefined}
            scopedVariableAnalysis={{ visibleVariables: [], shadowingWarnings: [], status: "ready" }}
            activeTabId={activeTabId}
            onActiveTabChange={setActiveTabId}
            onSelectedActivityChange={setActivity}
            onSelectedPresentationChange={value => setPresentation(current => ({ ...current, ...value }))}
            onEnterSlot={() => undefined}
            onReplaceSlotActivity={() => undefined}
          />
        ) : (
          <section aria-label={`${activeOuterPanel} panel`} style={{ padding: "12px" }}>
            {activeOuterPanel === "runtime" ? "Runtime inspector panel" : "Artifacts inspector panel"}
          </section>
        )}
      </aside>
    </main>
  );
}

function LazyBoundaryFixture() {
  return (
    <main className="browser-fixture">
      <h1>Workflow management</h1>
      <WorkflowLazyBoundary label="workflow designer">
        <DeferredWorkflowPanel />
      </WorkflowLazyBoundary>
    </main>
  );
}

function MoveDefinitionsFixture() {
  const [moved, setMoved] = useState(false);
  // The host owns notifications at runtime; the fixture stands in for it with a localStorage-backed
  // controller so results survive a page reload the way they do in the real shell.
  const [notifications] = useState(() => {
    const controller = createNotificationController({ storage: createLocalNotificationStorage() });
    controller.setScope("fixture");
    setNotifications(controller.api);
    return controller;
  });
  const navigateFixture = useCallback((path: string) => window.history.pushState({}, "", path), []);
  const movedRef = useRef(false);
  const destinationRef = useRef<string | null | undefined>(undefined);
  const movedDefinitionIdRef = useRef<string | undefined>(undefined);
  const folder = useMemo(() => ({ id: "folder-operations", parentId: null, name: "Operations", normalizedName: "operations", createdAt: "", lastModifiedAt: "" }), []);
  const definition = (id: string, name: string, folderId: string | null = null) => ({
    id, name, description: "Browser workflow", createdAt: "2026-07-19T00:00:00Z", lastModifiedAt: movedRef.current ? "2026-07-19T00:01:00Z" : "2026-07-19T00:00:00Z",
    latestVersion: "1.0.0", versionCount: 1, draftId: null, deletedAt: null, folderId
  });
  const context = useMemo(() => ({
    baseUrl: "browser-move-definitions",
    http: {
      getJson: async (url: string) => {
        if (url === "/capabilities") return { capabilities: [{
          id: "elsa.api.workflow-design", contractVersion: "1", links: [
            { rel: "workflow-definitions-page", href: "browser/definition-pages" },
            { rel: "workflow-folders", href: "browser/folders" },
            { rel: "workflow-definition-folder-move", href: "browser/definition-placement" }
          ]
        }] };
        if (url.startsWith("/browser/folders/folder-operations")) return { folder, ancestors: [] };
        if (url.startsWith("/browser/folders")) return { items: [folder], nextContinuationToken: null };
        if (url.startsWith("/browser/definition-pages")) {
          (window as Window & { capabilityRequests?: string[] }).capabilityRequests = [
            ...((window as Window & { capabilityRequests?: string[] }).capabilityRequests ?? []),
            url
          ];
          const query = new URL(url, window.location.origin).searchParams;
          const folderId = query.get("folderId");
          const unfiled = query.get("unfiled") === "true";
          const next = query.get("continuationToken");
          const movedId = movedDefinitionIdRef.current ?? "definition-browser";
          const movedName = movedId === "folder-definition-2" ? "Moved folder workflow" : "Moved workflow";
          if (folderId && moveDefinitionsFolderSourceFixture) {
            if (movedRef.current) return {
              items: [
                definition("folder-definition-1", "Folder remaining workflow", folder.id),
                ...(destinationRef.current === folderId ? [definition(movedId, movedName, folder.id)] : [])
              ],
              nextContinuationToken: null
            };
            return next
              ? { items: [definition("folder-definition-2", "Folder page 2 workflow", folder.id)], nextContinuationToken: null }
              : { items: [definition("folder-definition-1", "Folder page 1 workflow", folder.id)], nextContinuationToken: "folder-page-2" };
          }
          if (folderId) return { items: destinationRef.current === folderId ? [definition(movedId, movedName, folderId)] : [], nextContinuationToken: null };
          if (unfiled) return { items: destinationRef.current === null ? [definition(movedId, movedName)] : [], nextContinuationToken: null };
          if (movedRef.current) return { items: [definition(movedId, movedName)], nextContinuationToken: null };
          return next ? { items: [definition("definition-2", "Second page workflow")], nextContinuationToken: null } : { items: [definition("definition-1", "First page workflow")], nextContinuationToken: "page-2" };
        }
        throw new Error(`Unexpected browser fixture request: ${url}`);
      },
      postJson: async (url: string, body: unknown) => {
        (window as Window & { moveRequests?: unknown[] }).moveRequests = [...((window as Window & { moveRequests?: unknown[] }).moveRequests ?? []), { url, body }];
        if (moveDefinitionsFailureFixture) throw new Error("Destination is currently unavailable.");
        const placement = body as { definitionIds: string[]; folderId: string | null };
        movedDefinitionIdRef.current = placement.definitionIds[0];
        destinationRef.current = placement.folderId;
        movedRef.current = true;
        setMoved(true);
        return {};
      }
    }
  }) as unknown as StudioEndpointContext, [folder]);
  const ai = useMemo(() => ({ promptActions: { list: () => [] }, dispatchPrompt: () => undefined }) as unknown as StudioAiContributionApi, []);

  return <main className="wf-editor browser-fixture" data-moved={moved}>
    <h1>Workflow definitions</h1>
    <NotificationCenter controller={notifications} navigate={navigateFixture} />
    <DirectWorkflowDefinitions context={context} ai={ai} />
    <ToastHost controller={notifications} navigate={navigateFixture} />
  </main>;
}

function FolderRestructureFixture() {
  const [notifications] = useState(() => {
    const controller = createNotificationController();
    setNotifications(controller.api);
    return controller;
  });
  const [, setRevision] = useState(0);
  const foldersRef = useRef([
    { id: "folder-platform", parentId: null as string | null, name: "Platform", normalizedName: "platform", createdAt: "", lastModifiedAt: "" },
    { id: "folder-operations", parentId: "folder-platform" as string | null, name: "Operations", normalizedName: "operations", createdAt: "", lastModifiedAt: "" },
    { id: "folder-descendant", parentId: "folder-operations" as string | null, name: "Private descendant", normalizedName: "private descendant", createdAt: "", lastModifiedAt: "" },
    { id: "folder-archive", parentId: null as string | null, name: "Archive", normalizedName: "archive", createdAt: "", lastModifiedAt: "" },
    { id: "folder-empty", parentId: "folder-archive" as string | null, name: "Empty folder", normalizedName: "empty folder", createdAt: "", lastModifiedAt: "" }
  ]);
  const capabilityAbsent = searchParams.get("capabilities") === "absent";
  const folderCapabilityAbsent = searchParams.get("capabilities") === "folders-absent";
  const continuationPaging = searchParams.get("paging") === "continuation";
  const rejectedOperation = searchParams.get("failure");
  const definition = useCallback((id: string, name: string, folderId: string | null = null, folderBreadcrumb?: { id: string; name: string }[]) => ({
    id, name, description: "Browser workflow", createdAt: "2026-07-19T00:00:00Z", lastModifiedAt: "2026-07-19T00:00:00Z",
    latestVersion: "1.0.0", versionCount: 1, draftId: null, deletedAt: null, folderId, ...(folderBreadcrumb ? { folderBreadcrumb } : {})
  }), []);
  const findFolder = useCallback((id: string) => foldersRef.current.find(folder => folder.id === id), []);
  const ancestorsOf = useCallback((folder: NonNullable<ReturnType<typeof findFolder>>) => {
    const result: typeof foldersRef.current = [];
    let parentId = folder.parentId;
    while (parentId) {
      const parent = findFolder(parentId);
      if (!parent) break;
      result.unshift(parent);
      parentId = parent.parentId;
    }
    return result;
  }, [findFolder]);

  setDialogs({
    confirm: async options => {
      (window as Window & { folderConfirmations?: unknown[] }).folderConfirmations = [
        ...((window as Window & { folderConfirmations?: unknown[] }).folderConfirmations ?? []),
        options
      ];
      return true;
    },
    prompt: async options => {
      (window as Window & { folderPrompts?: unknown[] }).folderPrompts = [
        ...((window as Window & { folderPrompts?: unknown[] }).folderPrompts ?? []),
        options
      ];
      return null;
    },
    alert: async () => undefined
  });

  const context = useMemo(() => ({
    baseUrl: "browser-folder-restructure",
    http: {
      getJson: async (url: string) => {
        if (url === "/capabilities") return { capabilities: [{
          id: "elsa.api.workflow-design", contractVersion: "1", links: [
            { rel: "workflow-definitions-page", href: "browser/restructure/definition-pages" },
            ...(folderCapabilityAbsent ? [] : [
              { rel: "workflow-folders", href: "browser/restructure/folders" }
            ]),
            ...(capabilityAbsent ? [] : [
              { rel: "workflow-folder-rename", href: "browser/restructure/folders/{folderId}/rename", templated: true },
              { rel: "workflow-folder-move", href: "browser/restructure/folders/{folderId}/move", templated: true },
              { rel: "workflow-folder-delete-empty", href: "browser/restructure/folders/{folderId}", templated: true }
            ])
          ]
        }] };
        if (url.startsWith("/browser/restructure/folders?")) {
          const query = new URL(url, window.location.origin).searchParams;
          const parentId = query.get("parentId");
          if (continuationPaging && !parentId) {
            return query.get("continuationToken") === "root-next"
              ? { items: foldersRef.current.filter(folder => folder.id === "folder-archive"), nextContinuationToken: null }
              : { items: foldersRef.current.filter(folder => folder.id === "folder-platform"), nextContinuationToken: "root-next" };
          }
          return { items: foldersRef.current.filter(folder => folder.parentId === parentId), nextContinuationToken: null };
        }
        if (url.startsWith("/browser/restructure/folders/")) {
          const id = decodeURIComponent(url.slice("/browser/restructure/folders/".length));
          const folder = findFolder(id);
          return folder ? { folder, ancestors: ancestorsOf(folder) } : null;
        }
        if (url.startsWith("/browser/restructure/definition-pages")) {
          (window as Window & { browseRequests?: string[] }).browseRequests = [
            ...((window as Window & { browseRequests?: string[] }).browseRequests ?? []),
            url
          ];
          const query = new URL(url, window.location.origin).searchParams;
          const folderId = query.get("folderId");
          const searchTerm = (query.get("searchTerm") ?? "").trim().toLowerCase();
          const items = folderId === "folder-operations"
            ? [definition("definition-operations", "Operations workflow", folderId)]
            : folderId === "folder-platform"
              ? [definition("definition-platform", "Platform workflow", folderId)]
              : folderId === "folder-archive"
                ? [definition("definition-archive", "Archive workflow", folderId)]
                : folderId === "folder-empty"
                  ? []
                  : [definition("definition-all", "All workflow", "folder-operations", [
                    { id: "folder-platform", name: "Platform" },
                    { id: "folder-operations", name: "Operations" }
                  ])];
          const filtered = searchTerm
            ? items.filter(item => item.name.toLowerCase().includes(searchTerm))
            : items;
          return { items: filtered, nextContinuationToken: null };
        }
        throw new Error(`Unexpected browser fixture request: ${url}`);
      },
      postJson: async (url: string, body: unknown) => {
        (window as Window & { folderMutationRequests?: unknown[] }).folderMutationRequests = [
          ...((window as Window & { folderMutationRequests?: unknown[] }).folderMutationRequests ?? []),
          { method: "POST", url, body }
        ];
        const rename = url.match(/^\/browser\/restructure\/folders\/([^/]+)\/rename$/);
        if (rename) {
          if (rejectedOperation === "rename") throw new Error("Rename rejected by the server.");
          const folder = findFolder(decodeURIComponent(rename[1]));
          if (folder) {
            folder.name = (body as { name: string }).name;
            folder.normalizedName = folder.name.toLocaleLowerCase();
          }
          setRevision(current => current + 1);
          return {};
        }
        const move = url.match(/^\/browser\/restructure\/folders\/([^/]+)\/move$/);
        if (move) {
          if (rejectedOperation === "move") throw new Error("Move rejected by the server.");
          const folder = findFolder(decodeURIComponent(move[1]));
          if (folder) folder.parentId = (body as { parentId: string | null }).parentId;
          setRevision(current => current + 1);
          return {};
        }
        throw new Error(`Unexpected browser fixture POST: ${url}`);
      },
      deleteJson: async (url: string) => {
        (window as Window & { folderMutationRequests?: unknown[] }).folderMutationRequests = [
          ...((window as Window & { folderMutationRequests?: unknown[] }).folderMutationRequests ?? []),
          { method: "DELETE", url }
        ];
        if (rejectedOperation === "delete") throw new Error("Folder is not empty.");
        const id = decodeURIComponent(url.slice("/browser/restructure/folders/".length));
        foldersRef.current = foldersRef.current.filter(folder => folder.id !== id);
        setRevision(current => current + 1);
        return {};
      }
    }
  }) as unknown as StudioEndpointContext, [ancestorsOf, capabilityAbsent, continuationPaging, definition, findFolder, folderCapabilityAbsent, rejectedOperation]);
  const ai = useMemo(() => ({ promptActions: { list: () => [] }, dispatchPrompt: () => undefined }) as unknown as StudioAiContributionApi, []);

  return <main className="wf-editor browser-fixture">
    <h1>Workflow folders</h1>
    <DirectWorkflowDefinitions context={context} ai={ai} />
    <ToastHost controller={notifications} navigate={() => {}} />
  </main>;
}

function RunDetailFixture() {
  const [selectedActivityId, setSelectedActivityId] = useState<string | null>(null);
  const layout = useRunDetailLayout({ selectedActivityId });

  return (
    <div className="browser-run-shell">
      <header className="browser-run-shell-header">Elsa Foundation Studio</header>
      <div className="content browser-run-content">
        <section className="wf-page wf-page--run-workbench">
          <div className="wf-page-header">
            <div><span className="wf-kicker">Workflow management</span><h2>Run</h2></div>
            <code>wfexec-browser</code>
          </div>
          <div className="wf-toolbar">
            <button type="button" onClick={() => {
              setSelectedActivityId("activity-1");
              layout.openInspector();
            }}>Select activity</button>
            <button type="button" onClick={() => {
              layout.closeInspector();
              setSelectedActivityId(null);
            }}>Close details</button>
          </div>
          <div
            ref={layout.containerRef}
            className={layout.workbenchClassName}
            style={layout.workbenchStyle}
            data-testid="run-workbench"
            data-layout-mode={layout.mode}
          >
            <div className="wf-run-history-view" hidden={!layout.timelineDocked}>Timeline</div>
            <div className="wf-run-diagram-view">
              <section className="wf-instance-canvas-shell" aria-label="Workflow run canvas">
                <header><h3>Canvas</h3></header>
                <div className="wf-instance-canvas">Activity graph</div>
              </section>
            </div>
            <div className="wf-side-resize-spacer" />
            <aside className="wf-instance-inspector" aria-label="Run details">
              <header>
                <h3>Activity details</h3>
                {layout.mode === "desktop" ? (
                  <button
                    type="button"
                    aria-label={layout.inspectorMaximized ? "Restore run details panel" : "Maximize run details panel"}
                    onClick={layout.toggleInspectorMaximized}
                  >
                    {layout.inspectorMaximized ? "Restore" : "Maximize"}
                  </button>
                ) : null}
              </header>
              {inputEvidenceFixture ? <div className="wf-instance-tab-content"><ActivityInputEvidenceFixture context={endpointContext} /></div> : <div className="wf-instance-section">Evaluated inputs</div>}
            </aside>
          </div>
        </section>
      </div>
      <footer className="browser-run-console">Console</footer>
    </div>
  );
}

function ReusableBoundaryFixture() {
  const [palette, setPalette] = useState<ActivityCatalogItem[]>([]);
  const [recommendations, setRecommendations] = useState<Awaited<ReturnType<typeof listRecommendedActivityDefinitions>>>([]);
  const [selected, setSelected] = useState<ActivityNode | null>(null);
  const [runActivity, setRunActivity] = useState<ActivityExecutionStateSummary | null>(null);
  const [persistenceStatus, setPersistenceStatus] = useState("");
  const [error, setError] = useState("");
  const selectedCatalogItem = palette.find(item => item.activityVersionId === selected?.activityVersionId) ?? null;
  const selectedRecommendation = recommendations.find(item => item.definitionId === selectedCatalogItem?.activityDefinitionId) ?? null;
  const selectedVersion = useFullActivityDefinitionVersion(
    endpointContext,
    selected?.activityVersionId ?? null,
    Boolean(selectedCatalogItem?.activityDefinitionId)
  );
  const groups = useMemo(() => palette.length > 0 ? [{
    category: palette[0].category,
    activities: palette
  }] : [], [palette]);

  useEffect(() => {
    Promise.all([listActivities(endpointContext), listRecommendedActivityDefinitions(endpointContext)]).then(
      ([catalog, nextRecommendations]) => {
        setRecommendations(nextRecommendations);
        const decoratedCatalog = decorateReusableCatalog(catalog.activities ?? [], nextRecommendations);
        setPalette(projectRecommendedPalette(decoratedCatalog, nextRecommendations));
      },
      () => setError("The reusable activity picker is unavailable.")
    );
  }, []);

  const place = async (activity: ActivityCatalogItem) => {
    setError("");
    setPersistenceStatus("Saving exact draft…");
    try {
      await updateDraft(endpointContext, {
        id: "workflow-draft-1",
        definitionId: "workflow-definition-1",
        state: { rootActivity: createActivityNode(activity, "invoice-boundary") },
        layout: [],
        validationErrors: []
      });
      const reloaded = await getDraft(endpointContext, "workflow-draft-1");
      setSelected(reloaded.state.rootActivity ?? null);
      setRunActivity(null);
      setPersistenceStatus("Draft saved and reloaded");
    } catch {
      setPersistenceStatus("");
      setError("The exact workflow draft could not be persisted.");
    }
  };

  const dispatch = async () => {
    setError("");
    try {
      const response = await runExecutable(endpointContext, "workflow-artifact-1", {}, "workflow-source-1");
      const workflowExecutionId = response.workflowExecutionId ?? response.runId ?? response.executionId;
      if (!workflowExecutionId) throw new Error("No workflow execution identity was returned.");
      setRunActivity({
        activityExecutionId: "boundary-execution-1",
        workflowExecutionId,
        executableNodeId: "invoice-boundary",
        authoredActivityId: "invoice-boundary",
        activityType: selectedCatalogItem?.activityTypeKey ?? "",
        activityTypeVersion: selectedCatalogItem?.version ?? "",
        status: "Completed",
        subStatus: null,
        scheduledAt: "2026-07-17T10:00:00Z",
        startedAt: "2026-07-17T10:00:01Z",
        completedAt: "2026-07-17T10:00:02Z",
        bookmarkIds: [],
        incidentIds: [],
        faultCount: 0,
        aggregateFaultCount: 0,
        metadata: {}
      });
    } catch {
      setError("The workflow run could not be started.");
    }
  };

  return (
    <main className="wf-page browser-reusable-journey">
      <header className="wf-page-header">
        <div><span className="wf-kicker">Workflow authoring</span><h1>Reusable activity journey</h1></div>
      </header>
      {error ? <p role="alert">{error}</p> : null}
      {persistenceStatus ? <p role="status">{persistenceStatus}</p> : null}
      <div className="browser-reusable-grid">
        <aside className="wf-palette" aria-label="Activity palette">
          <ActivityPalettePanel
            paletteSearch=""
            onSearchChange={() => undefined}
            groups={groups}
            expandedCategories={new Set(groups.map(group => group.category))}
            onToggleCategory={() => undefined}
            onActivityClick={place}
            onActivityDragStart={() => undefined}
            onActivityDragEnd={() => undefined}
            onActivityPointerDown={() => undefined}
          />
        </aside>
        <section className="wf-instance-canvas-shell" aria-label="Workflow canvas">
          <h2>Workflow canvas</h2>
          {selected ? (
            <button
              type="button"
              className="wf-node"
              data-icon="reusable"
              aria-label={`${getActivityDisplay(palette[0])} exact version ${selectedCatalogItem?.activityDefinitionVersion}`}
              title={`Exact version ${selectedCatalogItem?.activityDefinitionVersion}`}
            >
              <strong>{getActivityDisplay(palette[0])}</strong>
            </button>
          ) : <p>Select the recommended reusable activity.</p>}
          <button type="button" onClick={dispatch} disabled={!selected}>Dispatch workflow</button>
          {runActivity ? <p role="status">One Run · {runActivity.workflowExecutionId}</p> : null}
        </section>
        <aside className="wf-instance-inspector" aria-label={runActivity ? "Run details" : "Activity inspector"}>
          {runActivity ? (
            <WorkflowActivityExecutionDetails
              context={endpointContext}
              activity={runActivity}
              activityCatalog={palette}
            />
          ) : (
            <InspectorPanel
              context={endpointContext}
              selectedNode={selected}
              selectedNodeLabel={selected ? getActivityDisplay(palette[0]) : ""}
              selectedActivityType={selected ? palette[0].activityTypeKey : ""}
              selectedDescriptor={null}
              selectedNodeAvailability={null}
              selectedReusableDefinitionId={selectedCatalogItem?.activityDefinitionId}
              selectedReusableSemanticVersion={selectedCatalogItem?.activityDefinitionVersion}
              selectedReusableVersion={selectedVersion.data ?? null}
              selectedReusableVersionStatus={!selected ? "idle" : selectedVersion.isPending ? "loading" : selectedVersion.isError ? "failed" : "ready"}
              selectedRecommendedVersion={selectedRecommendation}
              selectedSlots={[]}
              catalog={palette}
              selectedSupportsScopedVariables={false}
              propertyEditors={[]}
              expressionEditors={[]}
              expressionDescriptors={[]}
              expressionDescriptorStatus="ready"
              descriptorStatus="ready"
              onRetryExpressionDescriptors={() => undefined}
              scopedVariableAnalysis={{ visibleVariables: [], shadowingWarnings: [], status: "unavailable" }}
              onSelectedActivityChange={setSelected}
              onEnterSlot={() => undefined}
              onReplaceSlotActivity={() => undefined}
            />
          )}
        </aside>
      </div>
    </main>
  );
}

function VersionChangeFixture() {
  const [draft, setDraft] = useState<WorkflowDraft>(() => versionChangeDraft());
  const [reviewing, setReviewing] = useState(false);
  const [message, setMessage] = useState("");
  const occurrence = findActivityOccurrence(draft.state.rootActivity, "invoice-one")!;
  const current = browserVersion("version-1", "1.0.0", ["Amount", "Legacy"], ["Done", "Rejected"]);
  const recommendation = {
    definitionId: "activity-def-browser",
    activityTypeKey: "Contoso.Invoice",
    category: "Browser tests",
    displayName: "Invoice",
    versionId: "version-2",
    version: "2.0.0",
    isAvailable: true
  };

  useEffect(() => {
    if (!reviewing || searchParams.get("stale") !== "true") return;
    setDraft(current => ({
      ...current,
      state: { ...current.state, strategyOptions: { locallyEditedAfterReview: true } }
    }));
  }, [reviewing]);

  return (
    <main className="wf-page browser-reusable-journey">
      <header className="wf-page-header">
        <div><span className="wf-kicker">Workflow authoring</span><h1>Exact version change</h1></div>
      </header>
      {message ? <p role="status">{message}</p> : null}
      <aside className="wf-inspector" aria-label="Activity inspector">
        <InspectorPanel
          context={endpointContext}
          selectedNode={occurrence}
          selectedNodeLabel="Invoice"
          selectedActivityType="Contoso.Invoice"
          selectedDescriptor={null}
          selectedNodeAvailability={null}
          selectedReusableDefinitionId="activity-def-browser"
          selectedReusableSemanticVersion="1.0.0"
          selectedReusableVersion={current}
          selectedReusableVersionStatus="ready"
          selectedRecommendedVersion={recommendation}
          selectedSlots={[]}
          catalog={[]}
          selectedSupportsScopedVariables={false}
          propertyEditors={[]}
          expressionEditors={[]}
          expressionDescriptors={[]}
          expressionDescriptorStatus="ready"
          descriptorStatus="ready"
          onRetryExpressionDescriptors={() => undefined}
          scopedVariableAnalysis={{ visibleVariables: [], shadowingWarnings: [], status: "unavailable" }}
          activeTabId="version"
          onActiveTabChange={() => undefined}
          onSelectedActivityChange={() => undefined}
          onChangeReusableVersion={() => {
            setMessage("");
            setReviewing(true);
          }}
          onEnterSlot={() => undefined}
          onReplaceSlotActivity={() => undefined}
        />
      </aside>
      <section aria-label="Workflow draft occurrences">
        {["invoice-one", "invoice-two", "other"].map(nodeId => {
          const node = findActivityOccurrence(draft.state.rootActivity, nodeId)!;
          return <p key={nodeId} data-testid={nodeId}>{nodeId}: {node.activityVersionId}</p>;
        })}
      </section>
      {reviewing ? (
        <ActivityVersionChangeDialog
          context={endpointContext}
          draft={draft}
          occurrence={occurrence}
          current={current}
          recommendation={recommendation}
          onCancel={() => setReviewing(false)}
          onApply={async request => {
            const stale = validateActivityVersionChangePrecondition(draft, request.precondition);
            if (stale) throw new Error(stale);
            const proposed = applyActivityVersionChange(
              draft,
              request.precondition.occurrenceId,
              request.precondition.fromVersionId,
              request.targetVersionId,
              request.scope
            );
            const saved = await updateDraft(endpointContext, proposed);
            setDraft(saved);
            setReviewing(false);
            setMessage("Authoritative exact version change applied");
          }}
        />
      ) : null}
    </main>
  );
}

function PublicationReviewFixture() {
  const [message, setMessage] = useState("");
  const [review, setReview] = useState<PublicationReviewState>(() => publicationReview());
  const outcome = searchParams.get("outcome") ?? "success";

  const refreshReview = async (
    _review: PublicationReviewState,
    intent: PublicationIntent,
    versionSelection: PublicationVersionSelection
  ) => {
    await new Promise(resolve => window.setTimeout(resolve, 60));
    setReview(current => ({
      ...current,
      intent,
      versionSelection,
      reviewPending: false,
      preflight: {
        ...current.preflight!,
        slotName: intent.slotName,
        resolvedAction: intent.action,
        policySource: "request",
        policyRevision: 12
      },
      versionPreflight: {
        isReady: true,
        assignmentMode: versionSelection.mode,
        requestedVersion: versionSelection.mode === "exact" ? versionSelection.requestedVersion.trim() : null,
        resolvedVersion: versionSelection.mode === "exact" ? versionSelection.requestedVersion.trim() : "2.0.0",
        latestVersion: "1.4.0",
        issues: []
      }
    }));
  };

  const publish = async (intent: PublicationIntent, versionSelection: PublicationVersionSelection = { mode: "automatic" }) => {
    if (outcome === "recovery") {
      setReview(current => ({
        ...current,
        phase: "partialFailure",
        intent,
        versionSelection,
        proposedVersion: versionSelection.mode === "exact" ? versionSelection.requestedVersion : "2.0.0",
        promotedVersionId: "version-2",
        failureMessage: "The activation request timed out. The promoted version was retained and can be retried without another promotion."
      }));
      return;
    }
    setReview(current => ({
      ...current,
      phase: "success",
      intent,
      versionSelection,
      proposedVersion: versionSelection.mode === "exact" ? versionSelection.requestedVersion : "2.0.0",
      promotedVersionId: "version-2",
      published: {
        publicationId: "publication-2",
        definitionId: "definition-browser",
        versionId: "version-2",
        artifactId: "executable-browser-2",
        slotName: intent.slotName,
        sourceReferenceId: "source-reference-browser-2",
        status: "active"
      }
    }));
  };

  return (
    <main className="wf-editor browser-publication-workbench">
      <header><span>Studio / Workflows</span><h1>Orders workflow</h1></header>
      <section aria-label="Workflow canvas"><p>Designer canvas</p></section>
      {message ? <p role="status">{message}</p> : null}
      <PublicationReviewDialog
        review={review}
        busy={false}
        onReview={refreshReview}
        onPublish={publish}
        onCancel={() => setMessage("Publication review closed")}
        onOpenPublishedExecutable={() => setMessage("Published executable opened")}
      />
    </main>
  );
}

function publicationReview(): PublicationReviewState {
  const draft: WorkflowDraft = {
    id: "draft-browser",
    definitionId: "definition-browser",
    sourceVersionId: "version-default",
    state: {
      rootActivity: {
        nodeId: "root",
        activityVersionId: "flowchart",
        inputs: [],
        outputs: [],
        structure: {
          kind: "Flowchart",
          schemaVersion: "1",
          payload: {
            activities: [
              { nodeId: "write", activityVersionId: "write-line", inputs: [], outputs: [] },
              { nodeId: "http", activityVersionId: "http-endpoint", inputs: [], outputs: [] }
            ]
          }
        }
      },
      inputs: [{ name: "orderId" }],
      outputs: [{ name: "result" }]
    },
    layout: [],
    validationErrors: []
  };
  const slots = [
    {
      slotId: "activation-slot:definition-browser:default",
      definitionId: "definition-browser",
      slotName: "default",
      activeActivationId: "publication-default",
      sourceKind: "publishing",
      sourceId: null,
      revision: 1,
      updatedAt: "2026-09-01T00:00:00Z",
      publication: {
        publicationId: "publication-default",
        definitionId: "definition-browser",
        versionId: "version-default",
        artifactId: "artifact-default",
        artifactVersion: "1.4.0",
        slotName: "default",
        sourceReferenceId: "reference-default",
        status: "active" as const
      }
    },
    {
      slotId: "activation-slot:definition-browser:blue",
      definitionId: "definition-browser",
      slotName: "blue",
      activeActivationId: "publication-blue",
      sourceKind: "publishing",
      sourceId: null,
      revision: 1,
      updatedAt: "2026-09-01T00:00:00Z",
      publication: {
        publicationId: "publication-blue",
        definitionId: "definition-browser",
        versionId: "version-blue",
        artifactId: "artifact-blue",
        artifactVersion: "1.3.0",
        slotName: "blue",
        sourceReferenceId: "reference-blue",
        status: "active" as const
      }
    }
  ];
  const review = createPublicationReview({
    draft,
    details: null,
    slotVersions: {},
    policy: { defaultAction: "replace", defaultSlotName: "default", source: "host" },
    slots,
    catalog: []
  });
  const triggerKey = "httpendpoint:sha256:4191f265b8b2d2152d4056ed3d616d32f7c2953e7ae41c4f8b184244b830e4f7";
  const conflictOutcome = searchParams.get("outcome") === "conflict";
  const conflict = conflictOutcome
    ? {
        key: triggerKey,
        cardinality: "exclusive" as const,
        publicationId: "publication-default",
        slotName: "default",
        ...(searchParams.get("descriptor") === "0" ? {} : { descriptor: "GET /orders/{id}" })
      }
    : null;
  return {
    ...review,
    // Spec 261 FR-515: `warnings=1` lists the replay-safe warnings a compensation scope with Write Line steps gets.
    validationWarnings: searchParams.get("warnings") === "1"
      ? [
        "\"Charge card\" is marked safe to repeat, so if the process stops before Elsa records its attempt, recovery may not know whether it ran. If this is demo-only logging, no action is needed. If it performs a real external operation, replace it with an External activity and make retries safe with an idempotency key.",
        "The compensation of \"Charge card\" is marked safe to repeat, so if the process stops before Elsa records its attempt, recovery may run the undo again. If this is demo-only logging, no action is needed. If it performs a real external operation, replace it with an External activity and make the undo safe to retry with an idempotency key."
      ]
      : review.validationWarnings,
    exactVersionSupported: searchParams.get("exact") !== "unsupported",
    versionPreflightSupported: searchParams.get("exact") !== "unsupported",
    proposedVersion: "2.0.0",
    preflight: {
      preflightToken: "browser-preflight",
      candidateHash: "browser-candidate",
      definitionId: "definition-browser",
      versionId: null,
      slotName: "default",
      resolvedAction: "replace",
      policySource: "host",
      policyRevision: 12,
      canActivate: !conflictOutcome,
      claims: [{ key: triggerKey, cardinality: "exclusive" }],
      triggers: [{ change: "added", key: triggerKey, cardinality: "exclusive" }],
      conflicts: conflict ? [conflict] : []
    },
    versionPreflight: {
      isReady: true,
      assignmentMode: "automatic",
      requestedVersion: null,
      resolvedVersion: "2.0.0",
      latestVersion: "1.4.0",
      issues: []
    }
  };
}

function versionChangeDraft(): WorkflowDraft {
  const activity = (nodeId: string, activityVersionId: string): ActivityNode => ({
    nodeId,
    activityVersionId,
    inputs: [
      { referenceKey: "Amount", value: { expressionType: "Literal", value: "42" } },
      { referenceKey: "Legacy", value: { expressionType: "Literal", value: "kept-unresolved" } }
    ],
    outputs: []
  });
  return {
    id: "workflow-draft-version-change",
    definitionId: "workflow-definition-version-change",
    sourceVersionId: "published-workflow-version",
    state: {
      rootActivity: {
        nodeId: "root",
        activityVersionId: "flowchart",
        inputs: [],
        outputs: [],
        structure: {
          kind: "Flowchart",
          schemaVersion: "1",
          payload: {
            activities: [
              activity("invoice-one", "version-1"),
              activity("invoice-two", "version-1"),
              activity("other", "other-version")
            ],
            connections: [
              { id: "done", source: { nodeId: "invoice-one", port: "Done" }, target: { nodeId: "other" } },
              { id: "rejected", source: { nodeId: "invoice-one", port: "Rejected" }, target: { nodeId: "invoice-two" } }
            ]
          }
        }
      }
    },
    layout: [],
    validationErrors: []
  };
}

function browserVersion(
  versionId: string,
  version: string,
  inputs: string[],
  outcomes: string[]
): ActivityDefinitionVersionView {
  return {
    definition: {
      definitionId: "activity-def-browser",
      activityTypeKey: "Contoso.Invoice",
      category: "Browser tests",
      displayName: "Invoice",
      contentAuthority: { kind: "Design", authorityKey: "elsa.activity-design" }
    },
    versionId,
    version,
    contract: {
      contractSchemaVersion: "1",
      inputs: inputs.map(referenceKey => ({
        referenceKey,
        name: referenceKey,
        type: { alias: "String", collectionKind: "None" },
        isRequired: false,
        isNullable: true,
        default: null,
        storageDriverKey: "Workflow",
        durability: "Durable"
      })),
      outputs: [],
      outcomes: outcomes.map(referenceKey => ({ referenceKey, name: referenceKey, isEmitted: true }))
    },
    provider: { providerKey: "ActivityGraph", schemaVersion: "1", manifestFingerprint: "browser" },
    lifecycle: "Active",
    publishedAt: "2026-07-19T00:00:00Z"
  };
}

// `?theme=dark` is the second visual variant the specs cover. The fixture has no ThemeProvider, so it
// writes the chosen theme palette onto <html> itself, the way the provider does at runtime.
// Activity-icon shots default to Classic light — Studio 4's default theme.
const darkVariant = searchParams.get("theme") === "dark";
const materialVariant = searchParams.get("theme") === "material";
const classicVariant = searchParams.get("theme") === "classic";
const fixtureTheme = classicVariant || activityIconsFixture || activityDuplicateFixture || activityDuplicateEditorFixture || activityInspectorTabsFixture || validationLabelsFixture ? "classic" : "meridian";
if (searchParams.get("mode") !== "activity-authoring" && !navPlacementFixture && !navBeforeFixture && !settingsBeforeFixture && !settingsFixture && !homeFixture && !homeDashboardFixture && searchParams.get("mode") !== "definition-versions" && !userMenuFixture) {
  document.documentElement.dataset.theme = fixtureTheme;
  document.documentElement.dataset.themeLayout = "classic";
  document.documentElement.dataset.themeMode = darkVariant ? "dark" : "light";
  if (darkVariant || classicVariant || searchParams.get("mode") === "compensation-scope" || scalarInputsFixture || searchParams.get("mode") === "connections" || searchParams.get("mode") === "decision-inputs" || searchParams.get("mode") === "decision-grid" || activityIconsFixture || activityDuplicateFixture || activityDuplicateEditorFixture || activityInspectorTabsFixture || validationLabelsFixture || publicationReviewFixture) {
    const palette = getTheme(fixtureTheme)![darkVariant ? "dark" : "light"];
    for (const token of themeTokenNames) {
      document.documentElement.style.setProperty(`--${token.replace(/([A-Z])/g, "-$1").toLowerCase()}`, palette[token]);
    }
  }
}
if (materialVariant) {
  document.documentElement.dataset.themeMaterial = "browser-fixture";
  applyMaterialVariables(document.documentElement, {
    cssVariables: {
      "--studio-material-send-bg": "rgb(31, 87, 123)",
      "--studio-material-send-text": "rgb(255, 255, 255)",
      "--studio-material-edge": "rgb(16, 48, 68)"
    }
  });
}
if (activityIconsFixture && searchParams.get("host-override") === "1") {
  document.documentElement.style.setProperty("--studio-wf-activity-terminal", "rgb(255, 17, 0)");
  document.documentElement.style.setProperty("--studio-wf-activity-composite", "rgb(124, 58, 237)");
  document.documentElement.style.setProperty("--studio-wf-activity-runtime", "rgb(234, 88, 12)");
  document.documentElement.style.setProperty("--studio-wf-activity-trigger", "rgb(219, 39, 119)");
}

const root = createRoot(document.getElementById("root")!);

async function renderRequestedFixture() {
  // Toast, bell and sheet styles live in the shared primitives sheet; load it only where they render.
  if (searchParams.get("mode") === "compensation-scope" || reusableBoundaryFixture || moveDefinitionsFixture || dictionaryFixture || folderRestructureFixture || versionChangeFixture || searchParams.get("mode") === "incident-diagnostics") await import("../../src/essentials/Elsa.Studio.Hosting/Client/src/app/ui/components.css");
  if (searchParams.get("mode") === "intrinsic-labels") {
    const { IntrinsicLabelsFixture } = await import("./intrinsicLabelsFixture");
    root.render(<IntrinsicLabelsFixture />);
    return;
  }
  if (searchParams.get("mode") === "http-progressive-disclosure") {
    const { HttpProgressiveDisclosureFixture } = await import("./httpProgressiveDisclosureFixture");
    root.render(<HttpProgressiveDisclosureFixture />);
    return;
  }
  if (searchParams.get("mode") === "decision-inputs") {
    await import("../../src/essentials/Elsa.Studio.Hosting/Client/src/app/ui/components.css");
    const { DecisionInputsFixture } = await import("./decisionInputsFixture");
    root.render(<DecisionInputsFixture />);
    return;
  }
  if (searchParams.get("mode") === "decision-grid") {
    await import("../../src/essentials/Elsa.Studio.Hosting/Client/src/app/ui/components.css");
    const { DecisionGridFixture } = await import("./decisionGridFixture");
    root.render(<DecisionGridFixture />);
    return;
  }
  if (searchParams.get("mode") === "connections") {
    const { ConnectionsFixture } = await import("./connectionsFixture");
    root.render(<ConnectionsFixture />);
    return;
  }
  if (searchParams.get("mode") === "workflow-authorization-unavailable") {
    const { WorkflowAuthorizationUnavailableFixture } = await import("./workflowAuthorizationUnavailableFixture");
    root.render(<WorkflowAuthorizationUnavailableFixture />);
    return;
  }
  if (workflowPublishChoiceFixture) {
    const { WorkflowPublishChoiceFixture } = await import("./workflowPublishChoiceFixture");
    root.render(<WorkflowPublishChoiceFixture />);
    return;
  }
  if (searchParams.get("mode") === "workflow-creation-readiness") {
    const { WorkflowCreationReadinessFixture } = await import("./workflowCreationReadinessFixture");
    root.render(<WorkflowCreationReadinessFixture />);
    return;
  }
  if (searchParams.get("mode") === "activity-authoring") {
    const { ActivityAuthoringFixture } = await import("./activityAuthoringFixture");
    root.render(<ActivityAuthoringFixture />);
    return;
  }
  if (searchParams.get("mode") === "studio-scroll-containment") {
    const { StudioScrollContainmentFixture } = await import("./studioScrollContainmentFixture");
    root.render(<StudioScrollContainmentFixture />);

    return;
  }
  if (searchParams.get("mode") === "compensation-scope") {
    const { CompensationScopeFixture } = await import("./compensationScopeFixture");
    const view = searchParams.get("view");
    const views = ["run", "waiting", "retry", "nested", "confirmed", "loop", "actions", "resolved", "abandoned", "readonly", "derived", "step", "incident"] as const;
    root.render(<CompensationScopeFixture view={views.find(candidate => candidate === view) ?? "author"} outcome={searchParams.get("outcome") ?? undefined} />);
    return;
  }
  if (searchParams.get("mode") === "incident-diagnostics") {
    const { IncidentDiagnosticsFixture } = await import("./incidentDiagnosticsFixture");
    root.render(<IncidentDiagnosticsFixture />);
    return;
  }
  if (searchParams.get("mode") === "definition-versions") {
    const { DefinitionVersionsFixture } = await import("./definitionVersionsFixture");
    root.render(<DefinitionVersionsFixture />);
    return;
  }
  if (searchParams.get("mode") === "workflow-definition-browse") {
    const { WorkflowDefinitionBrowseFixture } = await import("./workflowDefinitionBrowseFixture");
    root.render(<WorkflowDefinitionBrowseFixture />);
    return;
  }
  if (searchParams.get("mode") === "workflow-library") {
    const { WorkflowLibraryFixture } = await import("./workflowLibraryFixture");
    root.render(<WorkflowLibraryFixture />);
    return;
  }
  if (navBeforeFixture) {
    const { NavBeforeFixture } = await import("./navBeforeFixture");
    root.render(<NavBeforeFixture />);
    return;
  }
  if (settingsBeforeFixture) {
    const { SettingsBeforeFixture } = await import("./settingsBeforeFixture");
    root.render(<SettingsBeforeFixture />);
    return;
  }
  if (settingsFixture) {
    const { SettingsFixture } = await import("./settingsFixture");
    root.render(<SettingsFixture />);
    return;
  }
  if (userMenuFixture) {
    const { UserMenuFixture } = await import("./userMenuFixture");
    root.render(<UserMenuFixture />);
    return;
  }
  if (navPlacementFixture) {
    const { NavPlacementFixture } = await import("./navPlacementFixture");
    root.render(<NavPlacementFixture />);
    return;
  }
  if (homeFixture) {
    const { HomeFixture } = await import("./homeFixture");
    root.render(<HomeFixture />);
    return;
  }
  if (homeDashboardFixture) {
    const { HomeDashboardFixture } = await import("./homeDashboardFixture");
    root.render(<HomeDashboardFixture />);
    return;
  }
  if (activityDuplicateFixture) {
    const { ActivityDuplicateFixture } = await import("./activityDuplicateFixture");
    root.render(<ActivityDuplicateFixture />);
    return;
  }
  if (searchParams.get("mode") === "workflow-templates") {
    const { WorkflowTemplatesFixture } = await import("./workflowTemplatesFixture");
    root.render(<WorkflowTemplatesFixture />);
    return;
  }
  if (activityDuplicateEditorFixture) {
    const { ActivityDuplicateEditorFixture } = await import("./activityDuplicateEditorFixture");
    root.render(<ActivityDuplicateEditorFixture />);
    return;
  }
  if (validationLabelsFixture) {
    const { ValidationLabelsFixture } = await import("./validationLabelsFixture");
    root.render(<ValidationLabelsFixture />);
    return;
  }

  if (activityDefinitionsFixture || activityGraphAuthoringFixture || searchParams.get("app-styles") === "1") {
    await import("../../src/essentials/Elsa.Studio.Hosting/Client/src/app/styles.css");
    await import("../../src/essentials/Elsa.Studio.Hosting/Client/src/app/themes/workspaceStyles.css");
    await import("../../../extensions/Workflows/studio/Elsa.Studio.Workflows/Client/src/canvas/workspaceAppearance.css");
    await import("../../../extensions/Workflows/studio/Elsa.Studio.Workflows/Client/src/workspaceAppearance.css");
  }

  root.render(
    searchParams.get("mode") === "workflow-toolbar"
    ? <WorkflowToolbarFixture />
    : activityIconsFixture
    ? <ActivityIconsFixture />
    : publicationReviewFixture
    ? <PublicationReviewFixture />
    : activityGraphAuthoringFixture
    ? <ActivityDefinitionGraphAuthoringFixture />
    : versionChangeFixture
    ? <QueryClientProvider client={queryClient}><VersionChangeFixture /></QueryClientProvider>
    : elsa3ReusableImportFixture
      ? <Elsa3ReusableImportPage context={endpointContext} navigate={path => window.history.pushState({}, "", path)} />
    : activityUpgradeFixture || activityDefinitionsFixture
    ? <ActivityDefinitionRoutesFixture />
    : reusableBoundaryFixture
      ? <QueryClientProvider client={queryClient}><ReusableBoundaryFixture /></QueryClientProvider>
      : activityInspectorTabsFixture
        ? <ActivityInspectorTabsFixture />
        : expressionCodeIntelligenceFixture
          ? <ExpressionCodeIntelligenceFixture />
          : runDetailFixture
        ? <RunDetailFixture />
        : lazyBoundaryFixture
          ? <LazyBoundaryFixture />
          : folderRestructureFixture
            ? <FolderRestructureFixture />
            : moveDefinitionsFixture
              ? <MoveDefinitionsFixture />
              : <Fixture />
  );
}

void renderRequestedFixture();
