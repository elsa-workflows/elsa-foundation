import React, { useEffect, useLayoutEffect, useRef, useState } from "react";
import { useQuery, useQueryClient } from "@tanstack/react-query";
import { useStudioRouteLocation, useStudioUnsavedChanges, type ElsaStudioModuleApi, type StudioConfirmOptions } from "@elsa-workflows/studio-sdk";
import { PeerViewSwitch, StudioAlert, StudioCodeChip, StudioDetailPage, StudioResultState } from "@elsa-workflows/studio-ui";
import { settingsPathFor } from "../settings/settingsPaths";
import { useHostControlAccess } from "../useHostControlAccess";
import { FeedDialog } from "./FeedDialog";
import { FeedsSection } from "./FeedsSection";
import { backendManagementApiKeySetting, describeFailure, hostIdOf, hostViews, notConnected, saveRetention, type HostRegistry, type PackageFeed } from "./moduleManagementApi";
import { PackageCleanupSection, ServerCleanupSection } from "./PackageCleanupSection";
import { UploadedPackagesSection } from "./UploadedPackagesSection";
import { registryKey, useHostRegistry } from "./useHostRegistry";
import "./modules.css";

const packageFeedsPath = settingsPathFor({ id: "package-feeds" });

/** What each section needs to change Studio's packages. */
export interface PackageActions {
  api: ElsaStudioModuleApi;
  registry: HostRegistry;
  /** False for a user who may only look. */
  canManage: boolean;
  /** Runs one change at a time and then reads the packages again. A failure, or the reason that the change returns, appears above the sections. */
  run(failure: string, change: () => Promise<string | void>): Promise<void>;
  busy: boolean;
  /** Shows a change that the host accepted, also when the packages can't be read again. */
  update(next: Partial<HostRegistry>): void;
  /** Asks first. Also answers no when the user has left the page by then. */
  confirm(question: StudioConfirmOptions): Promise<boolean>;
}

/** Where the server or Studio gets its packages from, and what happens to the ones it no longer uses. */
export function PackageFeedsPage({ api, navigate }: { api: ElsaStudioModuleApi; navigate(path: string): void }) {
  const hostId = hostIdOf(useStudioRouteLocation().searchParams.get("host"));
  const hostsRef = useRef<HTMLDivElement>(null);
  const switched = useRef(false);
  // Each host has its own page below, so switching replaces the control that has the focus.
  useLayoutEffect(() => {
    if (switched.current) hostsRef.current?.querySelector<HTMLElement>("[aria-selected=true]")?.focus();
    switched.current = false;
  }, [hostId]);
  const hosts = <div ref={hostsRef}>
    <PeerViewSwitch variant="underline" ariaLabel="Hosts" views={hostViews} value={hostId}
      onChange={next => { switched.current = true; navigate(`${packageFeedsPath}?host=${next}`); }} />
  </div>;
  return hostId === "studio" ? <StudioPackages api={api} hosts={hosts} /> : <ServerPackages api={api} hosts={hosts} />;
}

/** Studio doesn't report that it needs a restart, so this browser remembers it for as long as Studio is open. */
const restartKey = ["package-feeds-restart"];

const page = { title: "Package feeds", subject: "package feeds", description: "Where the server and Studio get packages with extra modules from." };

