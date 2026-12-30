import { RotateCcw, Sparkles, Trash2 } from "lucide-react";
import { useStudioTimeZone } from "@elsa-workflows/studio-sdk";
import { useEffect, useMemo, useRef, useState } from "react";
import { StatusChip, StudioButton, StudioTimestamp, StudioVersionHistory, TechnicalDetails } from "@elsa-workflows/studio-ui";
import type { StudioAssistantRegistry, StudioAiPromptActionContribution } from "@elsa-workflows/studio-sdk";
import type { WorkflowDefinitionState, WorkflowDefinitionVersionDetails, WorkflowVersionSummary } from "../workflow-model/workflowTypes";
import type { WorkflowAssistantController } from "../assistant/workflowAssistant";
import { countSteps, type ActivityCatalogLookup } from "../workflow-model/workflowAdapter";
import { formatDate } from "../shared/workflowFormatting";
import { dispatchAiAction } from "../shared/editorListHelpers";
import type { WorkflowVersionActions } from "./useVersionActions";
import { useWorkflowInspectionContext } from "../runs/useWorkflowInspectionContext";

/** The Workflows module's assistant state for the version history: where a selected version's context goes, and its prompt. */
export interface WorkflowVersionHistoryAssistant {
  ai: StudioAssistantRegistry;
  controller?: WorkflowAssistantController;
  explainAction?: StudioAiPromptActionContribution | null;
}

/**
 * The workflow's saved versions, newest first (spec 1193 story 8). Selecting one discloses that exact version to the assistant as
 * `workflows.version` (its identity only; the server reads the content through the owning design service) and offers to
 * explain it. Versions are immutable: restoring one makes a new version of its content, and the assistant changes none.
 */
