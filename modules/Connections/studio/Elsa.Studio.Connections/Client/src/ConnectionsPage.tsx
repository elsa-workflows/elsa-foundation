import React, { useCallback, useEffect, useMemo, useRef, useState } from "react";
import { Cable } from "lucide-react";
import { StudioHttpError, useMay, useStudioWorkspaceRetainedEffect, type StudioDialogApi, type StudioEndpointContext, type StudioNotificationApi } from "@elsa-workflows/studio-sdk";
import { StudioAlert, StudioCollectionPage, StudioTimestamp, useStudioListSearch } from "@elsa-workflows/studio-ui";
import { connectionListLimit, deleteConnection, getConnectionDescriptors, listConnections, revokeConnection, testConnection } from "./connectionsApi";
import type { ConnectionDescriptorsResponse, ConnectionMetadata } from "./connectionTypes";
import { connectionPermissions } from "./connectionPermissions";
import { ConnectionCreateDialog } from "./ConnectionCreateDialog";
import { ConnectionDetailDialog, type ConnectionAction } from "./ConnectionDetailDialog";
import { connectionSchemeLabel, ConnectionStatusBadge, connectionTypeLabel } from "./connectionPresentation";

type Notice = { message: string; error?: boolean };

export function ConnectionsPage({ context, dialogs, notifications }: { context: StudioEndpointContext; dialogs: StudioDialogApi; notifications?: StudioNotificationApi }) {
  const mayManage = useMay()(connectionPermissions.manage);
  const [search, setSearch] = useStudioListSearch();
  const searchRef = useRef(search); searchRef.current = search;
  const requestedSearch = useRef<string | null>(null);
  const [items, setItems] = useState<ConnectionMetadata[]>([]);
  // Held apart from the items, because a search can leave out the connection whose details are open.
  const [selectedItem, setSelected] = useState<ConnectionMetadata | null>(null);
  const [descriptors, setDescriptors] = useState<ConnectionDescriptorsResponse | null>(null);
  const [creating, setCreating] = useState(false);
  const [editing, setEditing] = useState<ConnectionMetadata | null>(null);
  const [loading, setLoading] = useState(true);
  const [notice, setNotice] = useState<Notice | null>(null);
  const [loadError, setLoadError] = useState<string | null>(null);
  const [busy, setBusy] = useState<ConnectionAction | null>(null);
  const [loadedContext, setLoadedContext] = useState(context);
  const currentContextRef = useRef(context);
  const loadRequestRef = useRef(0);
  const operationRef = useRef<object | null>(null);
  const focusAfterCreate = useRef(false);
  const createOpener = useRef<HTMLElement | null>(null);
  const owner = useMemo(() => ({ context }), [context]);
  const currentOwner = useRef(owner); currentOwner.current = owner;
  currentContextRef.current = context;
  const contextIsLoaded = loadedContext === context;
  const visibleItems = contextIsLoaded ? items : [];
  const visibleDescriptors = contextIsLoaded ? descriptors : null;
  const selected = contextIsLoaded ? selectedItem : null;

  const load = useCallback(async (query: string, knownDescriptors?: ConnectionDescriptorsResponse | null) => {
    const requestContext = context;
    const requestId = ++loadRequestRef.current;
    requestedSearch.current = query;
    setLoading(true);
    setLoadError(null);
    try {
      const [list, descriptorResponse] = await Promise.all([
        listConnections(requestContext, query), knownDescriptors ?? getConnectionDescriptors(requestContext)
      ]);
      if (requestId !== loadRequestRef.current || currentContextRef.current !== requestContext) return;
      setItems(list.items);
      setDescriptors(descriptorResponse);
      setSelected(current => list.items.find(item => item.name === current?.name) ?? current);
    } catch (cause) {
      if (requestId !== loadRequestRef.current || currentContextRef.current !== requestContext) return;
      setLoadError(cause instanceof Error ? cause.message : "Connections could not be loaded.");
      if (cause instanceof StudioHttpError && (cause.status === 401 || cause.status === 403)) {
        setItems([]);
        setDescriptors(null);
        setSelected(null);
      }
    } finally {
      if (requestId === loadRequestRef.current && currentContextRef.current === requestContext) {
        setLoadedContext(requestContext);
        setLoading(false);
      }
    }
  }, [context]);

  useStudioWorkspaceRetainedEffect(() => {
    setItems([]);
    setDescriptors(null);
    setSelected(null);
    setCreating(false);
    setEditing(null);
    setNotice(null);
    setBusy(null);
    operationRef.current = null;
    void load(searchRef.current);
    return () => { loadRequestRef.current++; operationRef.current = null; };
  }, [load], () => { if (!creating && !editing) void load(searchRef.current); });

  // The address can change the search too, and the effect above already loads the first one.
  useEffect(() => {
    if (requestedSearch.current !== search) void load(search, visibleDescriptors);
  }, [search, load, visibleDescriptors]);

  useEffect(() => {
    if (!creating && focusAfterCreate.current) {
      focusAfterCreate.current = false;
      if (!document.activeElement || document.activeElement === document.body) createOpener.current?.focus();
    }
  }, [creating]);

  async function runAction(action: ConnectionAction, connection: ConnectionMetadata) {
    if (operationRef.current) return;
    const requestContext = context;
    const operation = {};
    operationRef.current = operation;
    const isCurrent = () => currentContextRef.current === requestContext && operationRef.current === operation;
    setBusy(action);
    setNotice(null);
    try {
      if (action === "Edit") {
        setSelected(null);
        setEditing(connection);
        operationRef.current = null;
        setBusy(null);
        return;
      }
      if (action !== "Test" && !await dialogs.confirm({ title: `${action} connection`, message: `${action} ${connection.name}?`, confirmLabel: action, tone: "danger" })) return;
      if (!isCurrent()) return;
      if (action === "Test") {
        const result = await testConnection(requestContext, connection.name);
        if (isCurrent()) {
          if (result.succeeded) notifications?.notify({ level: "success", title: "Connection test succeeded.", message: result.message || undefined });
          else setNotice({ message: result.message || "Test failed.", error: true });
          await load(searchRef.current);
        }
      } else {
        if (action === "Revoke") await revokeConnection(requestContext, connection.name);
        else await deleteConnection(requestContext, connection.name);
        if (!isCurrent()) return;
        // Shown right away, because the refresh below can fail or leave the connection out.
        const revoked: ConnectionMetadata | null = action === "Revoke" ? { ...connection, status: "Revoked" } : null;
        setItems(current => current.flatMap(item => item.name === connection.name ? revoked ?? [] : item));
        setSelected(revoked);
        notifications?.notify({ level: "success", title: `Connection '${connection.name}' ${action === "Revoke" ? "revoked" : "deleted"}.` });
        await load(searchRef.current);
      }
    } catch (cause) {
      if (isCurrent()) setNotice({ message: cause instanceof Error ? cause.message : `The connection could not be ${action === "Test" ? "tested" : action === "Revoke" ? "revoked" : "deleted"}.`, error: true });
    } finally {
      if (isCurrent()) { operationRef.current = null; setBusy(null); }
    }
  }

  const notification = contextIsLoaded && notice ? <StudioAlert tone={notice.error ? "danger" : "info"}
    dismiss={{ label: "Dismiss notification", onDismiss: () => setNotice(null) }}>{notice.message}</StudioAlert> : null;

  const openCreate = () => {
    createOpener.current = document.activeElement instanceof HTMLElement ? document.activeElement : null;
    setNotice(null);
    setCreating(true);
  };

  return <>
    <StudioCollectionPage title="Connections" description="Connect your services once, then reuse them in your workflows."
      resource={{ singular: "connection", plural: "connections" }} items={visibleItems} getKey={item => item.name}
      loading={loading || !contextIsLoaded} error={contextIsLoaded ? loadError : null} onRefresh={() => load(searchRef.current)}
      create={mayManage ? { onCreate: openCreate, disabled: !visibleDescriptors } : undefined}
      search={{ value: search, onChange: value => { setSearch(value); setNotice(null); } }}
      onOpen={item => { setNotice(null); setSelected(item); }}
      empty={{ icon: <Cable size={20} />, description: mayManage ? "Connect a service to use it in your workflows." : "Creating a connection requires permission to manage connections." }}
      truncated={visibleItems.length === connectionListLimit}
      notice={selected ? null : notification}
      columns={[
        { id: "name", header: "Name", render: item => item.displayName || item.name,
          detail: item => item.displayName && item.displayName !== item.name ? <code>{item.name}</code> : null },
        { id: "status", header: "Status", kind: "status", render: item => <ConnectionStatusBadge status={item.status} /> },
        { id: "service", header: "Service", render: item => connectionTypeLabel(visibleDescriptors, item.typeName) },
        { id: "authentication", header: "Authentication", render: item => connectionSchemeLabel(visibleDescriptors, item.authScheme) },
        { id: "lastTested", header: "Last tested", priority: "low", render: item => <StudioTimestamp value={item.lastTestedAt} format="date-time" fallback="Not tested yet" invalidFallback="Unavailable" /> }
      ]} />
    {selected ? <ConnectionDetailDialog key={selected.name} connection={selected} descriptors={visibleDescriptors} busy={busy} notification={notification} onClose={() => setSelected(null)} onAction={action => void runAction(action, selected)} /> : null}
    {creating && visibleDescriptors ? <ConnectionCreateDialog context={context} dialogs={dialogs} descriptors={visibleDescriptors} onCancel={() => setCreating(false)} onCreated={(created, canNotify) => {
      if (currentOwner.current !== owner) return;
      if (canNotify) {
        focusAfterCreate.current = true;
        notifications?.notify({ level: "success", title: `Connection '${created.name}' created.` });
        setCreating(false); setSelected(null);
      }
      void load(searchRef.current);
    }} /> : null}
    {editing && visibleDescriptors ? <ConnectionCreateDialog context={context} dialogs={dialogs} descriptors={visibleDescriptors} initialConnection={editing} onCancel={() => setEditing(null)} onCreated={(updated, canNotify) => {
      if (currentOwner.current !== owner) return;
      if (canNotify) {
        notifications?.notify({ level: "success", title: `Connection '${updated.name}' updated.` });
        setEditing(null); setSelected(null);
      }
      void load(searchRef.current);
    }} /> : null}
  </>;
}
