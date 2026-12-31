import React, { useId, useState } from "react";
import { formatStudioDate, useMay, useStudioTimeZone, useStudioUnsavedChanges, type StudioDialogApi, type StudioNotificationApi } from "@elsa-workflows/studio-sdk";
import { StatusChip, StudioDetailPage, StudioFactList, StudioPageSection, type StudioDetailPageProps } from "@elsa-workflows/studio-ui";
import { CopySecretNameButton } from "./CopySecretNameButton";
import { ScopeMatchingHint } from "./SecretScopePicker";
import { SecretFormField } from "./SecretFormField";
import { secretPermissions } from "./secretPermissions";
import { statusLabel, statusTone, type SecretDescriptorsResponse, type SecretMetadata } from "./secretTypes";

interface SecretDetailProps extends Pick<StudioDetailPageProps, "breadcrumbs" | "loading" | "error" | "onRefresh"> {
  secret: SecretMetadata;
  descriptors: SecretDescriptorsResponse;
  notifications?: StudioNotificationApi;
  copyScope: object;
  dialogs: Pick<StudioDialogApi, "confirm">;
  onSave(request: { displayName: string; description: string }): Promise<void>;
}

export function SecretDetail({ secret, descriptors, notifications, copyScope, dialogs, onSave, ...page }: SecretDetailProps) {
  useStudioTimeZone();
  const may = useMay();
  const readOnly = !may(secretPermissions.write);
  const savedName = secret.displayName ?? "";
  const savedDescription = secret.description ?? "";
  const [edits, setEdits] = useState<{ displayName?: string; description?: string }>({});
  const displayName = edits.displayName ?? savedName;
  const description = edits.description ?? savedDescription;
  const [saving, setSaving] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const descriptionId = useId();
  const scopeId = useId();
  const scopeHelpId = useId();
  const dirty = displayName.trim() !== savedName.trim() || description.trim() !== savedDescription.trim();
  useStudioUnsavedChanges({ dirty, saving, dialogs, subject: "secret" });
  const store = descriptors.stores.find(item => item.name === secret.storeName);
  const type = descriptors.types.find(item => item.name === secret.typeName);

  async function save() {
    setSaving(true);
    setError(null);
    try {
      await onSave({ displayName: displayName.trim(), description: description.trim() });
      setEdits({});
    }
    catch (failure) { setError(failure instanceof Error ? failure.message : "The secret could not be saved."); }
    finally { setSaving(false); }
  }
  function discard() {
    setEdits({});
    setError(null);
  }

  return <StudioDetailPage {...page} title={secret.displayName || secret.name} subject="secret"
    status={<StatusChip tone={statusTone(secret.status)}>{statusLabel(secret.status)}</StatusChip>}
    save={readOnly ? undefined : { dirty, saving, error, onSave: save, onDiscard: discard }}>
    <StudioPageSection title="Details">
      <SecretFormField label="Display name">
        {attributes => <input {...attributes} readOnly={readOnly} value={displayName} onChange={event => setEdits({ ...edits, displayName: event.target.value })} />}
      </SecretFormField>
      <SecretFormField label="Description" controlId={descriptionId}>
        {attributes => <textarea {...attributes} readOnly={readOnly} value={description} onChange={event => setEdits({ ...edits, description: event.target.value })} rows={3} />}
      </SecretFormField>
      <StudioFactList>
        <div><dt>Technical name</dt><dd><CopySecretNameButton name={secret.name} notifications={notifications} scope={copyScope} /></dd></div>
        <div><dt>Tags</dt><dd>{secret.tags.join(", ") || "None"}</dd></div>
        <div><dt>Created</dt><dd>{formatDate(secret.createdAt)}</dd></div>
        <div><dt>Updated</dt><dd>{formatDate(secret.updatedAt)}</dd></div>
      </StudioFactList>
    </StudioPageSection>
    <StudioPageSection title="Value" description={`The existing value stays hidden.${may(secretPermissions.rotate) ? " Rotate the secret to replace it." : ""}`}>
      <StudioFactList>
        <div><dt>Type</dt><dd>{type?.displayName ?? secret.typeName}</dd></div>
        <div><dt>Current version</dt><dd>{secret.currentVersion ?? "None"}</dd></div>
      </StudioFactList>
    </StudioPageSection>
    <StudioPageSection title="Storage and lifetime">
      <StudioFactList>
        <div><dt>Store</dt><dd>{store?.displayName ?? secret.storeName}</dd></div>
        <div><dt>Expires</dt><dd>{secret.expiresAt ? formatDate(secret.expiresAt) : "Never"}</dd></div>
      </StudioFactList>
      <SecretFormField label="Scope" controlId={scopeId}>
        {attributes => <input {...attributes} value={secret.scope || "No scope"} readOnly aria-describedby={scopeHelpId} />}
      </SecretFormField>
      <ScopeMatchingHint id={scopeHelpId} readOnly concise />
    </StudioPageSection>
  </StudioDetailPage>;
}

function formatDate(value?: string | null) { return value ? formatStudioDate(value) : "-"; }
