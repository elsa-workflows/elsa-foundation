import { StatusChip, StudioAlert, StudioCollectionPage, StudioTimestamp } from "@elsa-workflows/studio-ui";
import { lazyComponent, preloadWhenIdle, useMay, useStudioListError, type ElsaStudioModuleApi } from "@elsa-workflows/studio-sdk";
import { useQuery, useQueryClient } from "@tanstack/react-query";
import React, { Suspense, useEffect, useMemo, useRef, useState } from "react";
import type { ComponentProps } from "react";
import { LayoutTemplate } from "lucide-react";
import { listActivities } from "../activity-definitions/activityDesignApi";
import { LazyDialog } from "../shared/LazyDialog";
import { createDefinition } from "../workflow-model/workflowDesignApi";
import type { ActivityCatalogItem } from "../workflow-model/workflowTypes";
import { deleteWorkflowTemplate, listWorkflowTemplates, saveWorkflowTemplate, templateAvailabilityReason, type WorkflowTemplate } from "./workflowTemplates";
import { getCreateInitialState } from "../definitions/create/createWorkflowInitialDocument";
import { getStarterAvailabilityReason, workflowStarters, type WorkflowStarter } from "../definitions/create/workflowStarters";
import { useHiddenStarters } from "./hiddenStarters";
import type { CreateWorkflowDraft } from "../editor/editorTypes";
import { createTemplateDocumentAdapter } from "./templateDocumentAdapter";
import { getDialogs } from "../shared/dialogs";
import { applyCreateDialogPrefill, createDialogAttachment, createDialogKind, templateListAttachment, templateListKind } from "../assistant/workflowLibraryAssistant";
import { useWorkflowPageAssistant } from "../assistant/useWorkflowLibraryAssistant";
import { StudioLink } from "../shared/StudioLink";
import { workflowPermissions } from "../shared/workflowPermissions";
import { WorkflowLazyBoundary } from "../shared/WorkflowLazyBoundary";

const WorkflowEditor = lazyComponent(() => import("../editor/WorkflowEditor").then(module => ({ default: module.WorkflowEditor })));
const CreateWorkflowDialog = lazyComponent(() => import("../definitions/create/CreateWorkflowDialog").then(module => ({ default: module.CreateWorkflowDialog })));
type EditorProps = ComponentProps<typeof import("../editor/WorkflowEditor")["WorkflowEditor"]>;
type Props = Pick<EditorProps, "context" | "ai" | "assistant" | "propertyEditors" | "expressionEditors" | "runInputEditors" | "testStimulusEditors" | "workflowDesignerPanels" | "storageScope"> & { navigate(path: string): void };

function TemplateDesigner({ id, onBack, ...props }: Props & { id: string; onBack(): void }) {
  const adapter = useMemo(createTemplateDocumentAdapter, []);
  return <WorkflowEditor {...props} definitionId={id} documentAdapter={adapter} onBack={onBack} />;
}

const nothingLoaded = { templates: [] as WorkflowTemplate[], catalog: [] as ActivityCatalogItem[] };
const templatePath = (id: string) => `/workflows/templates?template=${encodeURIComponent(id)}`;