export function WorkflowVersionHistory({ definitionId, versions, latestVersionId, publishedVersionIds = [], workingDraft = false, workingDraftSourceVersion, catalog, loadVersion, actions, assistant }: {
  definitionId: string;
  versions: WorkflowVersionSummary[];
  latestVersionId?: string | null;
  publishedVersionIds?: string[];
  workingDraft?: boolean;
  workingDraftSourceVersion?: string | null;
  /** Finds the activities inside containers whose layout only the catalog knows. */
  catalog?: ActivityCatalogLookup;
  loadVersion(versionId: string): Promise<WorkflowDefinitionVersionDetails>;
  /** Absent where versions can't be changed. */
  actions?: WorkflowVersionActions;
  assistant?: WorkflowVersionHistoryAssistant;
}) {
  useStudioTimeZone();
  const [selectedId, setSelectedId] = useState<string | null>(null);
  const [snapshot, setSnapshot] = useState<WorkflowDefinitionVersionDetails | null>(null);
  const [loading, setLoading] = useState(false);
  const [error, setError] = useState<string>();
  const requestGeneration = useRef(0);
  const detailRef = useRef<HTMLDivElement>(null);
  // Below the list on a phone, the details would open out of view.
  useEffect(() => { if (snapshot) detailRef.current?.scrollIntoView?.({ block: "nearest" }); }, [snapshot]);
  const selected = versions.find(version => version.id === selectedId) ?? null;
  useEffect(() => () => { requestGeneration.current++; }, []);
  useWorkflowInspectionContext({
    controller: assistant?.controller, clientId: assistant?.ai.clientId ?? "", kind: "version",
    identity: selected ? { definitionId, versionId: selected.id, version: selected.version } : null
  });
  const explain = () => {
    if (!selected || !assistant?.explainAction) return;
    // The version history contributes the selected version itself (workflows.version-history), so the prompt attaches none.
    dispatchAiAction(assistant.ai, assistant.explainAction, {
      definitionId, versionId: selected.id, version: selected.version, attached: Boolean(assistant.controller?.inspection)
    });
  };
  const change = async (action: WorkflowVersionActions["restore"], version: WorkflowVersionSummary) => {
    const history = detailRef.current?.closest(".studio-version-history");
    // The focused button goes away with the version.
    if (await action(version) === "gone") history?.querySelector<HTMLElement>(".studio-version-history-entry")?.focus();
  };
  const selectVersion = (id: string) => {
    const version = versions.find(item => item.id === id);
    if (!version) return;
    const request = ++requestGeneration.current;
    if (selectedId === id) {
      setSelectedId(null); setSnapshot(null); setLoading(false); setError(undefined);
      return;
    }
    setSelectedId(id); setSnapshot(null); setLoading(true); setError(undefined);
    void loadVersion(id).then(value => {
      if (request === requestGeneration.current) setSnapshot(value);
    }).catch(cause => {
      if (request === requestGeneration.current) setError(cause instanceof Error ? cause.message : "Could not load this workflow version.");
    }).finally(() => {
      if (request === requestGeneration.current) setLoading(false);
    });
  };
  const newestFirst = useMemo(() => [...versions].sort((left, right) => Date.parse(right.createdAt) - Date.parse(left.createdAt)), [versions]);
  const latestId = latestVersionId ?? newestFirst[0]?.id ?? null;
  const statusOf = (versionId: string) => <span className="wf-version-status">
    {publishedVersionIds.includes(versionId) ? <StatusChip tone="success">Published</StatusChip> : null}
    {versionId === latestId ? <StatusChip tone="neutral">Latest</StatusChip> : null}
  </span>;
  const published = selected !== null && publishedVersionIds.includes(selected.id);
  const detail = snapshot && selected ? <div className="wf-version-detail" ref={detailRef}>
    <header>
      <h4>Version {snapshot.version}</h4>
      {statusOf(selected.id)}
      <div className="wf-version-actions">
        {assistant?.explainAction ? <StudioButton size="sm" onClick={explain}><Sparkles size={14} aria-hidden="true" /> Explain</StudioButton> : null}
        {actions && selected.id !== latestId ? <>
          <StudioButton size="sm" aria-disabled={actions.busy} onClick={() => { if (!actions.busy) void change(actions.restore, selected); }}><RotateCcw size={14} aria-hidden="true" /> Restore this version</StudioButton>
          {published ? null : <StudioButton size="sm" aria-disabled={actions.busy} onClick={() => { if (!actions.busy) void change(actions.remove, selected); }}><Trash2 size={14} aria-hidden="true" /> Delete version</StudioButton>}
        </> : null}
      </div>
    </header>
    {actions && (published || selected.id === latestId) ? <p className="wf-version-note">{published ? "A published" : "The latest"} version can't be deleted.</p> : null}
    <dl>
      <div><dt>Saved</dt><dd>{formatDate(selected.createdAt)}</dd></div>
      {selected.restoredFromVersion ? <div><dt>Restored from</dt><dd>Version {selected.restoredFromVersion}</dd></div> : null}
      <div><dt>Name</dt><dd>{snapshot.definition.name}</dd></div>
      {snapshot.definition.description ? <div><dt>Description</dt><dd>{snapshot.definition.description}</dd></div> : null}
      <div><dt>Contains</dt><dd>{describeContents(snapshot.state, catalog)}</dd></div>
    </dl>
    <TechnicalDetails>
      <pre>{JSON.stringify({ state: snapshot.state, layout: snapshot.layout, activityPresentation: snapshot.activityPresentation ?? [] }, null, 2)}</pre>
    </TechnicalDetails>
  </div> : loading ? <p role="status">Loading this version…</p> : error ? <p role="alert">{error}</p> : null;
  return (
    <>
      {workingDraft ? <p className="wf-version-draft-note">
        Your changes go into the draft{workingDraftSourceVersion ? `, which is based on version ${workingDraftSourceVersion}` : ""}. Publishing saves it as a new version.
      </p> : null}
      <StudioVersionHistory
        label="Workflow version history"
        items={newestFirst.map(version => ({
          id: version.id,
          ariaLabel: `Select version ${version.version}`,
          title: `Version ${version.version}`,
          subtitle: <>
            <StudioTimestamp value={version.createdAt} format="short" />
            {version.restoredFromVersion ? <><br />Restored from version {version.restoredFromVersion}</> : null}
          </>,
          status: statusOf(version.id)
        }))}
        selectedId={selectedId}
        onSelect={selectVersion}
        emptyState="No versions yet. Publishing the workflow saves its first version."
        selectionHint="Choose a version to look at it."
        detail={detail}
      />
    </>
  );
}

/** What a version is made of, for telling versions apart at a glance. */
function describeContents(state: WorkflowDefinitionState, catalog?: ActivityCatalogLookup) {
  return [
    countOf(state.rootActivity ? countSteps(state.rootActivity, catalog) : 0, "step", "steps"),
    countOf(state.inputs?.length ?? 0, "input", "inputs"),
    countOf(state.outputs?.length ?? 0, "output", "outputs"),
    countOf(state.variables?.length ?? 0, "variable", "variables")
  ].join(", ");
}

function countOf(count: number, one: string, many: string) {
  return `${count} ${count === 1 ? one : many}`;
}
