import type { ReactNode } from "react";
import { Blocks, CircleArrowUp, CirclePlay, LayoutTemplate, SlidersHorizontal, Workflow, Zap } from "lucide-react";
import { authSessionEndedEvent, evaluateBackendRequirements, lazyComponent, preloadWhenIdle, type ElsaStudioModuleApi, type StudioRouteWorkspaceOptions } from "@elsa-workflows/studio-sdk";
import { setDialogs } from "./shared/dialogs";
import { setNotifications } from "./shared/notifications";
import { setStudioRuntime } from "./shared/studioRuntime";
import { startActivityClipboardTabs } from "./editor/clipboard/activityClipboardTab";
import { createObjectExpressionEditorContribution, DictionaryValueEditor, GenericObjectExpandedEditor } from "./expressions/objectExpressionEditor";
import "./styles.css";
import { registerVariableReferenceContribution, VariableReferenceEditor } from "./variables/variableReferenceContribution";
import { registerInputReferenceContribution } from "./expressions/inputReferenceContribution";
import { registerActivityDataMemberReferenceContribution, registerActivityResultReferenceContribution } from "./expressions/activityResultReferenceContribution";
import { WorkflowLazyBoundary } from "./shared/WorkflowLazyBoundary";
import { activityGraphImplementationEditorContribution, activityGraphSchema2ImplementationEditorContribution } from "./activity-definitions/graph/activityGraphContribution";
import { clearActivityDefinitionRecoveryForIdentity, deleteExpiredActivityDefinitionRecovery } from "./activity-definitions/activityDefinitionRecovery";
import {
  eventWorkflowTestStimulusEditor,
  httpWorkflowTestStimulusEditor,
  schedulingWorkflowTestStimulusEditor
} from "./test-runs/workflowTestStimulusEditors";
import { registerWorkflowAssistant } from "./assistant/workflowAssistant";
import { compensationTargetPropertyEditor } from "./compensation/CompensationTargetEditor";
import { workflowDashboardRecordLinks } from "./shared/dashboardRecordLinks";
import type { WorkflowDesignerPanelContext } from "./editor/editorTypes";

