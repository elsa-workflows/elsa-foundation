import type { WorkflowEditorDocumentAdapter } from "./WorkflowEditorDocumentAdapter";
import React, { useCallback, useEffect, useRef, useState } from "react";
import type { StudioEndpointContext } from "@elsa-workflows/studio-sdk";
import type { WorkflowDefinitionDetails } from "../workflow-model/workflowTypes";
import { updateDefinitionMetadata } from "../workflow-model/workflowDesignApi";

interface DefinitionMetadataParams {
  context: StudioEndpointContext;
  documentAdapter?: WorkflowEditorDocumentAdapter;
  details: WorkflowDefinitionDetails | null;
  setDetails: React.Dispatch<React.SetStateAction<WorkflowDefinitionDetails | null>>;
}

// Name/description live on the definition, not on draft state, so they persist through a dedicated
// (debounced) metadata call rather than the draft autosave. The edit is reflected optimistically; a
// failed save keeps the typed value and is reported as `metadataFailed` until a later one succeeds.
export function useDefinitionMetadata({ context, documentAdapter, details, setDetails }: DefinitionMetadataParams) {
  const [metadataFailed, setMetadataFailed] = useState(false);
  const [metadataUnsaved, setMetadataUnsaved] = useState(false);
  const detailsRef = useRef<WorkflowDefinitionDetails | null>(null);
  const metaSaveTimeoutRef = useRef<number | null>(null);
  const pendingMetaRef = useRef<{ name?: string; description?: string }>({});
  useEffect(() => { detailsRef.current = details; }, [details]);

  // Sends any pending name/description edit now, for the debounce timer, the toolbar Save and an author who leaves.
  // Both fields are always sent, the pending patch over the current definition, so a name-only edit can't drop the
  // description regardless of whether the backend does a partial or full-replace update.
  const inFlightRef = useRef<Promise<boolean> | null>(null);
  const flushDefinitionMeta = useCallback(async (): Promise<boolean> => {
    if (metaSaveTimeoutRef.current !== null) {
      window.clearTimeout(metaSaveTimeoutRef.current);
      metaSaveTimeoutRef.current = null;
    }
    if (inFlightRef.current && !await inFlightRef.current) return false;
    const body = pendingMetaRef.current;
    const definition = detailsRef.current?.definition;
    if (!definition || (body.name === undefined && body.description === undefined)) return true;
    const request = (documentAdapter?.metadata ?? updateDefinitionMetadata)(context, definition.id, {
      name: body.name ?? definition.name,
      description: body.description ?? definition.description ?? null
    }).then(saved => {
      if (pendingMetaRef.current === body) { pendingMetaRef.current = {}; setMetadataUnsaved(false); }
      setDetails(prev => prev && prev.definition.id === saved.definition.id
        ? { ...prev, definition: { ...saved.definition, ...pendingMetaRef.current } } : prev);
      setMetadataFailed(false);
      return true;
    }).catch(() => { setMetadataFailed(true); return false; });
    inFlightRef.current = request;
    const saved = await request;
    if (inFlightRef.current === request) inFlightRef.current = null;
    return saved;
  }, [context, documentAdapter, setDetails]);

  const hasPendingDefinitionMeta = useCallback(() => Object.keys(pendingMetaRef.current).length > 0, []);

  const scheduleSave = useCallback(() => {
    if (metaSaveTimeoutRef.current !== null) window.clearTimeout(metaSaveTimeoutRef.current);
    metaSaveTimeoutRef.current = window.setTimeout(() => { void flushDefinitionMeta(); }, 800);
  }, [flushDefinitionMeta]);

  const updateDefinitionMeta = useCallback((patch: { name?: string; description?: string }) => {
    setDetails(current => current ? { ...current, definition: { ...current.definition, ...patch } } : current);
    pendingMetaRef.current = { ...pendingMetaRef.current, ...patch };
    setMetadataUnsaved(true);
    scheduleSave();
  }, [scheduleSave, setDetails]);

  // Leaving the editor saves what is pending or asks (useWorkflowUnsavedChanges), and after that nothing may be written.
  // A workspace tab in the background also ends its effects, so the save goes on when the tab returns.
  useEffect(() => {
    if (hasPendingDefinitionMeta()) scheduleSave();
    return () => { if (metaSaveTimeoutRef.current !== null) window.clearTimeout(metaSaveTimeoutRef.current); };
  }, [hasPendingDefinitionMeta, scheduleSave]);

  return { updateDefinitionMeta, flushDefinitionMeta, hasPendingDefinitionMeta, metadataUnsaved, metadataFailed };
}
