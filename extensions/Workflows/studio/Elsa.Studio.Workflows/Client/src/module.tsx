import { lazy, type ReactNode } from "react";
import { Zap } from "lucide-react";
import { authSessionEndedEvent, evaluateBackendRequirements, type ElsaStudioModuleApi, type StudioRouteWorkspaceOptions } from "@elsa-workflows/studio-sdk";
import { setDialogs } from "./shared/dialogs";
import { setNotifications } from "./shared/notifications";
import { startActivityClipboardTabs } from "./editor/clipboard/activityClipboardTab";
import { createObjectExpressionEditorContribution } from "./expressions/objectExpressionEditor";
import "./styles.css";
import "./workspaceAppearance.css";
import { registerVariableReferenceContribution } from "./variables/variableReferenceContribution";
import { registerInputReferenceContribution } from "./expressions/inputReferenceContribution";
import { registerActivityDataMemberReferenceContribution, registerActivityResultReferenceContribution } from "./expressions/activityResultReferenceContribution";
import { WorkflowLazyBoundary } from "./shared/WorkflowLazyBoundary";
import { activityGraphImplementationEditorContribution, activityGraphSchema2ImplementationEditorContribution } from "./activity-definitions/graph/activityGraphContribution";
import { clearActivityDefinitionRecoveryForIdentity } from "./activity-definitions/activityDefinitionRecovery";
import {
  eventWorkflowTestStimulusEditor,
  httpWorkflowTestStimulusEditor,
  schedulingWorkflowTestStimulusEditor
} from "./test-runs/workflowTestStimulusEditors";
import { registerWorkflowWeaver } from "./weaver/workflowWeaver";
import { compensationTargetPropertyEditor } from "./compensation/CompensationTargetEditor";
import { workflowDashboardRecordLinks } from "./shared/dashboardRecordLinks";
import type { WorkflowDesignerPanelContext } from "./editor/editorTypes";

const WorkflowTagsRoute = lazy(() => import("./tags/WorkflowTagsPage").then(module => ({ default: module.WorkflowTagsRoute })));
const WorkflowViewsRoute = lazy(() => import("./definitions/WorkflowViewsPage").then(module => ({ default: module.WorkflowViewsRoute })));
const WorkflowTemplatesPage = lazy(() => import("./templates/WorkflowTemplatesPage").then(module => ({ default: module.WorkflowTemplatesRoute })));
const WorkflowManagementPage = lazy(() => import("./pages").then(module => ({ default: module.WorkflowManagementPage })));
const WorkflowExecutablesPage = lazy(() => import("./pages").then(module => ({ default: module.WorkflowExecutablesPage })));
const WorkflowExecutableInspectorPage = lazy(() => import("./executables/executableInspectorPage").then(module => ({ default: module.WorkflowExecutableInspectorPage })));
const WorkflowInstancesPage = lazy(() => import("./pages").then(module => ({ default: module.WorkflowInstancesPage })));
const WorkflowInstanceDetailsPage = lazy(() => import("./pages").then(module => ({ default: module.WorkflowInstanceDetailsPage })));
const ActivityDefinitionsPage = lazy(() => import("./activity-definitions/ActivityDefinitionsPage").then(module => ({ default: module.ActivityDefinitionsPage })));
const ActivityUpgradeWorkbenchPage = lazy(() => import("./activity-upgrades/ActivityUpgradeWorkbenchPage").then(module => ({ default: module.ActivityUpgradeWorkbenchPage })));
const ActivityAvailabilityPage = lazy(() => import("./activity-availability/ActivityAvailabilityPage").then(module => ({ default: module.ActivityAvailabilityPage })));
const StandaloneTriggersRoute = lazy(() => import("./triggers/TriggersRoute").then(module => ({ default: module.TriggersRoute })));
const StandaloneWorkflowTriggersPanel = lazy(() => import("./triggers/Subscriptions").then(module => ({ default: module.WorkflowTriggersPanel })));

