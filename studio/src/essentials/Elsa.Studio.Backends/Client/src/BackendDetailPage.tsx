import React, { useEffect, useRef, useState, useSyncExternalStore } from "react";
import { qualifyStudioBackendPath, useStudioUnsavedChanges, useStudioWorkspaceTab, type StudioApiCapabilityDocument, type StudioBackendProfile, type StudioNotificationApi } from "@elsa-workflows/studio-sdk";
import { StatusChip, StudioAlert, StudioButton, StudioDetailPage, StudioFactList, StudioPageSection, StudioShellBreadcrumbs, StudioTableContainer } from "@elsa-workflows/studio-ui";
import { BackendFields, isValidBackend, type BackendValues } from "./BackendFields";
import { backendsPath, backendStatus, managedBy } from "./backendPresentation";
import { connectionError, type BackendConnections } from "./connections";

type Navigate = (path: string) => void;

function BackendBreadcrumbs({ current, navigate }: { current: string; navigate: Navigate }) {
  return <StudioShellBreadcrumbs items={[{ href: backendsPath, label: "Backends" }]} current={current} renderLink={item => {
    const href = qualifyStudioBackendPath(item.href);
    return <a href={href} onClick={event => {
      if (event.button !== 0 || event.metaKey || event.ctrlKey || event.shiftKey || event.altKey) return;
      event.preventDefault();
      navigate(href);
    }}>{item.label}</a>;
  }} />;
}

export function UnavailableBackendPage({ navigate, error, loading, onRefresh }: {
  navigate: Navigate;
  /** Set when the user's backends could not be loaded, so this one may well exist. */
  error: string | null;
  loading: boolean;
  onRefresh(): Promise<void>;
}) {
  return <StudioDetailPage title="Backend" subject="backend" error={error ?? "It was deleted, or it belongs to someone else."} loading={loading} onRefresh={onRefresh}
    breadcrumbs={<BackendBreadcrumbs current="Unavailable backend" navigate={navigate} />} />;
}

