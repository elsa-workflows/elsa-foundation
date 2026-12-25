import { useRef, useState } from "react";
import type { ElsaStudioModuleApi } from "@elsa-workflows/studio-sdk";
import { StudioAlert, StudioDialog, StudioDialogFooter, StudioField } from "@elsa-workflows/studio-ui";
import { basicProvider, formDefinition, isConflict, message, saveFormDraft, statusOf } from "./taskApi";

const suggestId = (name: string) => name.toLowerCase().replace(/[^\p{L}\p{N}]+/gu, "-").replace(/^-|-$/g, "");

const taken = { field: "id" as const, message: "Another form uses this ID, or a deleted form did. Choose another." };

/** Creates an empty draft on the server, so that the editor always works on a saved form with its own address. */
export function NewFormDialog({ api, onCreated, onCancel }: { api: ElsaStudioModuleApi; onCreated(id: string): void; onCancel(): void }) {
  const nameInput = useRef<HTMLInputElement>(null);
  const [name, setName] = useState("");
  const [chosenId, setChosenId] = useState<string | null>(null);
  const [description, setDescription] = useState("");
  const [creating, setCreating] = useState(false);
  const [error, setError] = useState<{ message: string; field?: "id" } | null>(null);
  const id = chosenId ?? suggestId(name);

  const create = async () => {
    setCreating(true);
    setError(null);
    try {
      const formId = id.trim();
      // The server accepts a first draft of a published form, and would give this one the empty draft.
      const exists = await formDefinition(api, formId).then(() => true, cause => { if (statusOf(cause) === 404) return false; throw cause; });
      if (exists) { setError(taken); setCreating(false); return; }
      await saveFormDraft(api, formId, { id: formId, version: "1", name: name.trim(), ...(description.trim() ? { description: description.trim() } : {}), provider: basicProvider, fields: [] }, 0);
      onCreated(formId);
    } catch (cause) {
      setError(isConflict(cause) ? taken : { message: message(cause) });
      setCreating(false);
    }
  };
  return <StudioDialog open title="New form" dismissDisabled={creating} onClose={onCancel} initialFocusRef={nameInput}
    onSubmit={event => { event.preventDefault(); if (name.trim() && id.trim() && !creating) void create(); }}
    footer={<StudioDialogFooter onCancel={onCancel} confirmLabel={creating ? "Creating…" : "Create"} cancelDisabled={creating} confirmDisabled={!name.trim() || !id.trim() || creating} />}>
    {error && !error.field ? <StudioAlert tone="danger">{error.message}</StudioAlert> : null}
    <StudioField label="Name"><input ref={nameInput} value={name} onChange={event => { setName(event.target.value); setError(null); }} required maxLength={256} /></StudioField>
    <StudioField label="Form ID" description="Workflows refer to the form by this ID. It cannot change later." error={error?.field ? error.message : name.trim() && !id.trim() ? "Enter an ID." : undefined}>
      <input value={id} onChange={event => { setChosenId(event.target.value); setError(null); }} required maxLength={256} />
    </StudioField>
    <StudioField label="Description"><textarea value={description} onChange={event => setDescription(event.target.value)} maxLength={2000} /></StudioField>
  </StudioDialog>;
}
