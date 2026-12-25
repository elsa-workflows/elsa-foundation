import { StudioAlert, StudioLoadingStatus } from "@elsa-workflows/studio-ui";
import { useExecutionFocusRequest } from "../runs/activities/executionFocus";
import { LoaderCircle } from "lucide-react";
import type { StudioEndpointContext, StudioExpressionEditorContribution, StudioBackendSession, StudioWorkflowRunRelatedLinkContribution } from "@elsa-workflows/studio-sdk";
import { findExecutableNodeFacts } from "../executables/executableGraph";
import { resolveRuntimeActivityLabel } from "../runs/activities/runtimeActivityDisplay";
import type { ActivityCatalogItem, ActivityExecutionStateSummary } from "../workflow-model/workflowTypes";
import { ActivityExecutionInspectionPanel, ExecutionScopeNavigator } from "../runs/activities/ActivityExecutionBrowser";
import { WorkflowActivityExecutionDetails } from "../runs/activities/WorkflowActivityExecutionDetails";
import type { EditorRunCanvas } from "./useEditorRunCanvas";
import type { AttachedExecutionSelection } from "./useAttachedExecutionSelection";

export function AttachedRunActivityInspector({ context, canvas, selection, activityId, ownerId, catalog, expressionEditors, backendSession, runRelatedLinks = [], observationRevision, onEnter }: {
  context: StudioEndpointContext; canvas: EditorRunCanvas; selection: AttachedExecutionSelection;
  activityId: string | null; ownerId: string | null; catalog: ActivityCatalogItem[];
  expressionEditors: StudioExpressionEditorContribution[];
  backendSession?: StudioBackendSession;
  runRelatedLinks?: StudioWorkflowRunRelatedLinkContribution[];
  observationRevision: number;
  onEnter(execution: ActivityExecutionStateSummary): void;
}) {
  const choiceFocus = useExecutionFocusRequest();
  const scopeChoiceFocus = useExecutionFocusRequest();
  const graph = canvas.graph;
  const details = canvas.details;
  if (!canvas.attached) return <StudioAlert>Attach the version used for this Test Run to inspect its run data.</StudioAlert>;
  if (canvas.error) return <StudioAlert tone="danger">{canvas.error}</StudioAlert>;
  if (!graph || !details) return <StudioLoadingStatus>Loading run data…</StudioLoadingStatus>;
  const labelFor = (execution: ActivityExecutionStateSummary) => resolveRuntimeActivityLabel(
    findExecutableNodeFacts(graph, execution)?.presentation,
    catalog.find(item => item.activityTypeKey === execution.activityType), execution.activityType);
  const authoredFacts = activityId ? graph.factsByNodeId.get(activityId) : undefined;
  const execution = selection.execution;
  // A child inside a pinned reusable boundary may have no node in the outer authored graph.
  const boundaryChild = execution && !findExecutableNodeFacts(graph, execution) ? execution : null;
  const identity = boundaryChild ?? authoredFacts;
  if (!identity) return <StudioAlert>This canvas element has no executable activity data.</StudioAlert>;
  const selected = execution?.executableNodeId === identity.executableNodeId ? execution : null;
  const prepared = selection.prepared;
  const inspected = prepared?.execution?.executableNodeId === identity.executableNodeId ? prepared.execution : selected;
  const scopeIndex = selection.scopes.map(item => item.execution.authoredActivityId).lastIndexOf(ownerId ?? "");
  const scope = scopeIndex >= 0 ? selection.scopes[scopeIndex] : undefined;
  const ancestorId = scope?.execution.executableNodeId === identity.executableNodeId
    ? scope.execution.parentActivityExecutionId ?? undefined : scope?.execution.activityExecutionId;
  const choose = (value: ActivityExecutionStateSummary) => { void selection.choose(value, graph, labelFor); };
  return <div className="wf-attached-run-inspection">
    <nav className="wf-execution-scope" aria-label="Execution scope">
      <button type="button" onClick={selection.clear}>All executions</button>
      {selection.scopes.map(item => <button type="button" key={item.execution.activityExecutionId} onClick={() => {
        void selection.choose(item.execution, graph, labelFor, true, item.label).then(ready => { if (ready) onEnter(item.execution); });
      }}>{item.label}</button>)}
      {selection.loading ? <span className="wf-execution-loading" role="status" aria-live="polite" aria-label={selection.execution ? "Loading requested execution" : "Resolving execution scope"}><LoaderCircle size={14} className="wf-execution-loading-spinner" /><span className="wf-visually-hidden">{selection.execution ? "Loading requested execution" : "Resolving execution scope"}</span></span> : null}
    </nav>
    {scope ? <ExecutionScopeNavigator choiceFocus={scopeChoiceFocus} captureFocusOperation={selection.captureFocusOperation} context={context} execution={scope.execution} label={labelFor(scope.execution)} refreshKey={canvas.refreshKey}
      initialPage={prepared?.scopePage?.executionId === scope.execution.activityExecutionId ? prepared.scopePage.page : undefined}
      onSelect={value => { void selection.choose(value, graph, labelFor, true); }} onUnavailable={selection.unavailable} onIncident={choose} /> : null}
    {selection.error ? <div className="wf-execution-error" role="alert">{selection.error} {selection.execution ? "Showing the previous execution. " : null}{selection.canRetry ? <button type="button" onClick={() => { void selection.retry(); }}>Retry selection</button> : null}</div> : null}
    <div className="wf-execution-content" aria-busy={selection.loading}>
    {(!selection.loading && !selection.error || selection.execution) ? <ActivityExecutionInspectionPanel
      key={`${details.instance.workflowExecutionId}:${identity.executableNodeId}`}
      context={context} workflowExecutionId={details.instance.workflowExecutionId} nodeId={identity.executableNodeId}
      nodeLabel={authoredFacts?.presentation?.displayName ?? identity.activityType}
      exactId={inspected?.activityExecutionId} seed={null} confirmedExecution={inspected} onUnavailable={selection.unavailable} ancestorId={ancestorId} refreshKey={canvas.refreshKey}
      initialPage={prepared?.page}
      choiceFocus={choiceFocus} captureFocusOperation={selection.captureFocusOperation} requireExplicitSelection labelFor={labelFor} onSelect={choose} onIncident={choose}
      onEnter={entry => {
        const occurrence = entry.execution.iterationId && entry.iterationPosition && !entry.attempt ? `Iteration ${entry.iterationPosition}` : `Execution ${entry.position}`;
        void selection.choose(entry.execution, graph, labelFor, true, `${labelFor(entry.execution)} · ${occurrence}`)
          .then(ready => { if (ready) onEnter(entry.execution); });
      }}
      renderDetails={(value, navigation, children) => <WorkflowActivityExecutionDetails
        compact context={context} backendSession={backendSession} runRelatedLinks={runRelatedLinks} activity={value} activityCatalog={catalog} executableNodeFacts={findExecutableNodeFacts(graph, value)}
        prepared={prepared?.observationRevision === observationRevision ? prepared : undefined}
        expressionEditors={expressionEditors} executionNavigation={navigation} childExecutions={children} refreshKey={canvas.refreshKey} />}
    /> : null}
    </div>
  </div>;
}
