import { useRef, useState } from "react";
import { Bookmark } from "lucide-react";
import { StudioAlert, StudioCheckboxField, StudioCollectionPage, StudioDialog, StudioDialogFooter, StudioField, StudioShellBreadcrumbs } from "@elsa-workflows/studio-ui";
import { useStudioPagedCollection, type StudioEndpointContext } from "@elsa-workflows/studio-sdk";
import { getDialogs } from "../shared/dialogs";
import { notifySuccess } from "../shared/notifications";
import { StudioLink } from "../shared/StudioLink";
import { updateWorkflowDefinitionBrowseUrl, workflowBrowseLocationFromQuery } from "./workflowDefinitionBrowseLocation";
import { deleteWorkflowView, listWorkflowViews, saveWorkflowView, type WorkflowLibraryView } from "./workflowOrganizationApi";

const definitionsPath = "/workflows/definitions";
const reason = (error: unknown) => error instanceof Error ? error.message : "Check your access and try again.";
const viewPath = (view: WorkflowLibraryView) => {
  const url = updateWorkflowDefinitionBrowseUrl(new URL(definitionsPath, window.location.origin), workflowBrowseLocationFromQuery(view.query, view.id, view.columns));
  return `${url.pathname}${url.search}`;
};

export function WorkflowViewsPage({ context, navigate }: { context: StudioEndpointContext; navigate(path: string): void }) {
  const { pages, ...views } = useStudioPagedCollection(["workflow-views", context.baseUrl], () => listWorkflowViews(context));
  const [deleted, setDeleted] = useState<ReadonlySet<string>>(new Set());
  const [failure, setFailure] = useState<string | null>(null);
  const [editing, setEditing] = useState<WorkflowLibraryView | null>(null);

  const deleteView = async (view: WorkflowLibraryView) => {
    const confirmed = await getDialogs().confirm({ title: `Delete ${view.name}?`, tone: "danger", confirmLabel: "Delete",
      message: view.shared ? "The view disappears for everyone it is shared with. Its workflows stay." : "Only the view is deleted. Its workflows stay." });
    if (!confirmed) return;
    setFailure(null);
    try {
      await deleteWorkflowView(context, view);
      setDeleted(current => new Set(current).add(view.id));
      notifySuccess(`Deleted ${view.name}`);
    } catch (error) { setFailure(`${view.name} could not be deleted. ${reason(error)}`); }
  };

  return <>
    <StudioShellBreadcrumbs items={[{ href: definitionsPath, label: "Definitions" }]} current="Saved views"
      renderLink={item => <StudioLink href={item.href} navigateToStudioPath={navigate}>{item.label}</StudioLink>} />
    <StudioCollectionPage title="Saved views" description="Filters, sorting and columns of the workflow definitions list, kept under a name."
      resource={{ singular: "saved view", plural: "saved views" }} getKey={view => view.id}
      {...views} items={views.items.filter(view => !deleted.has(view.id))}
      notice={failure ? <StudioAlert tone="danger">{failure}</StudioAlert> : undefined}
      onOpen={view => navigate(viewPath(view))}
      rowActions={{ getLabel: view => view.name, getItems: view => [
        { id: "open", label: "Open", onSelect: () => navigate(viewPath(view)) },
        ...(view.canEdit ? [{ id: "edit", label: "Edit", onSelect: () => setEditing(view) }] : []),
        ...(view.canDelete ? [{ id: "delete", label: "Delete", destructive: true, onSelect: () => void deleteView(view) }] : [])
      ] }}
      empty={{ icon: <Bookmark size={20} />, description: "Filter the workflow definitions list and choose Save view." }}
      columns={[
        { id: "name", header: "Name", render: view => <StudioLink className="studio-row-link" href={viewPath(view)} navigateToStudioPath={navigate}>{view.name}</StudioLink> },
        { id: "visibility", header: "Visible to", kind: "status", render: view => view.shared ? "Everyone in this tenant" : "Only you" }
      ]} />
    {editing ? <EditViewDialog context={context} view={editing} canShare={pages[0]?.permissions?.canShareViews === true}
      onClose={() => setEditing(null)} onSaved={() => { setEditing(null); void views.onRefresh(); }} /> : null}
  </>;
}

function EditViewDialog({ context, view, canShare, onClose, onSaved }: {
  context: StudioEndpointContext; view: WorkflowLibraryView; canShare: boolean; onClose(): void; onSaved(): void;
}) {
  const nameRef = useRef<HTMLInputElement>(null);
  const [name, setName] = useState(view.name);
  const [shared, setShared] = useState(view.shared);
  const [saving, setSaving] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const canSave = !saving && name.trim() !== "";

  const save = async () => {
    setSaving(true); setError(null);
    try {
      await saveWorkflowView(context, { name: name.trim(), query: view.query, shared, columns: view.columns, revision: view.revision }, view.id);
      onSaved();
    } catch (caught) { setError(`The view could not be saved. ${reason(caught)}`); setSaving(false); }
  };

  return <StudioDialog open title="Edit saved view" onClose={onClose} initialFocusRef={nameRef} dismissDisabled={saving} dismissOnOutsideClick={false}
    onSubmit={event => { event.preventDefault(); if (canSave) void save(); }}
    footer={<StudioDialogFooter onCancel={onClose} cancelDisabled={saving} confirmLabel="Save" confirmDisabled={!canSave} />}>
    <StudioField label="Name">
      <input ref={nameRef} required maxLength={200} value={name} disabled={saving} onChange={event => setName(event.target.value)} />
    </StudioField>
    <StudioCheckboxField label={canShare ? "Share with everyone in this tenant" : "Share with everyone in this tenant (you don't have permission)"}
      checked={shared} disabled={saving || !canShare} onChange={setShared} />
    {error ? <StudioAlert tone="danger">{error}</StudioAlert> : null}
  </StudioDialog>;
}