function ServerPackages({ api, hosts }: { api: ElsaStudioModuleApi; hosts: React.ReactNode }) {
  const { registry, notConnected: unconnected, error, loading, refresh } = useHostRegistry(api, "server");
  return <StudioDetailPage {...page} views={hosts} loading={loading} error={error} onRefresh={refresh}
    notice={registry ? <StudioAlert tone="info">You can look at the server's packages here. Change them on the server itself.</StudioAlert> : null}>
    {registry ? <>
      <FeedsSection feeds={registry.feeds} />
      <UploadedPackagesSection uploads={registry.uploads} />
      <ServerCleanupSection policy={registry.retentionPolicy} />
    </> : unconnected ? <StudioResultState headingLevel={3} title={notConnected.title}
      description={<>Studio can show the server&apos;s modules and packages once an administrator sets <StudioCodeChip copyValue={backendManagementApiKeySetting}>{backendManagementApiKeySetting}</StudioCodeChip> on the Studio host.</>} /> : null}
  </StudioDetailPage>;
}

function StudioPackages({ api, hosts }: { api: ElsaStudioModuleApi; hosts: React.ReactNode }) {
  const { registry, error, loading, refresh } = useHostRegistry(api, "studio");
  const { canManageModuleManagement: canManage } = useHostControlAccess();
  const client = useQueryClient();
  const [busy, setBusy] = useState(false);
  const [failure, setFailure] = useState<string | null>(null);
  const restartNeeded = useQuery({ queryKey: restartKey, queryFn: () => false, enabled: false, initialData: false, gcTime: Infinity }).data;
  const needRestart = () => client.setQueryData(restartKey, true);
  const [editedFeed, setEditedFeed] = useState<PackageFeed | "new" | null>(null);

  const saved = registry?.retentionPolicy.status === "Supported" ? registry.retentionPolicy.keepNewestInactiveVersionsPerPackage : null;
  const savedCount = saved === null ? "" : String(saved);
  const [editedCount, setEditedCount] = useState<string | null>(null);
  const [saving, setSaving] = useState(false);
  const [saveError, setSaveError] = useState<string | null>(null);
  const count = editedCount ?? savedCount;
  const dirty = count !== savedCount;
  useStudioUnsavedChanges({ dirty, saving, dialogs: api.dialogs, subject: "page" });

  const mounted = useRef(true);
  useEffect(() => { mounted.current = true; return () => { mounted.current = false; }; }, []);
  const confirm = async (question: StudioConfirmOptions) => await api.dialogs.confirm(question) && mounted.current;

  const reload = () => client.invalidateQueries({ queryKey: registryKey("studio") });

  const update = (next: Partial<HostRegistry>) => client.setQueryData<HostRegistry>(registryKey("studio"), current => current && { ...current, ...next });

  async function run(what: string, change: () => Promise<string | void>) {
    if (busy) return;
    setBusy(true);
    setFailure(null);
    try {
      const reason = await change();
      if (reason) setFailure(`${what} ${reason}`);
    }
    catch (cause) { setFailure(`${what} ${describeFailure(cause)}`); }
    finally {
      await reload();
      setBusy(false);
    }
  }

  async function save() {
    if (!isCount(count)) { setSaveError("Enter a whole number of versions, or nothing to keep them all."); return; }
    setSaving(true);
    setSaveError(null);
    try {
      const keep = count === "" ? null : Number(count);
      await saveRetention(api.host.http, keep);
      update({ retentionPolicy: { status: "Supported", keepNewestInactiveVersionsPerPackage: keep } });
      await reload();
      setEditedCount(null);
      api.notifications?.notify({ level: "success", title: "Package feeds saved." });
    } catch (cause) { setSaveError(`The changes could not be saved. ${describeFailure(cause)}`); }
    finally { setSaving(false); }
  }

  const actions = registry ? { api, registry, canManage, run, update, confirm, busy: busy || loading } : null;
  const canSave = canManage && registry?.capabilities.canManageRetentionPolicy;
  return <>
    <StudioDetailPage {...page} views={hosts} loading={loading} error={error} onRefresh={refresh}
      notice={failure ? <StudioAlert tone="danger">{failure}</StudioAlert> : null}
      save={canSave ? { dirty, saving, error: saveError, onSave: save, onDiscard: () => { setEditedCount(null); setSaveError(null); } } : undefined}>
      {actions ? <>
        <FeedsSection feeds={actions.registry.feeds} actions={actions} onEdit={setEditedFeed} onChanged={needRestart} restartNeeded={restartNeeded} />
        <UploadedPackagesSection uploads={actions.registry.uploads} actions={actions} />
        <PackageCleanupSection actions={actions} count={count} dirty={dirty} onCountChange={canSave ? next => { setEditedCount(next); setSaveError(null); } : undefined} />
      </> : null}
    </StudioDetailPage>
    {/* Outside the page's own form: React passes a submit on to the form around a dialog. */}
    {editedFeed ? <FeedDialog api={api} feed={editedFeed === "new" ? undefined : editedFeed} onClose={() => setEditedFeed(null)}
      onSaved={async feed => { needRestart(); update({ feeds: [...registry!.feeds.filter(item => item.name !== feed.name), feed] }); await reload(); }} /> : null}
  </>;
}

const isCount = (text: string) => text === "" || /^\d{1,9}$/.test(text);
