import React, { useEffect, useRef, useState, useSyncExternalStore } from "react";
import { ChevronDown, Server } from "lucide-react";
import { useStudioRouteLocation, useStudioWorkspaceTab, type StudioNotificationApi } from "@elsa-workflows/studio-sdk";
import { AnchoredPopover, StatusChip, StudioAlert, StudioButton, StudioCollectionPage } from "@elsa-workflows/studio-ui";
import { BackendCreateDialog } from "./BackendCreateDialog";
import { BackendDetailPage, UnavailableBackendPage } from "./BackendDetailPage";
import { backendPath, backendsPath, backendStatus, managedBy } from "./backendPresentation";
import type { BackendConnections } from "./connections";
import "./backends.css";

export const backendNavigation = {id:"backends",label:"Backends",path:backendsPath,icon:Server,activePathPrefix:backendsPath,placement:"settings" as const,order:20};

export function BackendSwitcher({connections,onNavigate}:{connections:BackendConnections;onNavigate:(path:string)=>void}) {
  const snapshot = useSyncExternalStore(connections.subscribe,connections.getSnapshot);
  const [open,setOpen] = useState(false);
  const container = useRef<HTMLDivElement>(null);
  const button = useRef<HTMLButtonElement>(null);
  const active = snapshot.active;
  return <div className="backend-switcher" ref={container} onKeyDown={event => { if (event.key === "Escape") { setOpen(false); button.current?.focus(); } }}>
    <StudioButton ref={button} type="button" variant="ghost" className="backend-switcher-trigger" title={active ? new URL(active.profile.baseUrl).host : undefined} aria-label={`Select backend. Current: ${active?.profile.name ?? "No connection"}`} aria-expanded={open} onClick={() => setOpen(value => !value)}>
      <Server size={17} aria-hidden="true" /><span>{active?.profile.name ?? "Choose backend"}{active?.profile.environment === "Production" ? " · Production" : ""}</span><ChevronDown size={14} aria-hidden="true" />
    </StudioButton>
    <AnchoredPopover open={open} anchorRef={button} className="backend-switcher-popover" minWidth={260} maxHeight={420} onDismiss={() => setOpen(false)}>
      <div aria-label="Backend connections" className="backend-switcher-popover-content">
        <div className="backend-switcher-popover-header">Connect to backend</div>
        <div className="backend-switcher-popover-profiles">
          {snapshot.profiles.map(profile => <StudioButton type="button" key={profile.id} className="backend-switcher-popover-profile" disabled={snapshot.busy || profile.id === active?.profile.id && !active?.disposed && !active?.discoveryError} onClick={() => { setOpen(false); void connections.connect(profile.id); }}>
            <div className="backend-switcher-popover-profile-info">
              <strong>{profile.name}</strong>
              <small>{profile.environment} · {new URL(profile.baseUrl).host}</small>
            </div>
            <span className="backend-switcher-popover-profile-status">{profile.id === active?.profile.id ? "Active" : "Connect"}</span>
          </StudioButton>)}
        </div>
        <div className="backend-switcher-popover-footer">
          <StudioButton type="button" className="backend-switcher-popover-manage" onClick={() => {setOpen(false);onNavigate(backendsPath);}}>Manage backends</StudioButton>
        </div>
      </div>
    </AnchoredPopover>
  </div>;
}

export function BackendConnectionNotice({connections}:{connections:BackendConnections}) {
  const snapshot = useSyncExternalStore(connections.subscribe,connections.getSnapshot);
  const notice = useRef<HTMLDivElement>(null);
  // Connect sits further down the page than this notice, which a phone then doesn't show.
  useEffect(() => { if (snapshot.error) notice.current?.scrollIntoView?.({ block: "nearest" }); }, [snapshot.error]);
  if (!snapshot.error && !snapshot.busy && !snapshot.signInProfile) return null;
  return <div ref={notice} className="backend-connection-notice" role="status" aria-live="polite">
    {snapshot.error ? <StudioAlert tone="warning">{snapshot.error}</StudioAlert> : null}
    {snapshot.busy ? <span>Checking backend connection… <StudioButton type="button" onClick={() => connections.cancelConnection()}>Cancel</StudioButton></span> : null}
    {snapshot.signInProfile ? <StudioButton type="button" disabled={snapshot.busy} onClick={() => {void connections.signIn();}}>Sign in to {snapshot.profiles.find(profile => profile.id === snapshot.signInProfile)?.name}</StudioButton> : null}
  </div>;
}

export function BackendsPage({ connections, navigate, notifications, path: explicitPath, featureManagementAvailable = false }: {
  connections: BackendConnections;
  navigate(path: string): void;
  notifications?: StudioNotificationApi;
  path?: string;
  featureManagementAvailable?: boolean;
}) {
  // A background workspace tab can re-render on a connection change while another tab owns the address bar.
  const routeLocation = useStudioRouteLocation();
  const path = explicitPath ?? routeLocation.pathname;
  const workspaceTab = useStudioWorkspaceTab();
  const currentPath = useRef<string | null>(path);
  useEffect(() => {
    currentPath.current = path;
    return () => { currentPath.current = null; };
  }, [path]);
  const snapshot = useSyncExternalStore(connections.subscribe, connections.getSnapshot);
  const [refreshing, setRefreshing] = useState(false);
  async function refresh() {
    setRefreshing(true);
    try { await connections.reloadProfiles(); }
    finally { setRefreshing(false); }
  }

  // Shown at any address while no backend is connected, so only its own addresses name a backend.
  const id = path.startsWith(`${backendsPath}/`) ? path.slice(backendsPath.length + 1) : "";
  const creating = id === "new" && connections.canChangePersonal;
  const profile = snapshot.profiles.find(item => encodeURIComponent(item.id) === id);

  if (profile) return <BackendDetailPage key={profile.id} {...{ connections, profile, navigate, notifications, featureManagementAvailable }}
    onDeleted={() => { if (currentPath.current === path && workspaceTab?.isActive() !== false) navigate(backendsPath); }} />;
  if (id && id !== "new") return <UnavailableBackendPage navigate={navigate} error={snapshot.profileError} loading={refreshing} onRefresh={refresh} />;

  return <>
    <StudioCollectionPage title="Backends" description="Choose where you design and run workflows."
      resource={{ singular: "backend", plural: "backends" }} items={snapshot.profiles} getKey={item => item.id}
      loading={refreshing} error={snapshot.profileError} onRefresh={refresh}
      create={connections.canChangePersonal ? { onCreate: () => navigate(`${backendsPath}/new`) } : undefined}
      onOpen={item => navigate(backendPath(item.id))}
      empty={{ icon: <Server size={20} />, description: "Add the address of an Elsa server to work with it." }}
      columns={[
        { id: "name", header: "Name", render: item => item.name },
        { id: "status", header: "Connection", kind: "status", render: item => {
          const status = backendStatus(snapshot, item);
          return <StatusChip tone={status.tone}>{status.label}</StatusChip>;
        } },
        { id: "address", header: "Address", render: item => item.baseUrl.replace(/^https?:\/\/|\/$/g, "") },
        { id: "environment", header: "Environment", render: item => item.environment },
        { id: "managedBy", header: "Managed by", priority: "low", render: managedBy }
      ]} />
    {creating ? <BackendCreateDialog connections={connections} notifications={notifications} onClose={() => navigate(backendsPath)} /> : null}
  </>;
}
