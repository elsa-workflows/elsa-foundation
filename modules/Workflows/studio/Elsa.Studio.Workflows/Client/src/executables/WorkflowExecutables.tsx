import { useMemo, useState } from "react";
import { keepPreviousData, useQuery } from "@tanstack/react-query";
import { Play } from "lucide-react";
import { useMay, useStudioListError, qualifyStudioBackendPath, type StudioEndpointContext, type StudioAssistantRegistry, type StudioWorkflowRunInputEditorContribution } from "@elsa-workflows/studio-sdk";
import { StatusChip, StudioAlert, StudioCollectionPage, StudioTimestamp, type OverflowMenuItem } from "@elsa-workflows/studio-ui";
import { updateWorkflowDefinitionIdInUrl } from "../definitions/workflowDefinitionUrl";
import { formatExecutableRoot, getExecutableReferenceStatus } from "../editor/editorHelpers";
import type { ExecutableRunState } from "../editor/editorTypes";
import { getPublicationSlotLifecycleSupport } from "../publishing/publishingApi";
import { createExecutableWorkflowRunFeedback, createExecutableWorkflowRunTarget, useExecutableWorkflowRun } from "../run-workflow/useExecutableWorkflowRun";
import { WorkflowRunInputDialog } from "../run-workflow/WorkflowRunInputDialog";
import { listExecutables } from "../runs/runtimeApi";
import { dispatchAiAction, findAiAction } from "../shared/editorListHelpers";
import { getNotifications, useNotificationGuard } from "../shared/notifications";
import { StudioLink, defaultStudioPathNavigation } from "../shared/StudioLink";
import { workflowPermissions } from "../shared/workflowPermissions";
import { listDefinitions } from "../workflow-model/workflowDesignApi";
import type { WorkflowExecutableListScope, WorkflowExecutableSummary } from "../workflow-model/workflowTypes";
import { executableMatchesDefinitionSearch, getExecutableDefinitionIds, loadDefinitionNames } from "./executableDefinitionNames";
import { ExecutableRunNotice, executablePath, openExecutableInspector } from "./executableShared";
import { UnpublishExecutableDialog } from "./UnpublishExecutableDialog";
import { useExecutableArtifactDownload } from "./useExecutableArtifactExport";

export interface ExecutableBrowseLocation { view: WorkflowExecutableListScope; search: string }

const views: { id: WorkflowExecutableListScope; label: string }[] = [
  { id: "published", label: "Published" }, { id: "test-runs", label: "Test runs" }, { id: "all", label: "All" }
];
/** The server returns every executable at once. Rendering them in parts keeps a long list quick. */
const partSize = 100;
const noNames: ReadonlyMap<string, string> = new Map();

