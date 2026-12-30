import { Suspense, useEffect, useMemo, useState } from "react";
import { StatusChip, StudioButton } from "@elsa-workflows/studio-ui";
import { lazyComponent, preloadWhenIdle, type StudioEndpointContext } from "@elsa-workflows/studio-sdk";
import { useNotificationGuard } from "../shared/notifications";
import { capabilityIds, hasCapabilityLink } from "../shared/capabilities";
import { workflowTagLabel } from "../tags/workflowTagLabel";
import { getWorkflowOrganization, getWorkflowTag, workflowTagAssignmentKey } from "./workflowOrganizationApi";

const WorkflowTagsDialog = lazyComponent(() => import("../tags/WorkflowTagsDialog").then(module => ({ default: module.WorkflowTagsDialog })));
const MoveWorkflowDefinitionsDialog = lazyComponent(() => import("./folders/MoveWorkflowDefinitionsDialog").then(module => ({ default: module.MoveWorkflowDefinitionsDialog })));

interface OrganizationSummary {
  folder: string;
  tags: { key: string; label: string }[];
  canMove: boolean;
  canAssignTags: boolean;
}

/** The folder and tags of a workflow. They belong to the definition, so they can change while the draft is read-only. */
export function WorkflowOrganizationFields({ context, definitionId, name, onSaved }: {
  context: StudioEndpointContext; definitionId: string; name: string; onSaved(): void;
}) {
  const [loaded, setLoaded] = useState<{ context: StudioEndpointContext; definitionId: string; summary: OrganizationSummary | null; status?: "loading" | "failed" }>();
  const [attempt, setAttempt] = useState(0);
  const [open, setOpen] = useState<{ kind: "tags" | "move"; saved(): void } | null>(null);
  const notificationScope = useMemo(() => ({ context, definitionId }), [context, definitionId]);
  const captureNotificationGuard = useNotificationGuard(notificationScope);
  const reload = () => setAttempt(value => value + 1);

  useEffect(() => preloadWhenIdle(WorkflowTagsDialog, MoveWorkflowDefinitionsDialog), []);
  useEffect(() => setOpen(null), [context, definitionId]);
  useEffect(() => {
    let active = true;
    // While it loads and after a failure, the last known values stay.
    const show = (status: "loading" | "failed") => { if (active) setLoaded(last => ({
      context, definitionId, status, summary: last?.context === context && last.definitionId === definitionId ? last.summary : null
    })); };
    async function load() {
      const supported = await hasCapabilityLink(context, capabilityIds.workflowDesign, "workflow-organization");
      if (supported) show("loading");
      const summary = supported ? await loadSummary(context, definitionId) : null;
      if (active) setLoaded({ context, definitionId, summary });
    }
    load().catch(() => show("failed"));
    return () => { active = false; };
  }, [context, definitionId, attempt]);

  const openDialog = (kind: "tags" | "move") => {
    const canNotify = captureNotificationGuard();
    setOpen({ kind, saved: () => {
      if (!canNotify()) return;
      reload();
      onSaved();
    } });
  };
  const close = () => setOpen(current => current === open ? null : current);

  const current = loaded?.context === context && loaded.definitionId === definitionId ? loaded : undefined;
  if (!current) return null;
  const { summary, status } = current;
  return <>
    {status === "failed" ? <p className="wf-properties-status is-error" role="alert">
      The folder and tags could not be loaded. <StudioButton size="sm" onClick={reload}>Retry</StudioButton>
    </p> : null}
    {!summary && status === "loading" ? <dl className="wf-properties-facts">
      <div><dt>Folder</dt><dd><span role="status">Loading…</span></dd></div>
      <div><dt>Tags</dt><dd><span role="status">Loading…</span></dd></div>
    </dl> : null}
    {summary ? <dl className="wf-properties-facts">
      <div>
        <dt>Folder</dt>
        <dd>
          <span>{summary.folder}</span>
          {summary.canMove ? <StudioButton size="sm" aria-label="Change folder" onClick={() => openDialog("move")}>Change</StudioButton> : null}
        </dd>
      </div>
      <div>
        <dt>Tags</dt>
        <dd>
          {summary.tags.length ? summary.tags.map(({ key, label }) => <StatusChip key={key}>{label}</StatusChip>) : <span>No tags</span>}
          {summary.canAssignTags ? <StudioButton size="sm" aria-label="Change tags" onClick={() => openDialog("tags")}>Change</StudioButton> : null}
        </dd>
      </div>
    </dl> : null}
    {open ? <Suspense fallback={null}>
      {open.kind === "tags" ? <WorkflowTagsDialog context={context} definitionId={definitionId} name={name} onSaved={open.saved} onClose={close} />
        : <MoveWorkflowDefinitionsDialog context={context} definitionIds={[definitionId]} onMoved={open.saved} onClose={close} />}
    </Suspense> : null}
  </>;
}

async function loadSummary(context: StudioEndpointContext, definitionId: string): Promise<OrganizationSummary> {
  const [organization, movable] = await Promise.all([
    getWorkflowOrganization(context, definitionId),
    hasCapabilityLink(context, capabilityIds.workflowDesign, "workflow-definition-folder-move")
  ]);
  const tagIds = [...new Set(organization.tags.map(assignment => assignment.tagId))];
  // A tag that can't be read still shows, by its ID.
  const catalog = (await Promise.allSettled(tagIds.map(tagId => getWorkflowTag(context, tagId))))
    .flatMap(result => result.status === "fulfilled" ? [result.value] : []);
  return {
    folder: organization.folderBreadcrumb.map(folder => folder.name).join(" / ") || "Unfiled",
    tags: organization.tags.map(assignment => ({ key: workflowTagAssignmentKey(assignment), label: workflowTagLabel(assignment, catalog) })),
    canMove: movable && organization.permissions?.canManageFolders === true,
    canAssignTags: organization.permissions?.canAssignTags === true
  };
}
