import React, { useRef, useState } from "react";
import { StudioAlert, StudioDialog, StudioDialogFooter } from "@elsa-workflows/studio-ui";
import { useStudioUnsavedChanges, type StudioNotificationApi } from "@elsa-workflows/studio-sdk";
import { BackendFields, isValidBackend, type BackendValues } from "./BackendFields";
import { backendConnectionNonce, type BackendConnections } from "./connections";

const emptyValues: BackendValues = { name: "", baseUrl: "", environment: "Development", authenticationProfile: "" };

export function BackendCreateDialog({ connections, notifications, onClose }: {
  connections: BackendConnections;
  notifications?: StudioNotificationApi;
  onClose(): void;
}) {
  const [values, setValues] = useState(emptyValues);
  const [saving, setSaving] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [showInvalid, setShowInvalid] = useState(false);
  const nameRef = useRef<HTMLInputElement>(null);
  const endProtection = useStudioUnsavedChanges({
    dirty: Boolean(values.name || values.baseUrl), saving, dialogs: connections.dialogs, subject: "backend"
  });

  async function create(event: React.FormEvent) {
    event.preventDefault();
    if (saving) return;
    if (!isValidBackend(values)) { setShowInvalid(true); return; }
    setSaving(true);
    setError(null);
    try {
      await connections.create({ id: `personal-${backendConnectionNonce()}`, source: "personal", ...values });
      notifications?.notify({ level: "success", title: `Backend “${values.name.trim()}” created.` });
      endProtection();
      onClose();
    } catch (cause) { setError(`The backend could not be created. ${(cause as Error).message}`); }
    finally { setSaving(false); }
  }

  return <StudioDialog open title="New backend" noValidate description="Only you see this backend. Studio asks you to sign in when you connect to it."
    initialFocusRef={nameRef} dismissDisabled={saving} dismissOnOutsideClick={false} onClose={onClose} onSubmit={event => void create(event)}
    footer={<StudioDialogFooter onCancel={onClose} cancelDisabled={saving} confirmLabel={saving ? "Creating…" : "Create"} />}>
    <BackendFields values={values} onChange={setValues} nameRef={nameRef} showInvalid={showInvalid} authenticationProfiles={connections.authenticationProfiles} />
    {error ? <StudioAlert tone="danger">{error}</StudioAlert> : null}
  </StudioDialog>;
}