export function WorkflowExecutables({ context, ai, runInputEditors, browse, onBrowseChange, canBrowseDefinitions = true, publishingAvailable = false }: {
  context: StudioEndpointContext;
  ai: StudioAssistantRegistry;
  runInputEditors: StudioWorkflowRunInputEditorContribution[];
  browse: ExecutableBrowseLocation;
  onBrowseChange(browse: ExecutableBrowseLocation): void;
  canBrowseDefinitions?: boolean;
  publishingAvailable?: boolean;
}) {
  const may = useMay();
  const canManagePublications = publishingAvailable && may(workflowPermissions.publish);
  const [shown, setShown] = useState(partSize);
  const [error, setError] = useState("");
  const [status, setStatus] = useState("");
  const [lastRun, setLastRun] = useState<ExecutableRunState | null>(null);
  const [unpublishTarget, setUnpublishTarget] = useState<{ artifactId: string; definitionIds: string[] } | null>(null);
  const queryKey = ["workflow-executables", context.baseUrl, browse.view];
  const list = useQuery({
    queryKey, staleTime: 0, retry: false,
    queryFn: () => listExecutables(context, { scope: browse.view, includeRetired: browse.view === "all" })
  });
  const { denied, message: loadError } = useStudioListError(queryKey, list.error);
  const executables = useMemo(() => denied ? [] : list.data ?? [], [denied, list.data]);
  const definitionIds = useMemo(() => [...new Set(executables.flatMap(getExecutableDefinitionIds))].sort(), [executables]);
  const definitionNames = useQuery({
    queryKey: ["workflow-executable-names", context.baseUrl, definitionIds], staleTime: 0, enabled: definitionIds.length > 0, placeholderData: keepPreviousData,
    queryFn: () => loadDefinitionNames(definitionIds, request => listDefinitions(context, request))
  });
  const names = definitionNames.data ?? noNames;
  const reviewedUnpublishAvailable = useQuery({
    queryKey: ["publication-slot-lifecycle", context.baseUrl], enabled: canManagePublications, retry: false,
    queryFn: () => getPublicationSlotLifecycleSupport(context)
  }).data?.unpublishReviewed ?? false;
  const term = browse.search.trim();
  const matches = useMemo(() => term ? executables.filter(executable => executableMatchesDefinitionSearch(executable, term, names)) : executables, [executables, names, term]);

  const nameOf = (definitionId: string) => names.get(definitionId) ?? definitionId;
  const nameExecutable = (executable: WorkflowExecutableSummary) => {
    const workflows = getExecutableDefinitionIds(executable).map(nameOf);
    const named = workflows.slice(0, 2).join(", ") || executable.artifactId;
    return workflows.length > 2 ? `${named} and ${workflows.length - 2} more` : named;
  };
  const nameArtifact = (artifactId: string) => {
    const executable = executables.find(item => item.artifactId === artifactId);
    return executable ? nameExecutable(executable) : artifactId;
  };
  const clearFeedback = () => { setError(""); setLastRun(null); setStatus(""); };
  const changeBrowse = (change: Partial<ExecutableBrowseLocation>) => { onBrowseChange({ ...browse, ...change }); setShown(partSize); clearFeedback(); };
  const captureNotificationGuard = useNotificationGuard(context);
  const run = useExecutableWorkflowRun({ context, ...createExecutableWorkflowRunFeedback({
    setStatus, setLastRun, nameOf: nameArtifact,
    setError: (message, artifactId) => setError(artifactId ? `${nameArtifact(artifactId)} could not run. ${message}` : message)
  }) });
  const artifactExport = useExecutableArtifactDownload({
    context,
    onExported: (fileName, _executable, canNotify) => { if (canNotify()) getNotifications().notify({ level: "success", title: `Exported ${fileName}` }); },
    onFailed: setError
  });
  const explainAction = findAiAction(ai, "assistant.workflows.explain-executable");
  const explain = (executable: WorkflowExecutableSummary) => {
    clearFeedback();
    if (explainAction && dispatchAiAction(ai, explainAction, executable)) getNotifications().notify({ level: "success", title: `Sent ${nameExecutable(executable)} to the assistant` });
  };
  const getActions = (executable: WorkflowExecutableSummary): OverflowMenuItem[] => {
    const target = createExecutableWorkflowRunTarget(executable);
    const sources = canBrowseDefinitions && may(workflowPermissions.read) ? getExecutableDefinitionIds(executable) : [];
    const published = canManagePublications ? getPublishedWorkflowDefinitionIds(executable) : [];
    const forEachWorkflow = (ids: string[], label: string) => (id: string) => ids.length === 1 ? label : `${label} · ${nameOf(id)}${names.has(id) ? ` (${id})` : ""}`;
    return [
      ...(may(workflowPermissions.run) ? [{ id: "run", label: "Run", disabled: !target || run.runningArtifactId !== null, title: target ? undefined : "Only a published executable can run.",
        onSelect: () => { if (!target) return; clearFeedback(); void run.request(target); } }] : []),
      ...sources.map(id => ({ id: `workflow:${id}`, label: forEachWorkflow(sources, "Open workflow")(id), onSelect: () => defaultStudioPathNavigation(`/workflows/definitions?definition=${encodeURIComponent(id)}`) })),
      ...published.map(id => ({ id: `publication:${id}`, label: forEachWorkflow(published, "Manage publication")(id), onSelect: () => openExecutablePublicationManagement(id) })),
      ...(artifactExport.supported && may(workflowPermissions.readPublishing) ? [{ id: "export", label: "Export", disabled: !executable.definitionVersionId || artifactExport.exportingArtifactId !== null,
        onSelect: () => { clearFeedback(); void artifactExport.exportArtifact(executable); } }] : []),
      ...(explainAction ? [{ id: "explain", label: "Explain", onSelect: () => explain(executable) }] : []),
      ...(reviewedUnpublishAvailable && published.length ? [{ id: "unpublish", label: "Unpublish…", destructive: true,
        onSelect: () => { clearFeedback(); setUnpublishTarget({ artifactId: executable.artifactId, definitionIds: published }); } }] : [])
    ];
  };

  return <>
    <StudioCollectionPage title="Executables" description="Published versions of workflows, as the engine runs them."
      resource={{ singular: "executable", plural: "executables" }} items={matches.slice(0, shown)} getKey={executable => executable.artifactId}
      loading={list.isFetching || (term !== "" && matches.length === 0 && definitionNames.isFetching)} error={loadError}
      onRefresh={async () => { await Promise.all([list.refetch(), definitionIds.length > 0 ? definitionNames.refetch() : undefined]); }}
      views={{ value: browse.view, options: views, onChange: id => changeBrowse({ view: id as WorkflowExecutableListScope }) }}
      search={{ value: browse.search, onChange: search => changeBrowse({ search }) }}
      paging={{ totalCount: matches.length, onLoadMore: shown < matches.length ? () => setShown(shown + partSize) : undefined }}
      onOpen={executable => openExecutableInspector(executable.artifactId)}
      rowActions={{ getLabel: nameExecutable, getItems: getActions }}
      notice={error ? <StudioAlert tone="danger">{error}</StudioAlert> : status ? <ExecutableRunNotice status={status} run={lastRun} /> : undefined}
      empty={{ icon: <Play size={20} />, description: canBrowseDefinitions && may(workflowPermissions.publish) ? "Publish a workflow to create its executable." : "This backend has no published workflows." }}
      columns={[
        { id: "name", header: "Workflow", render: executable => <StudioLink className="studio-row-link" href={executablePath(executable.artifactId)}>{nameExecutable(executable)}</StudioLink> },
        { id: "version", header: "Version", render: executable => executable.artifactVersion },
        { id: "root", header: "Root activity", priority: "low", render: formatExecutableRoot },
        { id: "status", header: "Status", kind: "status", render: executable => <ExecutableStatus executable={executable} /> },
        { id: "published", header: "Published", priority: "low", render: executable => <StudioTimestamp value={executable.publishedAt} format="date-time" fallback="–" /> }
      ]} />
    {unpublishTarget ? <UnpublishExecutableDialog context={context} {...unpublishTarget} definitionNames={names} onClose={() => setUnpublishTarget(null)}
      onUnpublished={async ({ definitionId, slot }) => {
        const canNotify = captureNotificationGuard();
        setUnpublishTarget(null);
        await list.refetch();
        if (canNotify()) getNotifications().notify({ level: "success", title: `Unpublished ${nameOf(definitionId)} · ${slot.slotName}` });
      }} /> : null}
    {run.pending ? <WorkflowRunInputDialog inputs={run.pending.inputs} requiresCorrelationId={run.pending.requiresCorrelationId} returnFocusTo={run.pending.opener} editors={runInputEditors}
      onSubmit={(values, correlationId) => { void run.confirm(values, correlationId); }} onCancel={run.cancel} /> : null}
  </>;
}