export function BackendDetailPage({ connections, profile, navigate, notifications, featureManagementAvailable, onDeleted }: {
  connections: BackendConnections;
  profile: StudioBackendProfile;
  navigate: Navigate;
  /** Called on the page that holds this one: without its profile, this page is already gone. */
  onDeleted(): void;
  notifications?: StudioNotificationApi;
  featureManagementAvailable: boolean;
}) {
  const snapshot = useSyncExternalStore(connections.subscribe, connections.getSnapshot);
  const workspaceTab = useStudioWorkspaceTab();
  const mounted = useRef(true);
  useEffect(() => { mounted.current = true; return () => { mounted.current = false; }; }, []);

  const saved: BackendValues = { name: profile.name, baseUrl: profile.baseUrl, environment: profile.environment, authenticationProfile: profile.authenticationProfile ?? "" };
  const [edits, setEdits] = useState<Partial<BackendValues>>({});
  const values = { ...saved, ...edits };
  const changes = Object.fromEntries(Object.entries(values).filter(([key, value]) => value !== saved[key as keyof BackendValues])) as Partial<BackendValues>;
  const dirty = Object.keys(changes).length > 0;
  const [busy, setBusy] = useState<"save" | "test" | "delete" | null>(null);
  const [saveError, setSaveError] = useState<string | null>(null);
  const [showInvalid, setShowInvalid] = useState(false);
  const [failure, setFailure] = useState<string | null>(null);
  const [testedCapabilities, setTestedCapabilities] = useState<StudioApiCapabilityDocument | null>(null);
  useStudioUnsavedChanges({ dirty, saving: busy === "save", dialogs: connections.dialogs, subject: "backend" });

  const active = snapshot.active?.profile.id === profile.id ? snapshot.active : null;
  const status = backendStatus(snapshot, profile);
  const capabilities = active ? active.capabilities : testedCapabilities;
  const editable = profile.source === "personal" && connections.canChangePersonal;

  async function save() {
    if (!isValidBackend(values)) { setShowInvalid(true); return; }
    setBusy("save");
    setSaveError(null);
    try {
      await connections.change(profile.id, changes);
      discard();
      setTestedCapabilities(null);
      notifications?.notify({ level: "success", title: "Backend saved." });
    } catch (cause) { setSaveError(`The backend could not be saved. ${(cause as Error).message}`); }
    finally { setBusy(null); }
  }

  function discard() {
    setEdits({});
    setSaveError(null);
    setShowInvalid(false);
  }

  async function connect() {
    setFailure(null);
    await connections.connect(profile.id);
  }

  async function test() {
    setBusy("test");
    setFailure(null);
    try {
      setTestedCapabilities(await connections.inspect(profile.id));
      notifications?.notify({ level: "success", title: `“${profile.name}” can be reached.` });
    } catch (cause) {
      setTestedCapabilities(null);
      setFailure(`The connection test failed. ${connectionError(cause)}`);
    } finally { setBusy(null); }
  }

  async function remove() {
    setBusy("delete");
    setFailure(null);
    try {
      const confirmed = await connections.dialogs.confirm({
        title: "Delete backend?", message: `Studio forgets “${profile.name}”. The backend itself and its data stay as they are.`, confirmLabel: "Delete", tone: "danger"
      });
      const latest = connections.getSnapshot();
      if (!confirmed || !mounted.current || workspaceTab?.isActive() === false || !latest.profiles.includes(profile) || latest.active?.profile.id === profile.id) return;
      await connections.remove(profile.id);
      notifications?.notify({ level: "success", title: `Backend “${profile.name}” deleted.` });
      onDeleted();
    } catch (cause) { setFailure(`The backend could not be deleted. ${(cause as Error).message}`); }
    finally { setBusy(null); }
  }

  const blocked = busy !== null || snapshot.busy;
  /** Keeps a button focusable while it can't be used, so that the focus isn't lost once the action ends. */
  const action = (run: () => Promise<void>, unavailable = blocked) => ({ "aria-disabled": unavailable, onClick: () => { if (!unavailable) void run(); } });
  return <StudioDetailPage title={profile.name} subject="backend" status={<StatusChip tone={status.tone}>{status.label}</StatusChip>}
    breadcrumbs={<BackendBreadcrumbs current={profile.name} navigate={navigate} />}
    actions={<>
      {editable && !active ? <StudioButton variant="danger" {...action(remove)}>Delete</StudioButton> : null}
      <StudioButton {...action(test, blocked || dirty)}>{busy === "test" ? "Testing…" : "Test connection"}</StudioButton>
      {status.connected ? null : <StudioButton variant="primary" {...action(connect)}>Connect</StudioButton>}
    </>}
    notice={failure ? <StudioAlert tone="danger">{failure}</StudioAlert> : null}
    save={editable ? {
      dirty, saving: busy === "save", error: saveError, onSave: save, onDiscard: discard
    } : undefined}>
    <StudioPageSection title="Connection" description={profile.source === "personal" ? "Only you see this backend. Studio never stores its sign-in details here." : "This backend is set in the configuration of your Studio host."}>
      {editable
        ? <BackendFields values={values} onChange={setEdits} showInvalid={showInvalid} addressLocked={active !== null} authenticationProfiles={connections.authenticationProfiles} />
        : <StudioFactList>
          <div><dt>Address</dt><dd>{profile.baseUrl}</dd></div>
          <div><dt>Environment</dt><dd>{profile.environment}</dd></div>
          <div><dt>Managed by</dt><dd>{managedBy(profile)}</dd></div>
        </StudioFactList>}
    </StudioPageSection>
    <StudioPageSection title="Capabilities" description="What this backend offers to Studio."
      actions={active && featureManagementAvailable ? <StudioButton onClick={() => navigate("/features?target=server")}>Manage features</StudioButton> : null}>
      <BackendCapabilities capabilities={capabilities} missing={active?.discoveryError ?? "Test the connection to see them."} />
    </StudioPageSection>
  </StudioDetailPage>;
}

function BackendCapabilities({ capabilities, missing }: { capabilities: StudioApiCapabilityDocument | null; missing: string }) {
  if (!capabilities) return <p className="backend-note">{missing}</p>;
  if (!capabilities.capabilities.length) return <p className="backend-note">This backend offers no capabilities.</p>;
  return <StudioTableContainer role="region" aria-label="Capabilities table" tabIndex={0}>
    <table className="studio-table">
      <thead><tr><th scope="col">Capability</th><th scope="col">Version</th><th scope="col">Status</th></tr></thead>
      <tbody>{capabilities.capabilities.map(capability => <tr key={capability.id}>
        <td className="backend-capability">{capability.id}{capability.reason ? <small>{capability.reason}</small> : null}</td>
        <td>{capability.contractVersion}</td>
        <td><StatusChip tone={capability.status === "dormant" ? "neutral" : "success"}>{capability.status === "dormant" ? "Not available yet" : "Available"}</StatusChip></td>
      </tr>)}</tbody>
    </table>
  </StudioTableContainer>;
}
