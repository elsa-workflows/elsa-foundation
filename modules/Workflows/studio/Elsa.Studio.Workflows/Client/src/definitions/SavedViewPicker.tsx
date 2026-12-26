import { useEffect, useRef, useState } from "react";
import { useQuery } from "@tanstack/react-query";
import { StudioAlert, StudioButton, StudioCheckboxField, StudioDialog, StudioDialogFooter, StudioField } from "@elsa-workflows/studio-ui";
import { StudioHttpError, type StudioEndpointContext } from "@elsa-workflows/studio-sdk";
import { notifySuccess } from "../shared/notifications";
import { StudioLink } from "../shared/StudioLink";
import { workflowBrowseKey, workflowBrowseLocationFromQuery, workflowBrowseQuery, type WorkflowDefinitionBrowseLocation } from "./workflowDefinitionBrowseLocation";
import { listWorkflowViews, saveWorkflowView, type WorkflowLibraryView } from "./workflowOrganizationApi";

export function useWorkflowViews(context: StudioEndpointContext, enabled: boolean) {
  return useQuery({ queryKey: ["workflow-views-choices", context.baseUrl], enabled, staleTime: 0, retry: false, queryFn: () => listWorkflowViews(context) });
}

/** Applies a saved view to the definitions list, and saves what the list shows as a view. */
export function SavedViewPicker({ context, views, loading, canShare, location, onApply, onSaved, onSaveFailed }: {
  context: StudioEndpointContext;
  views: readonly WorkflowLibraryView[];
  loading: boolean;
  canShare: boolean;
  location: WorkflowDefinitionBrowseLocation;
  onApply(location: WorkflowDefinitionBrowseLocation): void;
  onSaved(view: WorkflowLibraryView): void;
  /** Another session can have changed the view, so that only its new revision can be saved over. */
  onSaveFailed(): void;
}) {
  const [saving, setSaving] = useState(false);
  const applied = views.find(view => view.id === location.viewId);
  const changed = applied && workflowBrowseKey(workflowBrowseLocationFromQuery(applied.query, applied.id, applied.columns)) !== workflowBrowseKey(location);
  return <>
    <StudioField label="Saved view">
      <select value={location.viewId ?? ""} onChange={event => {
        const view = views.find(item => item.id === event.target.value);
        onApply(view ? workflowBrowseLocationFromQuery(view.query, view.id, view.columns) : { ...location, viewId: undefined });
      }}>
        <option value="">None</option>
        {views.map(view => <option key={view.id} value={view.id}>{view.name}{view.shared ? " (shared)" : ""}{view === applied && changed ? " (changed)" : ""}</option>)}
        {location.viewId && !applied ? <option value={location.viewId}>{loading ? "Loading…" : "Unavailable view"}</option> : null}
      </select>
    </StudioField>
    <StudioButton onClick={() => setSaving(true)}>Save view</StudioButton>
    {views.length > 0 ? <StudioLink className="studio-button" data-variant="ghost" href="/workflows/views">Manage views</StudioLink> : null}
    {saving ? <SaveViewDialog context={context} location={location} applied={applied} canShare={canShare} onFailed={onSaveFailed}
      onClose={() => setSaving(false)} onSaved={view => { setSaving(false); notifySuccess(`Saved view ${view.name}`); onSaved(view); }} /> : null}
  </>;
}

function SaveViewDialog({ context, location, applied, canShare, onClose, onFailed, onSaved }: {
  context: StudioEndpointContext; location: WorkflowDefinitionBrowseLocation; applied?: WorkflowLibraryView; canShare: boolean; onClose(): void; onFailed(): void; onSaved(view: WorkflowLibraryView): void;
}) {
  const nameRef = useRef<HTMLInputElement>(null);
  const [name, setName] = useState(applied?.name ?? "");
  const [shared, setShared] = useState(canShare && applied?.shared === true);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  // The button that had the focus was disabled while the view was saved.
  useEffect(() => { if (error) nameRef.current?.focus(); }, [error]);
  const canSave = !busy && name.trim() !== "";
  const save = async (existing?: WorkflowLibraryView) => {
    setBusy(true); setError(null);
    try {
      onSaved(await saveWorkflowView(context, { name: name.trim(), query: workflowBrowseQuery(location), shared, columns: location.columns ?? [], revision: existing?.revision }, existing?.id));
    } catch (caught) {
      setError(existing && caught instanceof StudioHttpError && caught.status === 409 ? "Someone else changed this view. Update it again to replace their version, or save a new view."
        : `The view could not be saved. ${caught instanceof Error ? caught.message : "Check your access and try again."}`);
      setBusy(false);
      onFailed();
    }
  };
  return <StudioDialog open title="Save view" description="Keeps the folder, filters, sorting and columns of the list under a name."
    onClose={onClose} initialFocusRef={nameRef} dismissDisabled={busy} dismissOnOutsideClick={false}
    onSubmit={event => { event.preventDefault(); if (canSave) void save(); }}
    footer={<StudioDialogFooter onCancel={onClose} cancelDisabled={busy} confirmLabel="Save as new view" confirmDisabled={!canSave}
      leading={applied?.canEdit ? <StudioButton disabled={!canSave} onClick={() => void save(applied)}>Update {applied.name}</StudioButton> : undefined} />}>
    <StudioField label="Name">
      <input ref={nameRef} required maxLength={200} value={name} disabled={busy} onChange={event => setName(event.target.value)} />
    </StudioField>
    <StudioCheckboxField label={canShare ? "Share with everyone in this tenant" : "Share with everyone in this tenant (you don't have permission)"}
      checked={shared} disabled={busy || !canShare} onChange={setShared} />
    {error ? <StudioAlert tone="danger">{error}</StudioAlert> : null}
  </StudioDialog>;
}