function ExecutableStatus({ executable }: { executable: WorkflowExecutableSummary }) {
  if (createExecutableWorkflowRunTarget(executable)) return <StatusChip tone="success">Published</StatusChip>;
  const usable = !executable.deletedAt && executable.references?.some(reference => getExecutableReferenceStatus(reference) === "live");
  return <StatusChip tone="neutral">{usable ? "Test run" : "Retired"}</StatusChip>;
}

function getPublishedWorkflowDefinitionIds(executable: WorkflowExecutableSummary) {
  const definitionIds = new Set<string>();
  for (const reference of executable.references ?? []) {
    const definitionId = reference.definitionId;
    if (reference.scope.toLowerCase() !== "published" || getExecutableReferenceStatus(reference) !== "live" || !definitionId?.trim() || definitionIds.has(definitionId)) continue;
    definitionIds.add(definitionId);
  }
  return [...definitionIds];
}

function openExecutablePublicationManagement(definitionId: string) {
  const definitionUrl = new URL(qualifyStudioBackendPath("/workflows/definitions"), window.location.href);
  const url = updateWorkflowDefinitionIdInUrl(definitionUrl, definitionId, "artifacts");
  window.history.pushState({}, "", `${url.pathname}${url.search}${url.hash}`);
  window.dispatchEvent(new PopStateEvent("popstate"));
}
