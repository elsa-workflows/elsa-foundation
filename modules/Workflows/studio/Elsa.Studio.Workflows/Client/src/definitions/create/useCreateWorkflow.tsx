import { useCallback, useEffect, useMemo, useRef, useState, type ReactNode } from "react";
import { useQuery } from "@tanstack/react-query";
import { lazyComponent, preloadWhenIdle, useStudioWorkspaceWhenActive, type StudioEndpointContext, type StudioAssistantRegistry } from "@elsa-workflows/studio-sdk";
import type { CreateWorkflowDraft } from "../../editor/editorTypes";
import { LazyDialog } from "../../shared/LazyDialog";
import { useAiAction } from "../../shared/editorListHelpers";
import type { WorkflowTemplate } from "../../templates/workflowTemplates";
import { useHiddenStarters } from "../../templates/hiddenStarters";
import { useWorkflowPageAssistant } from "../../assistant/useWorkflowLibraryAssistant";
import { applyCreateDialogPrefill, createDialogAttachment, createDialogKind } from "../../assistant/workflowLibraryAssistant";
import type { WorkflowAssistantController } from "../../assistant/workflowAssistant";
import { createDefinition } from "../../workflow-model/workflowDesignApi";
import type { ActivityCatalogItem } from "../../workflow-model/workflowTypes";

const CreateWorkflowDialog = lazyComponent(() => import("./CreateWorkflowDialog").then(module => ({ default: module.CreateWorkflowDialog })));
const noActivities: ActivityCatalogItem[] = [];

/** The New workflow dialog. A workflow is created in the given folder and then opened. */
export function useCreateWorkflow({ context, ai, assistant, folderId, onOpen }: {
  context: StudioEndpointContext;
  ai: StudioAssistantRegistry;
  assistant?: WorkflowAssistantController;
  folderId: string | null;
  onOpen(definitionId: string): void;
}): { open(): void; dialog: ReactNode } {
  const [draft, setDraft] = useState<CreateWorkflowDraft | null>(null);
  const [creating, setCreating] = useState(false);
  const [error, setError] = useState("");
  // Null until the open dialog has read the templates it offers; its context is disclosed only then.
  const [templates, setTemplates] = useState<WorkflowTemplate[] | null>(null);
  // The new workflow opens in this screen's workspace tab, so it waits while that tab is in the background.
  const whenActive = useStudioWorkspaceWhenActive();
  const isOpen = draft !== null;
  useEffect(() => preloadWhenIdle(CreateWorkflowDialog), []);
  const catalog = useQuery({
    queryKey: ["workflow-create-activities", context.baseUrl], enabled: isOpen, staleTime: 0, retry: false,
    queryFn: async () => {
      const { listActivities } = await import("../../activity-definitions/activityDesignApi");
      return (await listActivities(context)).activities ?? noActivities;
    }
  });
  const activities = catalog.data ?? noActivities;
  const { hidden: hiddenStarters } = useHiddenStarters(context, isOpen);

  const open = useCallback(() => { setError(""); setDraft({ name: "", description: "", rootActivityVersionId: null }); }, []);
  useEffect(() => { if (!isOpen) setTemplates(null); }, [isOpen]);

  const submitting = useRef(false);
  const submit = async () => {
    if (!draft || submitting.current) return;
    submitting.current = true;
    setCreating(true);
    setError("");
    try {
      const { getCreateInitialDocument } = await import("./createWorkflowInitialDocument");
      const { definition } = await createDefinition(context, {
        name: draft.name.trim(), description: draft.description.trim() || null, ...getCreateInitialDocument(draft, activities), ...(folderId ? { folderId } : {})
      });
      setDraft(null);
      whenActive(() => onOpen(definition.id));
    } catch (caught) { setError(caught instanceof Error ? caught.message : String(caught)); }
    finally { submitting.current = false; setCreating(false); }
  };

  const offered = useMemo(() => (templates ?? []).map(({ id, name, description, revision, content }) => ({ id, name, description, revision, content })), [templates]);
  // The assistant can fill in the open dialog. Create stays the user's action.
  useWorkflowPageAssistant<CreateWorkflowDraft | null>({
    controller: assistant, clientId: ai.clientId, kind: createDialogKind, toolId: "workflow_create_dialog_prefill", resultType: "workflows.create-dialog-prefill",
    describe: "Filled in the open New workflow dialog; create the workflow with its Create action.",
    build: (value, client) => value && templates !== null ? createDialogAttachment(value, offered, client) : null,
    apply: change => draft ? applyCreateDialogPrefill(draft, change, offered, activities) : null,
    current: () => draft,
    restore: setDraft
  });

  const suggestMetadataAction = useAiAction(ai, "assistant.workflows.suggest-create-metadata");

  return {
    open,
    dialog: draft ? <LazyDialog label="new workflow dialog">
      <CreateWorkflowDialog context={context} draft={draft} catalog={activities} hiddenStarters={hiddenStarters}
        catalogState={catalog.data ? "ready" : catalog.isFetching ? "loading" : "failed"} catalogError={catalog.error?.message}
        creating={creating} submitError={error} ai={ai} suggestMetadataAction={suggestMetadataAction}
        onChange={setDraft} onClose={() => setDraft(null)} onTemplates={setTemplates} onRetryCatalog={() => void catalog.refetch()} onSubmit={() => void submit()} />
    </LazyDialog> : null
  };
}
