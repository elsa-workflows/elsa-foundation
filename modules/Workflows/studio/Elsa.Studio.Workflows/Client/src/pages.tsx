import { useCallback, useEffect, useRef, useState } from "react";
import { lazyComponent, preloadWhenIdle, useStudioRouteLocation, useStudioWorkspaceTab, useStudioWorkspaceTitle } from "@elsa-workflows/studio-sdk";
import type { StudioContributionAvailability, StudioActivityPropertyEditorContribution, StudioAssistantRegistry, StudioEndpointContext, StudioExpressionEditorContribution, StudioExpressionToolingClient, StudioWorkflowDesignerPanelContribution, StudioWorkflowRunInputEditorContribution, StudioTestStimulusEditorContribution, StudioIncidentRootCauseProviderContribution } from "@elsa-workflows/studio-sdk";
import type { WorkflowAssistantController } from "./assistant/workflowAssistant";
import { WorkflowLazyBoundary } from "./shared/WorkflowLazyBoundary";
import { updateWorkflowDefinitionIdInUrl } from "./definitions/workflowDefinitionUrl";
import type { ExpressionToolingCacheIdentity } from "./expressions/expressionToolingClient";
import type { ExecutableBrowseLocation } from "./executables/WorkflowExecutables";
import { upgradePlanPath } from "./activity-upgrades/upgradePaths";
import { readRunSelection } from "./runs/runSelectionUrl";

const WorkflowEditor = lazyComponent(() => import("./editor/WorkflowEditor").then(module => ({ default: module.WorkflowEditor })));
const WorkflowDefinitions = lazyComponent(() => import("./definitions/WorkflowDefinitions").then(module => ({ default: module.WorkflowDefinitions })));
const WorkflowExecutables = lazyComponent(() => import("./executables/WorkflowExecutables").then(module => ({ default: module.WorkflowExecutables })));
const WorkflowRuns = lazyComponent(() => import("./runs/WorkflowRuns").then(module => ({ default: module.WorkflowRuns })));
const WorkflowInstanceDetailsWorkbench = lazyComponent(() => import("./runs/WorkflowInstances").then(module => ({ default: module.WorkflowInstanceDetailsWorkbench })));

preloadWhenIdle(WorkflowDefinitions, WorkflowRuns, WorkflowExecutables, WorkflowInstanceDetailsWorkbench);

export function WorkflowManagementPage({
  context,
  ai,
  assistant,
  propertyEditors,
  expressionEditors,
  expressionTooling,
  expressionToolingIdentity,
  runInputEditors,
  testStimulusEditors,
  workflowDesignerPanels,
  autosaveEnabledByDefault,
  operations,
  navigate
}: {
  context: StudioEndpointContext;
  ai: StudioAssistantRegistry;
  assistant?: WorkflowAssistantController;
  propertyEditors: StudioActivityPropertyEditorContribution[];
  expressionEditors: StudioExpressionEditorContribution[];
  expressionTooling?: StudioExpressionToolingClient;
  expressionToolingIdentity?: ExpressionToolingCacheIdentity;
  runInputEditors: StudioWorkflowRunInputEditorContribution[];
  testStimulusEditors?: StudioTestStimulusEditorContribution[];
  workflowDesignerPanels: StudioWorkflowDesignerPanelContribution[];
  autosaveEnabledByDefault?: boolean;
  operations?: {publishing:StudioContributionAvailability;testRuns:StudioContributionAvailability};
  /** The host's navigation, which asks the editor before it leaves. */
  navigate(path: string): void;
}) {
  const [definitionId, setDefinitionId] = useState(readDefinitionIdFromUrl);
  const [requestedPanel, setRequestedPanel] = useState(readWorkflowEditorPanelFromUrl);
  const [createRequested, setCreateRequested] = useState(false);
  const returnPlanId = useStudioRouteLocation().searchParams.get("returnPlan");
  const backTo = returnPlanId ? { href: upgradePlanPath(returnPlanId), label: "Upgrade plan" } : undefined;

  useEffect(() => {
    const syncFromLocation = () => {
      const url = new URL(window.location.href);
      const selectedDefinitionId = url.searchParams.get("definition");
      const shouldCreate = url.searchParams.get("homeAction") === "create";
      if (shouldCreate) {
        url.searchParams.delete("homeAction");
        window.history.replaceState(window.history.state, "", `${url.pathname}${url.search}${url.hash}`);
      }
      setDefinitionId(selectedDefinitionId);
      setRequestedPanel(selectedDefinitionId && url.searchParams.get("panel") === "versions" ? "versions" : null);
      setCreateRequested(shouldCreate && !selectedDefinitionId);
    };
    syncFromLocation();
    window.addEventListener("popstate", syncFromLocation);
    return () => window.removeEventListener("popstate", syncFromLocation);
  }, []);

  useEffect(() => preloadWhenIdle(WorkflowEditor), []);

  const acknowledgeCreateRequest = useCallback(() => setCreateRequested(false), []);

  const openDefinition = useCallback((id: string | null) => {
    const url = updateWorkflowDefinitionIdInUrl(new URL(window.location.href), id);
    navigate(`${url.pathname}${url.search}${url.hash}`);
  }, [navigate]);

  // Their keys keep an error of the one from showing in the other.
  return definitionId
    ? (
      <WorkflowLazyBoundary key="designer" label="workflow designer" backdropOptOut>
        <WorkflowEditor operations={operations} key={definitionId} context={context} definitionId={definitionId} requestedPanel={requestedPanel} ai={ai} assistant={assistant} propertyEditors={propertyEditors} expressionEditors={expressionEditors} expressionTooling={expressionTooling} expressionToolingIdentity={expressionToolingIdentity} runInputEditors={runInputEditors} testStimulusEditors={testStimulusEditors ?? []} workflowDesignerPanels={workflowDesignerPanels} autosaveEnabledByDefault={autosaveEnabledByDefault} backTo={backTo} onBack={() => backTo ? navigate(backTo.href) : openDefinition(null)} />
      </WorkflowLazyBoundary>
    )
    : (
      <WorkflowLazyBoundary key="definitions" label="workflow definitions">
        <WorkflowDefinitions key={context.baseUrl} context={context} ai={ai} assistant={assistant} onOpen={openDefinition} createRequested={createRequested} onCreateRequestHandled={acknowledgeCreateRequest} runInputEditors={runInputEditors} />
      </WorkflowLazyBoundary>
    );
}

