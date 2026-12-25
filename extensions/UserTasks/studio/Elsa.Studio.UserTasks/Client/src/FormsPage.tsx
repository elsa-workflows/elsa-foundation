import { useState } from "react";
import { useQuery, useQueryClient, type InfiniteData } from "@tanstack/react-query";
import { FileText } from "lucide-react";
import { isStudioWorkspaceTabClick, openStudioWorkspaceTab, useStudioPagedCollection, useStudioWorkspaceWhenActive, type ElsaStudioModuleApi } from "@elsa-workflows/studio-sdk";
import { StatusChip, StudioAlert, StudioCollectionPage } from "@elsa-workflows/studio-ui";
import { NewFormDialog } from "./NewFormDialog";
import { actor, deleteForm, formDefinitions, message, type FormDefinition } from "./taskApi";
import { formsPath } from "./taskNavigation";
import { currentForm } from "./useFormDraft";

const nameOf = (definition: FormDefinition) => currentForm(definition).name || definition.id;

export function FormsPage({ api, navigate }: { api: ElsaStudioModuleApi; navigate(path: string): void }) {
  const queryKey = ["user-task-forms", api.backend.baseUrl];
  const client = useQueryClient();
  const forms = useStudioPagedCollection(queryKey, cursor => formDefinitions(api, cursor));
  const identity = useQuery({ queryKey: ["user-task-identity", api.backend.baseUrl], queryFn: () => actor(api), staleTime: 0, retry: false });
  const canManage = identity.data?.canManageForms === true;
  const whenActive = useStudioWorkspaceWhenActive();
  const [creating, setCreating] = useState(false);
  const [deletingId, setDeletingId] = useState<string | null>(null);
  const [error, setError] = useState<string | null>(null);

  const remove = async (definition: FormDefinition) => {
    if (!await api.dialogs.confirm({
      title: `Delete “${nameOf(definition)}”?`, message: "Workflows that already use a published version keep it.", confirmLabel: "Delete", tone: "danger"
    })) return;
    setDeletingId(definition.id);
    setError(null);
    try {
      await deleteForm(api, definition.id, definition.revision);
      // The refresh can be slow or fail, and must not leave the deleted form on screen.
      client.setQueryData<InfiniteData<{ items: FormDefinition[] }>>(queryKey, data => data && {
        ...data, pages: data.pages.map(page => ({ ...page, items: page.items.filter(item => item.id !== definition.id) }))
      });
      await forms.onRefresh();
    } catch (cause) {
      setError(`The form could not be deleted. ${message(cause)}`);
    } finally {
      setDeletingId(null);
    }
  };
  const openLink = (event: React.MouseEvent, id: string) => {
    if (isStudioWorkspaceTabClick(event) && openStudioWorkspaceTab(formsPath(id))) { event.preventDefault(); return; }
    if (event.button !== 0 || event.ctrlKey || event.metaKey || event.shiftKey || event.altKey) return;
    event.preventDefault();
    navigate(formsPath(id));
  };

  return <>
    <StudioCollectionPage title="Task forms" description="Design a form once and use it in many workflows." resource={{ singular: "form", plural: "forms" }}
      {...forms} getKey={definition => definition.id} onOpen={definition => navigate(formsPath(definition.id))}
      onRefresh={async () => { setError(null); await Promise.all([forms.onRefresh(), identity.refetch()]); }}
      create={canManage ? { onCreate: () => setCreating(true) } : undefined}
      rowActions={canManage ? { getLabel: nameOf, getItems: definition => [{ id: "delete", label: "Delete", destructive: true, disabled: deletingId === definition.id, onSelect: () => void remove(definition) }] } : undefined}
      notice={error ? <StudioAlert tone="danger" dismiss={{ label: "Dismiss error", onDismiss: () => setError(null) }}>{error}</StudioAlert> : null}
      empty={{ icon: <FileText size={20} />, description: "A form asks the person who handles a task for information." }}
      columns={[
        { id: "name", header: "Name", render: definition => <a className="studio-row-link" href={formsPath(definition.id)} onClick={event => openLink(event, definition.id)}>{nameOf(definition)}</a> },
        { id: "id", header: "Form ID", render: definition => definition.id },
        { id: "version", header: "Live version", kind: "number", render: definition => definition.latestPublished?.form.version ?? "None" },
        { id: "status", header: "Status", kind: "status", render: definition => definition.draft ? <StatusChip>Draft</StatusChip> : <StatusChip tone="success">Published</StatusChip> }
      ]} />
    {creating ? <NewFormDialog api={api} onCancel={() => setCreating(false)} onCreated={id => whenActive(() => navigate(formsPath(id)))} /> : null}
  </>;
}
