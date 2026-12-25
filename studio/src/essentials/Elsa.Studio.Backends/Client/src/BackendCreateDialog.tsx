import React, { useRef, useState } from "react";
import { StudioAlert, StudioDialog, StudioDialogFooter } from "@elsa-workflows/studio-ui";
import { useStudioUnsavedChanges, type StudioNotificationApi } from "@elsa-workflows/studio-sdk";
import { BackendFields, isValidBackend, type BackendValues } from "./BackendFields";
import { backendConnectionNonce, connectionError, type BackendConnections } from "./connections";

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
    if (!isValidBackend(values)) { setShowInvalid(true); return; }
    setSaving(true);
    setError(null);
    try {
      await connections.save({ id: `personal-${backendConnectionNonce()}`, source: "personal", ...values });
      notifications?.notify({ level: "success", title: `Backend “${values.name.trim()}” created.` });
      endProtection();
      onClose();
    } catch (cause) { setError(connectionError(cause)); }
    finally { setSaving(false); }
  }

  return <StudioDialog open title="New backend" noValidate description="Only you see this backend. Studio asks you to sign in when you connect to it."
    initialFocusRef={nameRef} dismissDisabled={saving} dismissOnOutsideClick={false} onClose={onClose} onSubmit={event => void create(event)}
    footer={<StudioDialogFooter onCancel={onClose} cancelDisabled={saving} confirmLabel={saving ? "Creating…" : "Create"} confirmDisabled={saving} />}>
    <fieldset className="backend-create-fields" disabled={saving}>
      <BackendFields values={values} onChange={setValues} nameRef={nameRef} showInvalid={showInvalid} authenticationProfiles={connections.authenticationProfiles} />
    </fieldset>
    {error ? <StudioAlert tone="danger">{error}</StudioAlert> : null}
  </StudioDialog>;
}