export function WorkflowExecutablesPage({ context, ai, runInputEditors, canBrowseDefinitions, publishingAvailable }: { context: StudioEndpointContext; ai: StudioAssistantRegistry; runInputEditors: StudioWorkflowRunInputEditorContribution[]; canBrowseDefinitions?: boolean; publishingAvailable?: boolean }) {
  const [browse, setBrowse] = useState(readExecutableBrowseLocation);

  useEffect(() => {
    const syncFromLocation = () => setBrowse(readExecutableBrowseLocation());
    window.addEventListener("popstate", syncFromLocation);
    return () => window.removeEventListener("popstate", syncFromLocation);
  }, []);

  const updateBrowse = useCallback((next: ExecutableBrowseLocation) => {
    const url = new URL(window.location.href);
    url.searchParams.delete("view");
    url.searchParams.delete("definition");
    if (next.view !== "published") url.searchParams.set("view", next.view);
    if (next.search.trim()) url.searchParams.set("definition", next.search.trim());
    setBrowse(next);
    window.history.replaceState({}, "", `${url.pathname}${url.search}${url.hash}`);
  }, []);

  return (
    <WorkflowLazyBoundary label="workflow executables">
      <WorkflowExecutables context={context} ai={ai} runInputEditors={runInputEditors} canBrowseDefinitions={canBrowseDefinitions} publishingAvailable={publishingAvailable} browse={browse} onBrowseChange={updateBrowse} />
    </WorkflowLazyBoundary>
  );
}

export function WorkflowInstancesPage({ context, navigate }: { context: StudioEndpointContext; navigate(path: string): void }) {
  return (
    <WorkflowLazyBoundary label="workflow runs">
      <WorkflowRuns context={context} navigate={navigate} />
    </WorkflowLazyBoundary>
  );
}