export function WorkflowTemplatesPage(props: Props) {
  const { context, ai, navigate } = props;
  const mayManage = useMay()(workflowPermissions.manage);
  const [busy, setBusy] = useState(false), [error, setError] = useState(""), [search, setSearch] = useState("");
  const [templateId, setTemplateId] = useState(() => new URLSearchParams(window.location.search).get("template"));
  const [dialog, setDialog] = useState<{ kind: "template" | "workflow"; draft: CreateWorkflowDraft } | null>(null);
  const [view, setView] = useState<"saved" | "built-in">("saved");
  const { hidden: hiddenStarters, canChange: mayHideStarters, setHidden, error: hiddenError, refresh: refreshHidden } = useHiddenStarters(context, !templateId);
  const searchInput = useRef<HTMLInputElement>(null);
  const queryClient = useQueryClient();
  const queryKey = ["workflow-templates", context.baseUrl];
  const library = useQuery({
    queryKey, enabled: !templateId, staleTime: 0, retry: false,
    queryFn: async () => {
      const [templates, activities] = await Promise.all([listWorkflowTemplates(context), listActivities(context)]);
      if (!templates) throw new Error("This backend does not provide workflow templates.");
      return { templates, catalog: activities.activities ?? [] };
    }
  });
  const { denied, message: loadError } = useStudioListError(queryKey, library.error);
  const loaded = denied ? undefined : library.data;
  useEffect(() => preloadWhenIdle(CreateWorkflowDialog, WorkflowEditor), []);
  const { templates, catalog } = loaded ?? nothingLoaded;
  const query = search.trim().toLowerCase();
  const filteredTemplates = useMemo(() => templates.filter(item => matchesSearch(item, query)), [query, templates]);
  // Spec 1193 FR-024: the visible template list as assistant context, by template identity and persisted revision only.
  const listed = useMemo(() => filteredTemplates.map(item => ({ id: item.id, name: item.name, description: item.description, revision: item.revision })), [filteredTemplates]);
  const listGeneration = useRef(globalThis.crypto?.randomUUID?.() ?? `generation-${Date.now()}`);
  useEffect(() => {
    const snapshots = props.assistant?.library?.snapshots;
    if (!snapshots || templateId || !loaded) return;
    const attachment = templateListAttachment(query, null, listed, { clientId: ai.clientId, generationId: listGeneration.current });
    const key = `${templateListKind}:${listGeneration.current}`;
    snapshots.set(key, attachment);
    return () => { if (snapshots.get(key) === attachment) snapshots.delete(key); };
  }, [ai.clientId, loaded, listed, props.assistant, query, templateId]);
  // Spec 1193 FR-023: the open "Use template" dialog's values; a prefill may choose a listed template, and Create stays the user's.
  const dialogTemplates = useMemo(() => templates.map(item => ({ id: item.id, name: item.name, description: item.description, revision: item.revision, content: item.content })), [templates]);
  useWorkflowPageAssistant<CreateWorkflowDraft | null>({
    controller: props.assistant, clientId: ai.clientId, kind: createDialogKind, toolId: "workflow_create_dialog_prefill", resultType: "workflows.create-dialog-prefill",
    describe: "Filled in the open New workflow dialog; create the workflow with its Create action.",
    build: (draft, client) => draft && dialog?.kind === "workflow" ? createDialogAttachment(draft, dialogTemplates, client) : null,
    apply: change => dialog?.kind === "workflow" ? applyCreateDialogPrefill(dialog.draft, change, dialogTemplates, catalog) : null,
    current: () => dialog?.draft ?? null,
    restore: draft => setDialog(current => current && draft ? { ...current, draft } : current)
  });
  useEffect(() => { const sync = () => setTemplateId(new URLSearchParams(window.location.search).get("template")); window.addEventListener("popstate", sync); return () => window.removeEventListener("popstate", sync); }, []);
  const open = (id: string | null) => navigate(id ? templatePath(id) : "/workflows/templates");
  const begin = (kind: "template" | "workflow", template?: WorkflowTemplate) => {
    setError(""); setDialog({ kind, draft: { name: template ? `${template.name}${kind === "template" ? " copy" : ""}` : "", description: template?.description ?? "", rootActivityVersionId: null,
      ...(template ? { templateId: template.id, templateContent: structuredClone(template.content) } : {}) } });
  };
  const beginFromStarter = (starter: WorkflowStarter) => {
    setError(""); setDialog({ kind: "workflow", draft: { name: starter.name, description: starter.description, rootActivityVersionId: null, starter: starter.id } });
  };
  const hideStarters = async (starters: readonly WorkflowStarter[], hide: boolean) => {
    setBusy(true); setError("");
    try { await setHidden(starters.map(starter => starter.id), hide); }
    catch (error) { setError(`The change could not be saved. ${error instanceof Error ? error.message : String(error)}`); }
    finally { setBusy(false); }
  };
  const submit = async () => {
    if (!dialog || busy) return;
    setBusy(true); setError("");
    try {
      const content = dialog.draft.templateContent ?? { state: getCreateInitialState(dialog.draft, catalog)!, layout: [], activityPresentation: [] };
      if (!content.state?.rootActivity) throw new Error("Choose a starting root activity.");
      if (dialog.kind === "workflow") {
        const created = await createDefinition(context, { name: dialog.draft.name.trim(), description: dialog.draft.description,
          initialState: content.state, layout: content.layout, activityPresentation: content.activityPresentation });
        setDialog(null); navigate(`/workflows/definitions?definition=${encodeURIComponent(created.definition.id)}`);
      } else {
        const saved = await saveWorkflowTemplate(context, { name: dialog.draft.name.trim(), description: dialog.draft.description, content });
        setDialog(null); open(saved.id);
      }
    } catch (error) { setError(error instanceof Error ? error.message : String(error)); }
    finally { setBusy(false); }
  };
  const remove = async (template: WorkflowTemplate) => {
    if (!await getDialogs().confirm({ title: "Delete template", message: `Delete template “${template.name}”? Workflows already created from it will remain unchanged.`, confirmLabel: "Delete", tone: "danger" })) return;
    setBusy(true); setError("");
    try {
      await deleteWorkflowTemplate(context, template);
      // The refresh can fail, and must not leave the deleted template on screen.
      queryClient.setQueryData<typeof library.data>(queryKey, current => current && { ...current, templates: current.templates.filter(item => item.id !== template.id) });
      await library.refetch();
    }
    catch (error) { setError(`“${template.name}” could not be deleted. ${error instanceof Error ? error.message : String(error)}`); }
    finally { setBusy(false); }
  };
  if (templateId) return (
    <section className="wf-page wf-page--template-workbench">
      <WorkflowLazyBoundary key={`${context.baseUrl}:${templateId}`} label="template designer" recoveryAction={{ label: "Back to templates", onClick: () => open(null) }}>
        <Suspense fallback={<p role="status">Loading template designer…</p>}>
          <TemplateDesigner {...props} id={templateId} onBack={() => open(null)} />
        </Suspense>
      </WorkflowLazyBoundary>
    </section>
  );
  const isHidden = (starter: WorkflowStarter) => hiddenStarters?.has(starter.id) === true;
  const page = {
    title: "Workflow templates",
    description: "Starting points for new workflows. A workflow made from a template is an independent copy.",
    resource: { singular: "template", plural: "templates" },
    loading: library.isFetching, error: loadError, onRefresh: async () => { await library.refetch(); },
    create: mayManage ? { onCreate: () => begin("template"), disabled: !loaded } : undefined,
    search: { value: search, onChange: (next: string) => { setSearch(next); setError(""); }, inputRef: searchInput },
    views: mayManage ? { value: view, onChange: (id: string) => { setView(id === "built-in" ? "built-in" : "saved"); setError(""); },
      options: [{ id: "saved", label: "Your templates" }, { id: "built-in", label: "Built-in" }] } : undefined,
    notice: error && !dialog ? <StudioAlert tone="danger" dismiss={{ label: "Dismiss error", onDismiss: () => { setError(""); searchInput.current?.focus(); } }}>{error}</StudioAlert> : null
  };
  return <>
    {view === "built-in" ? <StudioCollectionPage {...page} loading={library.isFetching || !hiddenStarters}
      error={loadError ?? hiddenError?.message} onRefresh={async () => { await Promise.all([library.refetch(), refreshHidden()]); }}
      items={loaded && hiddenStarters && !hiddenError ? workflowStarters.filter(starter => matchesSearch(starter, query)) : []} getKey={starter => starter.id}
      manageItems={mayHideStarters ? [
        { id: "hide-all", label: "Hide all for everyone", disabled: busy || workflowStarters.every(isHidden), onSelect: () => void hideStarters(workflowStarters, true) },
        { id: "show-all", label: "Show all for everyone", disabled: busy || !workflowStarters.some(isHidden), onSelect: () => void hideStarters(workflowStarters, false) }
      ] : undefined}
      rowActions={{ getLabel: starter => starter.name, getItems: starter => {
        const reason = getStarterAvailabilityReason(starter, catalog);
        return [
          { id: "use", label: "New workflow from template", disabled: busy || !!reason, title: reason, onSelect: () => beginFromStarter(starter) },
          ...(mayHideStarters ? [{ id: "hide", label: isHidden(starter) ? "Show for everyone" : "Hide for everyone", disabled: busy,
            onSelect: () => void hideStarters([starter], !isHidden(starter)) }] : [])
        ];
      } }}
      empty={{ icon: <LayoutTemplate size={20} />, description: "This version of Elsa has no built-in templates." }}
      columns={[
        { id: "name", header: "Name", detail: starter => getStarterAvailabilityReason(starter, catalog), render: starter => starter.name },
        { id: "description", header: "Description", priority: "low", render: starter => starter.description },
        { id: "status", header: "Status", kind: "status", render: starter => isHidden(starter) ? <StatusChip tone="neutral">Hidden</StatusChip>
          : getStarterAvailabilityReason(starter, catalog) ? <StatusChip tone="warning">Unavailable</StatusChip> : <StatusChip tone="success">Ready</StatusChip> }
      ]} /> : <StudioCollectionPage {...page} items={filteredTemplates} getKey={template => template.id}
      onOpen={template => open(template.id)}
      rowActions={mayManage ? { getLabel: template => template.name, getItems: template => {
        const reason = templateAvailabilityReason(template, catalog);
        // Both copy the listed content, which is old until the refresh after an edit succeeds.
        const outdated = library.isFetching || library.isError;
        return [
          { id: "use", label: "New workflow from template", disabled: busy || outdated || !!reason, title: reason, onSelect: () => begin("workflow", template) },
          { id: "copy", label: "Copy", disabled: busy || outdated, onSelect: () => begin("template", template) },
          { id: "delete", label: "Delete", destructive: true, disabled: busy, onSelect: () => void remove(template) }
        ];
      } } : undefined}
      empty={{ icon: <LayoutTemplate size={20} />, description: mayManage ? "Create a template to reuse a workflow as a starting point." : "Creating a template requires workflow design access." }}
      columns={[
        { id: "name", header: "Name", detail: template => templateAvailabilityReason(template, catalog),
          render: template => <StudioLink className="studio-row-link" href={templatePath(template.id)} navigateToStudioPath={() => open(template.id)}>{template.name}</StudioLink> },
        { id: "description", header: "Description", priority: "low", render: template => template.description },
        { id: "status", header: "Status", kind: "status", render: template => templateAvailabilityReason(template, catalog)
          ? <StatusChip tone="warning">Unavailable</StatusChip> : <StatusChip tone="success">Ready</StatusChip> },
        { id: "modified", header: "Modified", priority: "low", render: template => <StudioTimestamp value={template.lastModifiedAt} format="short" /> }
      ]} />}
    {dialog ? <LazyDialog label="template dialog"><CreateWorkflowDialog context={context} title={dialog.kind === "template" ? "New template" : "New workflow"} draft={dialog.draft} catalog={catalog} hiddenStarters={hiddenStarters} creating={busy} submitError={error} ai={ai} onChange={draft => setDialog({ ...dialog, draft })} onClose={() => setDialog(null)} onSubmit={() => void submit()} /></LazyDialog> : null}
  </>;
}

export function WorkflowTemplatesRoute({ api, navigate, assistant, storageScope }: { api: ElsaStudioModuleApi; navigate(path: string): void; assistant?: Props["assistant"]; storageScope?: Props["storageScope"] }) {
  return <WorkflowTemplatesPage key={`${api.backend.baseUrl}:${api.runtime.identity?.tenantId}:${api.runtime.identity?.subject}`} context={api.backend} ai={api.assistant} assistant={assistant} propertyEditors={api.propertyEditors.list()} expressionEditors={api.expressionEditors.list()}
    runInputEditors={api.workflowRunInputEditors?.list() ?? []} testStimulusEditors={api.workflowTestStimulusEditors?.list() ?? []}
    workflowDesignerPanels={api.workflowDesigner.panels.list()} navigate={navigate} storageScope={storageScope} />;
}

function matchesSearch(item: { name: string; description?: string | null }, query: string) {
  return `${item.name} ${item.description ?? ""}`.toLowerCase().includes(query);
}