const WorkflowTagsRoute = lazyComponent(() => import("./tags/WorkflowTagsPage").then(module => ({ default: module.WorkflowTagsRoute })));
const WorkflowViewsPage = lazyComponent(() => import("./definitions/WorkflowViewsPage").then(module => ({ default: module.WorkflowViewsPage })));
const WorkflowTemplatesPage = lazyComponent(() => import("./templates/WorkflowTemplatesPage").then(module => ({ default: module.WorkflowTemplatesRoute })));
const WorkflowManagementPage = lazyComponent(() => import("./pages").then(module => ({ default: module.WorkflowManagementPage })));
const WorkflowExecutablesPage = lazyComponent(() => import("./pages").then(module => ({ default: module.WorkflowExecutablesPage })));
const WorkflowExecutableInspectorPage = lazyComponent(() => import("./executables/executableInspectorPage").then(module => ({ default: module.WorkflowExecutableInspectorPage })));
const WorkflowInstancesPage = lazyComponent(() => import("./pages").then(module => ({ default: module.WorkflowInstancesPage })));
const WorkflowInstanceDetailsPage = lazyComponent(() => import("./pages").then(module => ({ default: module.WorkflowInstanceDetailsPage })));
const ActivityDefinitionsPage = lazyComponent(() => import("./activity-definitions/ActivityDefinitionsPage").then(module => ({ default: module.ActivityDefinitionsPage })));
const ActivityUpgradesPage = lazyComponent(() => import("./activity-upgrades/ActivityUpgradesPage").then(module => ({ default: module.ActivityUpgradesPage })));
const ActivityAvailabilityPage = lazyComponent(() => import("./activity-availability/ActivityAvailabilityPage").then(module => ({ default: module.ActivityAvailabilityPage })));
const StandaloneTriggersRoute = lazyComponent(() => import("./triggers/TriggersRoute").then(module => ({ default: module.TriggersRoute })));
const StandaloneWorkflowTriggersPanel = lazyComponent(() => import("./triggers/Subscriptions").then(module => ({ default: module.WorkflowTriggersPanel })));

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
export { workflowExecutableAttachment, workflowRunAttachment, workflowVersionAttachment } from "./assistant/workflowAssistantContext";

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
  setStudioRuntime(api.runtime);
  const assistant = registerWorkflowAssistant(api.assistant);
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
  deleteExpiredActivityDefinitionRecovery();
  if (typeof window !== "undefined") {
    window.addEventListener(authSessionEndedEvent, clearActivityDefinitionRecoveryOnAuthSessionEnded);
    // Any Studio page answers a duplicated tab's claim on its clipboard tab ID, not only one with the editor open. Only
    // this registration starts it: a copy of this module bundled by another module must not (activityClipboardTab.ts).
    startActivityClipboardTabs();
  }
  const runInputEditors = () => api.workflowRunInputEditors?.list() ?? [];
  const incidentRootCauseProviders = () => api.incidentRootCauseProviders?.list() ?? [];
  const deferred = (label: string, content: ReactNode) =>
    <WorkflowLazyBoundary label={label}>{content}</WorkflowLazyBoundary>;
  api.workflowDesigner.panels.add({
    id: "workflows.standalone-triggers", title: "Triggers", order: 15,
    supportedResourceKinds: ["workflow-definition"],
    component: ({ context }) => deferred("workflow triggers", <StandaloneWorkflowTriggersPanel api={api} context={context as WorkflowDesignerPanelContext} />)
  });
  api.featureAreas.add({
    id: "workflows",
    title: "Workflows",
    description: "Design, publish and run workflow definitions and inspect runs.",
    ownedPaths: ["/workflows"],
    order: 20,
    nav: {
      title: "Workflows",
      path: "/workflows/definitions",
      icon: Workflow,
      placement: "build",
      childDisplay: "links",
      order: 20,
      items: [
        { id: "workflows-definitions", requiresBackend: [{id:"elsa.api.workflow-design",contractVersion:"1"}], title: "Definitions", path: "/workflows/definitions", placement: "build", parentId: "workflows", order: 10 },
        { id: "workflows-runs", requiresBackend: [{id:"elsa.api.runtime",contractVersion:"1"}], title: "Runs", path: "/workflows/instances", icon: CirclePlay, placement: "operate", order: 10 },
        { id: "workflows-executables", requiresBackend: [{id:"elsa.api.runtime",contractVersion:"1"}], title: "Executables", path: "/workflows/executables", placement: "build", parentId: "workflows", order: 20 },
        { id: "workflows-activity-definitions", requiresBackend: [{id:"elsa.api.activity-design",contractVersion:"1"}], title: "Activity definitions", path: "/workflows/activity-definitions", icon: Blocks, placement: "library", order: 20 },
        { id: "workflows-activity-upgrades", requiresBackend: [{id:"elsa.api.activity-design",contractVersion:"1"}], title: "Activity upgrades", path: "/workflows/activity-definitions/upgrades", icon: CircleArrowUp, placement: "library", order: 30 },
        { id: "workflows-templates", requiresBackend: [{id:"elsa.api.workflow-design",contractVersion:"1",relations:["workflow-templates"]}], title: "Templates", path: "/workflows/templates", icon: LayoutTemplate, placement: "library", order: 25 },
        { id: "workflows-activity-availability", requiresBackend: [{id:"elsa.api.activity-design",contractVersion:"1"}], title: "Activity availability", path: "/workflows/activity-availability", icon: SlidersHorizontal, placement: "authoring", order: 50 },
        { id: "workflows-triggers", requiresBackend: [{id:"elsa.api.standalone-triggers",contractVersion:"1"}], title: "Triggers", path: "/workflows/triggers", icon: Zap, placement: "operate", order: 40 }
      ]
    },
    routes: [
      ...([ ["list", "/workflows/triggers", "Triggers"], ["create", "/workflows/triggers/new", "New trigger"], ["delivery", "/workflows/triggers/deliveries/:deliveryId", "Trigger delivery"], ["details", "/workflows/triggers/:triggerId", "Trigger details"] ] as const).map(([view, path, label]) => ({
        id: `workflows-triggers-${view}`, path, label,
        requiresBackend: [{ id: "elsa.api.standalone-triggers", contractVersion: "1", relations: [view === "delivery" ? "delivery" : "triggers"] }],
        workspace: { resourceKey: (location: URL) => view === "details" || view === "delivery" ? `standalone-trigger-${view}:${location.pathname.split("/").at(-1)}` : null },
        component: ({ navigate }: { navigate(path: string): void }) => deferred("standalone triggers", <StandaloneTriggersRoute api={api} view={view} navigate={navigate} />)
      })),
      ...([ ["list", "/workflows/tags", "Workflow tags"], ["create", "/workflows/tags/new", "New workflow tag"], ["edit", "/workflows/tags/:tagId", "Workflow tag"] ] as const).map(([view, path, label]) => ({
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
        component: ({ navigate }: { navigate(path: string): void }) => deferred("saved views", <WorkflowViewsPage context={api.backend} navigate={navigate} />)
      },
      { id: "workflows-templates", requiresBackend: [{id:"elsa.api.workflow-design",contractVersion:"1",relations:["workflow-templates"]}], path: "/workflows/templates", label: "Workflow templates",
        workspace: workspaceResource("workflow-template", "template"),
        component: ({ navigate }) => deferred("workflow templates", <WorkflowTemplatesPage api={api} navigate={navigate} assistant={assistant} storageScope={expressionToolingIdentity} />) },
      {
        id: "workflows-activity-upgrades", requiresBackend: [{id:"elsa.api.activity-design",contractVersion:"1"}],
        path: "/workflows/activity-definitions/upgrades",
        label: "Activity upgrades",
        workspace: workspaceResource("activity-upgrade-plan", "plan"),
        component: ({ navigate }) => deferred("activity upgrades", <ActivityUpgradesPage context={api.backend} navigate={navigate} />)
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
        component: ({ navigate }) => deferred("workflow definitions", <WorkflowManagementPage navigate={navigate} operations={operationAvailability()} context={api.backend} ai={api.assistant} assistant={assistant} propertyEditors={api.propertyEditors.list()} expressionEditors={api.expressionEditors?.list() ?? []} expressionToolingIdentity={expressionToolingIdentity} runInputEditors={runInputEditors()} testStimulusEditors={api.workflowTestStimulusEditors?.list() ?? []} workflowDesignerPanels={api.workflowDesigner.panels.list()} autosaveEnabledByDefault={api.runtime.workflows?.autosaveEnabledByDefault ?? true} />)
      },
      {
        id: "workflows-executables", requiresBackend: [{id:"elsa.api.runtime",contractVersion:"1"}],
        path: "/workflows/executables",
        label: "Workflow executables",
        component: () => deferred("workflow executables", <WorkflowExecutablesPage canBrowseDefinitions={evaluateBackendRequirements(api.backendSession,[{id:"elsa.api.workflow-design",contractVersion:"1"}]).state === "available"} publishingAvailable={operationAvailability().publishing.state === "available"} context={api.backend} ai={api.assistant} runInputEditors={runInputEditors()} />)
      },
      {
        id: "workflows-executable-inspector", requiresBackend:[{id:"elsa.api.runtime",contractVersion:"1"}],
        path: "/workflows/executables/:artifactId",
        label: "Executable Inspector",
        component: () => deferred("executable inspector", <WorkflowExecutableInspectorPage context={api.backend} ai={api.assistant} assistant={assistant} runInputEditors={runInputEditors()} />)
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
        component: ({ navigate }) => deferred("workflow run", <WorkflowInstanceDetailsPage context={api.backend} incidentRootCauseProviders={incidentRootCauseProviders()} ai={api.assistant} assistant={assistant} expressionEditors={api.expressionEditors.list()} navigate={navigate} />)
      },
      {
        id: "workflows-activity-availability", requiresBackend: [{id:"elsa.api.activity-design",contractVersion:"1"}],
        path: "/workflows/activity-availability",
        label: "Activity availability",
        component: () => deferred("activity availability", <ActivityAvailabilityPage context={api.backend} />)
      }
    ]
  });
  preloadWhenIdle(
    WorkflowManagementPage, WorkflowInstancesPage, WorkflowInstanceDetailsPage, WorkflowExecutablesPage, WorkflowExecutableInspectorPage,
    WorkflowTemplatesPage, WorkflowTagsRoute, WorkflowViewsPage,
    ActivityDefinitionsPage, ActivityUpgradesPage, ActivityAvailabilityPage, StandaloneTriggersRoute, StandaloneWorkflowTriggersPanel,
    VariableReferenceEditor, DictionaryValueEditor, GenericObjectExpandedEditor
  );
}