// register() has no host-provided teardown to unregister this listener, and it can run more than once
// (module reloads, tests). Keeping the handler as a stable module-level reference makes repeat
// registration a no-op for addEventListener instead of piling up one listener per call; the handler
// reads the most recently registered module's identity so it always reacts on behalf of the current
// registration.
let latestModuleApi: ElsaStudioModuleApi | null = null;

function clearActivityDefinitionRecoveryOnAuthSessionEnded() {
  const identity = latestModuleApi?.runtime.identity;
  if (identity?.subject && identity.tenantId) {
    clearActivityDefinitionRecoveryForIdentity(identity);
  }
}

// WorkflowDesignerPanelContext is the TContext behind the workflow.designer.panels slot — exported so
// contributed-panel authors can type their `context` prop instead of hand-copying the shape.
export type { GraphPaletteElement } from "./canvas/graphPaletteElements";
export type { WorkflowConnectSource, WorkflowDesignerPanelContext } from "./editor/editorTypes";
export type { EnumWorkflowRunInputEditorOptions } from "./run-workflow/workflowRunInputEditorContributions";
export type { ActivityDefinitionsObservation } from "./activity-definitions/activityDefinitionObservability";
export { capabilityIds, resolveCapabilityLink } from "./shared/capabilities";
export { workflowExecutableAttachment, workflowRunAttachment, workflowVersionAttachment } from "./weaver/workflowWeaverContext";

/** A screen that edits one resource named by a query parameter; its list view (no parameter) may open in several tabs. */
function workspaceResource(kind: string, parameter: string): StudioRouteWorkspaceOptions {
  return { resourceKey: location => { const id = location.searchParams.get(parameter); return id ? `${kind}:${id}` : null; } };
}

/** A definition's draft and each version are distinct resources; its sections are views of one of them. */
const activityDefinitionWorkspace: StudioRouteWorkspaceOptions = {
  resourceKey: location => {
    const definitionId = location.searchParams.get("definition");
    if (!definitionId) return null;
    const draftId = location.searchParams.get("draft");
    const versionId = location.searchParams.get("version");
    return `activity-definition:${definitionId}:${draftId ? `draft:${draftId}` : versionId ? `version:${versionId}` : "overview"}`;
  }
};

function activityDefinitionCollectionTools(api: ElsaStudioModuleApi) {
  const actions = api.activityDefinitionCollectionActions?.list() ?? [];
  if (!actions.length) return [];
  const routes = new Map(api.routes.list().map(route => [route.id, route]));
  return actions.flatMap(({ id, routeId }) => {
    const route = routes.get(routeId);
    return route && !/[:*]/.test(route.path) ? [{ id, label: route.label, path: route.path }] : [];
  });
}