export function WorkflowInstanceDetailsPage({ context, ai, assistant, expressionEditors = [], incidentRootCauseProviders = [], navigate }: {
  context: StudioEndpointContext;
  ai: StudioAssistantRegistry;
  /** The Workflows module's assistant state: the run page contributes the exact Run and selected activity execution (spec 1193 FR-029). */
  assistant?: WorkflowAssistantController;
  expressionEditors?: StudioExpressionEditorContribution[];
  incidentRootCauseProviders?: StudioIncidentRootCauseProviderContribution[];
  navigate(path: string): void;
}) {
  // A background workspace tab can render while another tab owns the address bar.
  const routeLocation = useStudioRouteLocation();
  const workflowExecutionId = readWorkflowExecutionIdFromUrl(routeLocation.pathname);
  const searchParams = routeLocation.searchParams;
  const workspaceTab = useStudioWorkspaceTab();
  const currentWorkspaceTab = useRef(workspaceTab); currentWorkspaceTab.current = workspaceTab;
  const [historyNavigation, setHistoryNavigation] = useState(0);
  useEffect(() => {
    // The host emits popstate for accepted navigation and stops cross-tab entries in capture phase.
    // Local replaceState and workspace tab restoration have no such navigation event.
    const navigated = () => {
      if (currentWorkspaceTab.current && !currentWorkspaceTab.current.isActive()) return;
      if (readWorkflowExecutionIdFromUrl(window.location.pathname) === workflowExecutionId)
        setHistoryNavigation(value => value + 1);
    };
    window.addEventListener("popstate", navigated);
    return () => window.removeEventListener("popstate", navigated);
  }, [workflowExecutionId]);
  // The host tab location changes for real navigation, while local selection synchronization only
  // replaces the address bar. Apply new same-run intents without replaying our own URL writes.
  const routeIntent = workspaceTab?.location ?? `${routeLocation.pathname}${routeLocation.search}`;
  const initialSelection = useRef<{ workflowExecutionId: string; routeIntent: string; navigation: number; activityExecutionId: string | null; returnTo: string | null; historySearch: string } | null>(null);
  if (initialSelection.current?.workflowExecutionId !== workflowExecutionId || initialSelection.current.navigation !== historyNavigation
      || workspaceTab && initialSelection.current.routeIntent !== routeIntent) {
    initialSelection.current = {
      workflowExecutionId,
      routeIntent,
      navigation: historyNavigation,
      activityExecutionId: readRunSelection(routeLocation.search),
      returnTo: searchParams.get("returnTo"),
      historySearch: routeLocation.search
    };
  } else if (initialSelection.current.routeIntent !== routeIntent) {
    // Older hosts expose only the address bar. Preserve the established per-run activity/return
    // context when local selection writes it, while still forwarding new history targets.
    initialSelection.current = { ...initialSelection.current, routeIntent, historySearch: routeLocation.search };
  }
  const initialActivityExecutionId = initialSelection.current.activityExecutionId;
  const initialReturnTo = initialSelection.current.returnTo;
  const requestedInspectorTab = searchParams.get("tab");
  const [runTitleState, setRunTitleState] = useState({ id: workflowExecutionId, title: "Run" });
  const runTitle = runTitleState.id === workflowExecutionId ? runTitleState.title : "Run";
  const setRunTitle = useCallback((title: string) => {
    setRunTitleState({ id: workflowExecutionId, title });
  }, [workflowExecutionId]);
  useStudioWorkspaceTitle(
    runTitle !== "Run"
      ? runTitle
      : workflowExecutionId
        ? `Run ${workflowExecutionId.length > 10 ? `${workflowExecutionId.slice(0, 8)}…` : workflowExecutionId}`
        : null,
    "Execution"
  );
  const initialInspectorTab = requestedInspectorTab === "issues"
    ? "issues"
    : requestedInspectorTab === "variables"
      ? "variables"
    : requestedInspectorTab === "details"
      ? "details"
      : requestedInspectorTab === "timeline"
        ? "timeline"
        : requestedInspectorTab === "activity" || initialActivityExecutionId
          ? "activity"
          : "timeline";

  return (
    <section className="studio-page wf-page wf-page--run-workbench" data-studio-workspace-backdrop="none">
      <WorkflowLazyBoundary label="workflow run">
        <WorkflowInstanceDetailsWorkbench context={context} ai={ai} assistant={assistant} expressionEditors={expressionEditors} incidentRootCauseProviders={incidentRootCauseProviders} workflowExecutionId={workflowExecutionId} initialActivityExecutionId={initialActivityExecutionId} initialInspectorTab={initialInspectorTab} initialReturnTo={initialReturnTo} initialHistorySearch={initialSelection.current.historySearch} initialHistoryNavigation={historyNavigation} navigate={navigate} onRunTitleChange={setRunTitle} />
      </WorkflowLazyBoundary>
    </section>
  );
}

function readDefinitionIdFromUrl() {
  return new URLSearchParams(window.location.search).get("definition");
}

function readWorkflowEditorPanelFromUrl(): "versions" | null {
  const params = new URLSearchParams(window.location.search);
  return params.get("definition") && params.get("panel") === "versions" ? "versions" : null;
}

function readExecutableBrowseLocation(): ExecutableBrowseLocation {
  const query = new URLSearchParams(window.location.search);
  const view = query.get("view");
  return { view: view === "test-runs" || view === "all" ? view : "published", search: query.get("definition") ?? "" };
}

function readWorkflowExecutionIdFromUrl(pathname = window.location.pathname) {
  const match = /^\/workflows\/instances\/([^/]+)$/.exec(pathname);
  return match ? decodeURIComponent(match[1]) : "";
}
