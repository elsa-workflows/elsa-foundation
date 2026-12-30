import { homeWidgetIds, lazyComponent, preloadWhenIdle, registerHomeWidget, type ElsaStudioModuleApi } from "@elsa-workflows/studio-sdk";
import { createWorkflowPath, homeHasRun, homeHasWorkflow, loadNeedsAttention, loadRecentRuns, loadRecentWorkflows, type HomeRunSummary, type HomeWorkflowSummary, type NeedsAttentionSnapshot } from "./homeData";
import { getStartedSteps, type GetStartedSnapshot } from "./getStartedSteps";
import { createWorkflowsPermission } from "./useMayCreateWorkflows";
import "./home.css";

const GetStartedWidget = lazyComponent(() => import("./GetStartedWidget").then(module => ({ default: module.GetStartedWidget })));
const RecentWorkflowsWidget = lazyComponent(() => import("./HomeListWidget").then(module => ({ default: module.RecentWorkflowsWidget })));
const RecentRunsWidget = lazyComponent(() => import("./HomeListWidget").then(module => ({ default: module.RecentRunsWidget })));
const NeedsAttentionWidget = lazyComponent(() => import("./HomeListWidget").then(module => ({ default: module.NeedsAttentionWidget })));

const moduleId = "Elsa.Studio.Workflows.Dashboard";
const designApi = { id: "elsa.api.workflow-design", contractVersion: "1" };
const runtimeApi = { id: "elsa.api.runtime", contractVersion: "1" };

/** Workflow content on Home: the New workflow button and the core workflow widgets. */
export function registerWorkflowHome(api: ElsaStudioModuleApi) {
  api.homeActions.add({
    id: "workflows.create",
    moduleId,
    label: "New workflow",
    path: createWorkflowPath,
    requiresPermission: createWorkflowsPermission,
    requiresFeature: "workflows",
    requiresBackend: [designApi]
  });

  registerHomeWidget<GetStartedSnapshot>(api, {
    id: homeWidgetIds.getStarted,
    requiresBackend: [designApi, runtimeApi],
    moduleId,
    title: "Create your first workflow",
    description: "The first steps, until you have a workflow and a run.",
    core: true,
    defaultSize: "L",
    supportedSizes: ["L", "wide"],
    load: async ({ signal }) => ({
      definitionExists: await unlessForbidden(homeHasWorkflow(api, signal)),
      runExists: await unlessForbidden(homeHasRun(api, signal))
    }),
    isComplete: snapshot => snapshot !== undefined && getStartedSteps(snapshot).every(step => step.done),
    component: GetStartedWidget
  });

  registerHomeWidget<NeedsAttentionSnapshot>(api, {
    id: homeWidgetIds.needsAttention,
    requiresBackend: [runtimeApi],
    moduleId,
    title: "Needs attention",
    description: "Runs that failed or wait for a retry.",
    core: true,
    requiresFeature: "workflows",
    frameless: true,
    defaultSize: "L",
    supportedSizes: ["M", "wide", "L"],
    minimumRefreshIntervalMs: 60_000,
    load: ({ signal }) => loadNeedsAttention(api, signal),
    component: NeedsAttentionWidget
  });

  registerHomeWidget<HomeRunSummary[]>(api, {
    id: homeWidgetIds.recentRuns,
    requiresBackend: [runtimeApi],
    moduleId,
    title: "Recent runs",
    description: "The latest workflow runs and their status.",
    link: { label: "All runs", path: "/workflows/instances" },
    core: true,
    requiresFeature: "workflows",
    defaultSize: "wide",
    supportedSizes: ["M", "wide", "L"],
    minimumRefreshIntervalMs: 60_000,
    load: ({ signal }) => loadRecentRuns(api, signal),
    isEmpty: runs => !runs?.length,
    emptyState: { description: "Runs appear here once a workflow has run." },
    component: RecentRunsWidget
  });

  registerHomeWidget<HomeWorkflowSummary[]>(api, {
    id: homeWidgetIds.recentWorkflows,
    requiresBackend: [designApi],
    moduleId,
    title: "Recent workflows",
    description: "The workflows that changed last.",
    link: { label: "All workflows", path: "/workflows/definitions" },
    core: true,
    requiresFeature: "workflows",
    defaultSize: "S",
    supportedSizes: ["S", "M", "wide"],
    minimumRefreshIntervalMs: 60_000,
    load: ({ signal }) => loadRecentWorkflows(api, signal),
    isEmpty: workflows => !workflows?.length,
    emptyState: { description: "Workflows you create appear here." },
    component: RecentWorkflowsWidget
  });
  preloadWhenIdle(GetStartedWidget, RecentWorkflowsWidget, RecentRunsWidget, NeedsAttentionWidget);
}

async function unlessForbidden<T>(request: Promise<T>): Promise<T | undefined> {
  try {
    return await request;
  } catch (error) {
    if ((error as { status?: number }).status === 403) return undefined;
    throw error;
  }
}
