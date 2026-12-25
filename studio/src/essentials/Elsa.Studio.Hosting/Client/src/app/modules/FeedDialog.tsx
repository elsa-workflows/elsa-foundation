import React, { useRef, useState } from "react";
import { StudioAlert, StudioCheckboxField, StudioDialog, StudioDialogFooter, StudioField } from "@elsa-workflows/studio-ui";
import { useStudioUnsavedChanges, type ElsaStudioModuleApi } from "@elsa-workflows/studio-sdk";
import { addFeed, describeFailure, updateFeed, type PackageFeed } from "./moduleManagementApi";

/** Creates a feed, or edits the given one. */
export function FeedDialog({ api, feed, onSaved, onClose }: { api: ElsaStudioModuleApi; feed?: PackageFeed; onSaved(feed: PackageFeed): Promise<void>; onClose(): void }) {
  const saved = { name: feed?.name ?? "", address: feed?.serviceIndex || feed?.directoryPath || "", trusted: feed?.trust === "Trusted", all: feed?.includeAll ?? true, patterns: feed?.includePatterns.join("\n") ?? "" };
  const [values, setValues] = useState(saved);
  const [saving, setSaving] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [showInvalid, setShowInvalid] = useState(false);
  const firstRef = useRef<HTMLInputElement>(null);
  const change = (next: Partial<typeof values>) => setValues({ ...values, ...next });
  const endProtection = useStudioUnsavedChanges({ dirty: JSON.stringify(values) !== JSON.stringify(saved), saving, dialogs: api.dialogs, subject: "feed" });

  const patterns = values.patterns.split("\n").map(line => line.trim()).filter(Boolean);
  const missing = { name: !values.name.trim(), address: !values.address.trim(), patterns: !values.all && patterns.length === 0 };
  // Without this check it would be taken for a folder.
  const incomplete = values.address !== saved.address && /^[\w-]+((\.[\w-]+)+|(\.[\w-]+)*:\d+)(\/|$)/.test(values.address.trim());
  const required = (isMissing: boolean, text: string) => ({ errorRole: "alert" as const, error: showInvalid && isMissing ? text : undefined });

  async function save(event: React.FormEvent) {
    event.preventDefault();
    if (saving) return;
    if (missing.name || missing.address || incomplete || missing.patterns) { setShowInvalid(true); return; }
    setSaving(true);
    setError(null);
    const address = values.address.trim();
    const online = /^https?:\/\//i.test(address);
    const next: PackageFeed = {
      name: values.name.trim(), serviceIndex: online ? address : null, directoryPath: online ? null : address, trust: values.trusted ? "Trusted" : "Untrusted",
      includeAll: values.all, includePatterns: values.all ? ["*"] : patterns, directory: feed?.directory ?? { watch: true, debounceWindow: "00:00:01" }
    };
    try {
      await (feed ? updateFeed : addFeed)(api.host.http, next);
      api.notifications?.notify({ level: "success", title: feed ? `Feed “${next.name}” saved.` : `Feed “${next.name}” created.` });
      endProtection();
      onClose();
      await onSaved(next);
    } catch (cause) {
      setError(`The feed could not be ${feed ? "saved" : "created"}. ${describeFailure(cause)}`);
      setSaving(false);
    }
  }

  return <StudioDialog open title={feed ? `Edit ${feed.name}` : "New feed"} noValidate initialFocusRef={firstRef}
    dismissDisabled={saving} dismissOnOutsideClick={false} onClose={onClose} onSubmit={event => void save(event)}
    footer={<StudioDialogFooter onCancel={onClose} cancelDisabled={saving} confirmLabel={feed ? saving ? "Saving…" : "Save" : saving ? "Creating…" : "Create"} />}>
    {feed ? null : <StudioField label="Name (required)" {...required(missing.name, "Enter a name.")}>
      <input ref={firstRef} required value={values.name} onChange={event => change({ name: event.target.value })} />
    </StudioField>}
    <StudioField label="Address (required)" description="The address of a NuGet feed, or the path of a folder on the Studio host." {...required(missing.address || incomplete, missing.address ? "Enter an address or a folder." : "Start an online address with https:// and a folder with its full path.")}>
      {/* Trust belongs to the address it was given for. */}
      <input ref={feed ? firstRef : undefined} required value={values.address} onChange={event => change({ address: event.target.value, trusted: false })} />
    </StudioField>
    <StudioCheckboxField label="Trust this feed. Studio installs packages only from feeds you trust." checked={values.trusted} onChange={trusted => change({ trusted })} />
    <StudioCheckboxField label="Install every package in this feed" checked={values.all} onChange={all => change({ all })} />
    {values.all ? null : <StudioField label="Packages (required)" description="One package ID per line. An asterisk stands for any text, as in Acme.*" {...required(missing.patterns, "Enter at least one package ID.")}>
      <textarea required rows={4} value={values.patterns} onChange={event => change({ patterns: event.target.value })} />
    </StudioField>}
    {error ? <StudioAlert tone="danger">{error}</StudioAlert> : null}
  </StudioDialog>;
}