export function register(api: ElsaStudioModuleApi) {
  setDialogs(api.dialogs);
  setNotifications(api.notifications);
  const weaver = registerWorkflowWeaver(api.weaver);
  const operationAvailability = () => ({
    publishing: evaluateBackendRequirements(api.backendSession,[{id:"elsa.api.publishing",contractVersion:"1",relations:["publication-snapshot-preflight","workflow-publish"]}]),
    testRuns: evaluateBackendRequirements(api.backendSession,[{id:"elsa.api.publishing",contractVersion:"1",relations:["workflow-draft-test-runs","workflow-test-run-status"]}])
  });
  const expressionToolingIdentity = {
    backend: api.backend.baseUrl || "same-origin",
    subject: api.runtime.identity?.subject?.trim() || "anonymous",
    tenantId: api.runtime.identity?.tenantId?.trim() || "default"
  };
  registerVariableReferenceContribution(api.expressionEditors);
  api.expressionEditors.add(createObjectExpressionEditorContribution(() => api.propertyEditors.list()));
  registerInputReferenceContribution(api.expressionEditors);
  registerActivityResultReferenceContribution(api.expressionEditors);
  registerActivityDataMemberReferenceContribution(api.expressionEditors);
  api.propertyEditors.add(compensationTargetPropertyEditor);
  api.workflowTestStimulusEditors?.add(httpWorkflowTestStimulusEditor);
  api.workflowTestStimulusEditors?.add(eventWorkflowTestStimulusEditor);
  api.workflowTestStimulusEditors?.add(schedulingWorkflowTestStimulusEditor);
  for (const link of workflowDashboardRecordLinks) {
    api.dashboardRecordLinks?.add(link);
  }
  api.activityEditors.add({...activityGraphImplementationEditorContribution, requiresBackend:[{id:"elsa.api.activity-design",contractVersion:"1"}]});
  api.activityEditors.add({...activityGraphSchema2ImplementationEditorContribution, requiresBackend:[{id:"elsa.api.activity-design",contractVersion:"1"}]});
  latestModuleApi = api;
  if (typeof window !== "undefined") {
    window.addEventListener(authSessionEndedEvent, clearActivityDefinitionRecoveryOnAuthSessionEnded);
    // Any Studio page answers a duplicated tab's claim on its clipboard tab ID, not only one with the editor open. Only
    // this registration starts it: a copy of this module bundled by another module must not (activityClipboardTab.ts).
    startActivityClipboardTabs();
  }
  const runInputEditors = () => api.workflowRunInputEditors?.list() ?? [];
  const runRelatedLinks = () => api.workflowRunRelatedLinks?.list() ?? [];
  const incidentRootCauseProviders = () => api.incidentRootCauseProviders?.list() ?? [];
  const deferred = (label: string, content: ReactNode) =>
    <WorkflowLazyBoundary label={label}>{content}</WorkflowLazyBoundary>;
  api.workflowDesigner.panels.add({
    id: "workflows.standalone-triggers", title: "Triggers", side: "right", order: 15,
    supportedResourceKinds: ["workflow-definition"],
    component: ({ context }) => deferred("workflow triggers", <StandaloneWorkflowTriggersPanel api={api} context={context as WorkflowDesignerPanelContext} />)
  });
  api.featureAreas.add({
    id: "workflows",
    title: "Workflows",
    description: "Design, publish and run workflow definitions and inspect runs.",
    navGroup: "Workspace",
    ownedPaths: ["/workflows"],
    required: true,
    defaultEnabled: true,
    order: 20,
    nav: {
      title: "Workflows",
      path: "/workflows/definitions",
      iconColor: "var(--studio-nav-icon-blue)",
      placement: "build",
      childDisplay: "links",
      order: 20,
      items: [
        { id: "workflows-definitions", requiresBackend: [{id:"elsa.api.workflow-design",contractVersion:"1"}], title: "Definitions", path: "/workflows/definitions", iconColor: "var(--studio-nav-icon-blue)", placement: "build", parentId: "workflows", order: 10 },
        { id: "workflows-runs", requiresBackend: [{id:"elsa.api.runtime",contractVersion:"1"}], title: "Runs", path: "/workflows/instances", iconColor: "var(--studio-nav-icon-blue)", placement: "operate", order: 30 },
        { id: "workflows-executables", requiresBackend: [{id:"elsa.api.runtime",contractVersion:"1"}], title: "Executables", path: "/workflows/executables", iconColor: "var(--studio-nav-icon-amber)", placement: "build", parentId: "workflows", order: 20 },
        { id: "workflows-activity-definitions", requiresBackend: [{id:"elsa.api.activity-design",contractVersion:"1"}], title: "Activity definitions", path: "/workflows/activity-definitions", iconColor: "var(--studio-nav-icon-violet)", placement: "build", parentId: "library", order: 20 },
        { id: "workflows-activity-upgrades", requiresBackend: [{id:"elsa.api.activity-design",contractVersion:"1"}], title: "Activity upgrades", path: "/workflows/activity-definitions/upgrades", placement: "build", parentId: "library", order: 30 },
        { id: "workflows-templates", requiresBackend: [{id:"elsa.api.workflow-design",contractVersion:"1",relations:["workflow-templates"]}], title: "Templates", path: "/workflows/templates", iconColor: "var(--studio-nav-icon-blue)", placement: "build", parentId: "library", order: 25 },
        { id: "workflows-activity-availability", requiresBackend: [{id:"elsa.api.activity-design",contractVersion:"1"}], title: "Activity availability", path: "/workflows/activity-availability", iconColor: "var(--studio-nav-icon-teal)", placement: "authoring", order: 50 },
        { id: "workflows-triggers", requiresBackend: [{id:"elsa.api.standalone-triggers",contractVersion:"1"}], title: "Triggers", path: "/workflows/triggers", icon: Zap, iconColor: "var(--studio-nav-icon-amber)", placement: "operate", order: 35 }
      ]
    },
    routes: [
      ...([ ["list", "/workflows/triggers", "Triggers"], ["create", "/workflows/triggers/new", "Create trigger"], ["delivery", "/workflows/triggers/deliveries/:deliveryId", "Trigger delivery"], ["details", "/workflows/triggers/:triggerId", "Trigger details"] ] as const).map(([view, path, label]) => ({
        id: `workflows-triggers-${view}`, path, label,
        requiresBackend: [{ id: "elsa.api.standalone-triggers", contractVersion: "1", relations: [view === "delivery" ? "delivery" : "triggers"] }],
        workspace: { resourceKey: (location: URL) => view === "details" || view === "delivery" ? `standalone-trigger-${view}:${location.pathname.split("/").at(-1)}` : null },
        component: ({ navigate }: { navigate(path: string): void }) => deferred("standalone triggers", <StandaloneTriggersRoute api={api} view={view} navigate={navigate} />)
      })),
      ...([ ["list", "/workflows/tags", "Workflow tags"], ["create", "/workflows/tags/new", "New workflow tag"], ["edit", "/workflows/tags/:tagId", "Edit workflow tag"] ] as const).map(([view, path, label]) => ({
        id: `workflows-tags-${view}`,
        requiresBackend: [{ id: "elsa.api.workflow-design", contractVersion: "1", relations: ["workflow-tags", "workflow-tag"] }],
        path, label,
        component: ({ navigate }: { navigate(path: string): void }) => deferred("workflow tags", <WorkflowTagsRoute key={view} context={api.backend} view={view} navigate={navigate} />)
      })),
      {
        id: "workflows-views",
        requiresBackend: [{ id: "elsa.api.workflow-design", contractVersion: "1", relations: ["workflow-views", "workflow-view"] }],
        path: "/workflows/views",
        label: "Saved views",
        component: ({ navigate }: { navigate(path: string): void }) => deferred("saved views", <WorkflowViewsRoute context={api.backend} view="list" navigate={navigate} />)
      },
      { id: "workflows-templates", requiresBackend: [{id:"elsa.api.workflow-design",contractVersion:"1",relations:["workflow-templates"]}], path: "/workflows/templates", label: "Workflow templates",
        workspace: workspaceResource("workflow-template", "template"),
        component: ({ navigate }) => deferred("workflow templates", <WorkflowTemplatesPage api={api} navigate={navigate} weaver={weaver} clipboardScope={expressionToolingIdentity} />) },
      {
        id: "workflows-activity-upgrades", requiresBackend: [{id:"elsa.api.activity-design",contractVersion:"1"}],
        path: "/workflows/activity-definitions/upgrades",
        label: "Activity definition upgrades",
        workspace: workspaceResource("activity-upgrade-plan", "plan"),
        component: ({ navigate }) => deferred("Activity definition upgrades", <ActivityUpgradeWorkbenchPage context={api.backend} navigateToStudioPath={navigate} />)
      },
      ...[
        { id: "workflows-activity-definitions", path: "/workflows/activity-definitions", label: "Activity definitions" },
        { id: "agent-activity-definition", path: "/agents/definitions", label: "Agent" }
      ].map(({ id, path, label }) => ({
        id, path, label, requiresBackend: [{ id: "elsa.api.activity-design", contractVersion: "1" }],
        workspace: activityDefinitionWorkspace,
        component: ({ navigate }: { navigate(path: string): void }) => deferred(label, <ActivityDefinitionsPage agentWorkspace={path === "/agents/definitions"} collectionTools={path === "/workflows/activity-definitions" ? activityDefinitionCollectionTools(api) : []} context={api.backend} activityEditors={() => api.activityEditors.list()} graphExtensions={() => ({ properties: api.propertyEditors.list(), expressions: api.expressionEditors.list(), panels: api.workflowDesigner.panels.list() })} inputEditors={runInputEditors} runtime={api.runtime} navigateToStudioPath={navigate} />)
      })),
      {
        id: "workflows-definitions", requiresBackend: [{id:"elsa.api.workflow-design",contractVersion:"1"}],
        path: "/workflows/definitions",
        label: "Workflow definitions",
        workspace: workspaceResource("workflow-definition", "definition"),
        component: ({ navigate }) => deferred("workflow definitions", <WorkflowManagementPage backendSession={api.backendSession} operations={operationAvailability()} context={api.backend} ai={api.weaver} weaver={weaver} propertyEditors={api.propertyEditors.list()} expressionEditors={api.expressionEditors?.list() ?? []} runRelatedLinks={runRelatedLinks()} expressionToolingIdentity={expressionToolingIdentity} runInputEditors={runInputEditors()} testStimulusEditors={api.workflowTestStimulusEditors?.list() ?? []} workflowDesignerPanels={api.workflowDesigner.panels.list()} autosaveEnabledByDefault={api.runtime.workflows?.autosaveEnabledByDefault ?? true} />)
      },
      {
        id: "workflows-executables", requiresBackend: [{id:"elsa.api.runtime",contractVersion:"1"}],
        path: "/workflows/executables",
        label: "Workflow executables",
        component: () => deferred("workflow executables", <WorkflowExecutablesPage canBrowseDefinitions={evaluateBackendRequirements(api.backendSession,[{id:"elsa.api.workflow-design",contractVersion:"1"}]).state === "available"} canManagePublications={operationAvailability().publishing.state === "available"} context={api.backend} ai={api.weaver} runInputEditors={runInputEditors()} />)
      },
      {
        id: "workflows-executable-inspector", requiresBackend:[{id:"elsa.api.runtime",contractVersion:"1"}],
        path: "/workflows/executables/:artifactId",
        label: "Executable Inspector",
        component: () => deferred("executable inspector", <WorkflowExecutableInspectorPage context={api.backend} ai={api.weaver} weaver={weaver} runInputEditors={runInputEditors()} />)
      },
      {
        id: "workflows-instances", requiresBackend: [{id:"elsa.api.runtime",contractVersion:"1"}],
        path: "/workflows/instances",
        label: "Workflow runs",
        component: ({ navigate }) => deferred("workflow runs", <WorkflowInstancesPage context={api.backend} navigate={navigate} />)
      },
      {
        id: "workflows-instance-detail", requiresBackend:[{id:"elsa.api.runtime",contractVersion:"1"}],
        path: "/workflows/instances/:workflowExecutionId",
        label: "Workflow run",
        component: ({ navigate }) => deferred("workflow run", <WorkflowInstanceDetailsPage context={api.backend} backendSession={api.backendSession} runRelatedLinks={runRelatedLinks()} incidentRootCauseProviders={incidentRootCauseProviders()} ai={api.weaver} weaver={weaver} expressionEditors={api.expressionEditors.list()} navigate={navigate} />)
      },
      {
        id: "workflows-activity-availability", requiresBackend: [{id:"elsa.api.activity-design",contractVersion:"1"}],
        path: "/workflows/activity-availability",
        label: "Activity availability",
        component: () => deferred("activity availability", <ActivityAvailabilityPage context={api.backend} />)
      }
    ]
  });
}
