import React, { useCallback, useEffect, useLayoutEffect, useMemo, useRef, useState } from "react";
import { flushSync } from "react-dom";
import { KeyRound } from "lucide-react";
import { StudioHttpError, isStudioWorkspaceTabClick, openStudioWorkspaceTab, useStudioRouteLocation, useStudioWorkspaceTab, type StudioDialogApi, type StudioNotificationApi, type StudioEndpointContext } from "@elsa-workflows/studio-sdk";
import { StatusChip, StudioAlert, StudioButton, StudioCollectionPage, StudioTimestamp, type OverflowMenuItem } from "@elsa-workflows/studio-ui";
import { deleteSecret, getSecretDescriptors, listSecrets, revokeSecret, rotateSecret, secretPageSize, testSecret } from "./secretsApi";
import { statusLabel, type RotateSecretRequest, type SecretDescriptorsResponse, type SecretMetadata, type SecretStatus } from "./secretTypes";
import { CopySecretNameButton } from "./CopySecretNameButton";
import { RotateSecretDialog } from "./SecretDialogs";
import { readSecretBrowse, secretPath, type SecretBrowse } from "./secretNavigation";

const secretStatuses: SecretStatus[] = ["active", "retired", "expired", "revoked", "deleted"];
const nothingLoaded = (context: StudioEndpointContext) => ({ context, items: [] as SecretMetadata[], totalCount: 0, scopes: [] as string[] });
const toOptions = (descriptors: { name: string; displayName: string }[] = []) => descriptors.map(({ name, displayName }) => ({ value: name, label: displayName || name }));

export function SecretsPage({ context, dialogs, navigate, notifications }: { context: StudioEndpointContext; dialogs: StudioDialogApi; navigate?(path: string): void; notifications?: StudioNotificationApi }) {
  const location = useStudioRouteLocation();
  const tab = useStudioWorkspaceTab();
  const [browse, setBrowse] = useState(() => readSecretBrowse(location.search));
  const [loaded, setLoaded] = useState(() => nothingLoaded(context));
  // Nothing from another backend may show or be acted on.
  const secrets = loaded.context === context ? loaded : nothingLoaded(context);
  const [loading, setLoading] = useState<"list" | "more" | null>("list");
  const [loadError, setLoadError] = useState<string | null>(null);
  const [descriptors, setDescriptors] = useState<SecretDescriptorsResponse | null>(null);
  const [descriptorsLoading, setDescriptorsLoading] = useState(true);
  const [descriptorError, setDescriptorError] = useState(false);
  const [rotatingName, setRotatingName] = useState<string | null>(null);
  const [busyName, setBusyName] = useState<string | null>(null);
  const [error, setError] = useState<string | null>(null);
  const descriptorRequestSequence = useRef(0);
  const secretsRequestSequence = useRef(0);
  const operationScope = useMemo(() => ({ context, active: false, generation: 0 }), [context]);
  const currentScope = useRef(operationScope);
  currentScope.current = operationScope;
  const busyScope = useRef(operationScope);
  useLayoutEffect(() => {
    operationScope.active = true;
    if (busyScope.current !== operationScope) { busyScope.current = operationScope; setBusyName(null); }
    return () => { operationScope.active = false; operationScope.generation++; };
  }, [operationScope]);
  const captureOperation = () => {
    const generation = operationScope.generation;
    return Object.assign(
      () => currentScope.current === operationScope && operationScope.active && operationScope.generation === generation,
      { isOwned: () => currentScope.current === operationScope }
    );
  };

  const rotating = secrets.items.find(secret => secret.name === rotatingName);
  // The server has no list of the scopes in use, so the filter offers those seen so far.
  const scopes = browse.scope && !secrets.scopes.includes(browse.scope) ? [...secrets.scopes, browse.scope] : secrets.scopes;

  // How far this list was opened, so that a refresh does not fold it back to its first page.
  const open = useRef({ context, browse, pages: 1 });
  const loadSecrets = useCallback(async (more = false) => {
    const shown = open.current.context === context && open.current.browse === browse ? open.current.pages : 1;
    const pages = more ? shown + 1 : shown;
    const requestSequence = ++secretsRequestSequence.current;
    setLoading(more ? "more" : "list");
    setLoadError(null);
    setError(null);
    try {
      const lists = await Promise.all(Array.from({ length: pages }, (_, page) => listSecrets(context, browse, page)));
      if (requestSequence !== secretsRequestSequence.current) return;
      open.current = { context, browse, pages };
      // A secret created or deleted meanwhile shifts the pages, which can return an item twice.
      const items = [...new Map(lists.flatMap(list => list.items).map(item => [item.name, item])).values()];
      setLoaded(previous => ({
        context, items, totalCount: lists[0].totalCount,
        scopes: [...new Set([...previous.context === context ? previous.scopes : [], ...items.flatMap(secret => secret.scope || [])])].sort()
      }));
    } catch (cause) {
      if (requestSequence !== secretsRequestSequence.current) return;
      const denied = cause instanceof StudioHttpError && (cause.status === 401 || cause.status === 403);
      if (denied) setLoaded(nothingLoaded(context));
      setLoadError(denied ? "You don't have permission to view secrets." : "Check your connection and try again.");
    }
    setLoading(null);
  }, [context, browse]);
  const reload = useRef(loadSecrets);
  useLayoutEffect(() => { reload.current = loadSecrets; }, [loadSecrets]);

  const loadDescriptors = useCallback(async () => {
    const requestSequence = ++descriptorRequestSequence.current;
    setDescriptorsLoading(true);
    try {
      const response = await getSecretDescriptors(context);
      if (requestSequence !== descriptorRequestSequence.current) return;
      setDescriptors(response);
      setDescriptorError(false);
    } catch {
      if (requestSequence !== descriptorRequestSequence.current) return;
      setDescriptorError(true);
    } finally {
      if (requestSequence === descriptorRequestSequence.current) setDescriptorsLoading(false);
    }
  }, [context]);

  useEffect(() => {
    const sequence = secretsRequestSequence;
    void loadSecrets();
    return () => { sequence.current++; };
  }, [loadSecrets]);

  useEffect(() => {
    const sequence = descriptorRequestSequence;
    void loadDescriptors();
    return () => { sequence.current++; };
  }, [loadDescriptors]);

  async function refreshWithConfirmation(message: string, isCurrent: ReturnType<typeof captureOperation>) {
    if (!isCurrent.isOwned()) return;
    if (isCurrent()) notifications?.notify({ level: "success", title: message });
    await reload.current();
  }

  // The refresh after a change can fail, and must not leave the old state on screen.
  const applyRevoke = (name: string) => setLoaded(previous => ({
    ...previous, items: previous.items.map(item => item.name === name ? { ...item, status: "revoked" } : item)
  }));
  const applyDelete = (name: string) => {
    flushSync(() => setLoaded(previous => ({
      ...previous, totalCount: previous.totalCount - 1, items: previous.items.filter(item => item.name !== name)
    })));
    // The focused menu went away with its row.
    if (document.activeElement === document.body) searchInput.current?.focus();
  };

  async function saveRotation(name: string, request: RotateSecretRequest) {
    const isCurrent = captureOperation();
    setBusyName(name);
    setError(null);
    try {
      await rotateSecret(context, name, request);
      await refreshWithConfirmation("Secret rotated.", isCurrent);
    } finally {
      if (isCurrent.isOwned()) setBusyName(null);
    }
  }

  async function runTest(secret: SecretMetadata) {
    const isCurrent = captureOperation();
    setBusyName(secret.name);
    setError(null);
    try {
      const result = await testSecret(context, secret.name);
      const summary = result.message?.trim() || (result.succeeded ? "Secret resolved successfully." : "Secret test failed.");
      if (!isCurrent.isOwned()) return;
      if (result.succeeded && isCurrent()) notifications?.notify({ level: "success", title: "Secret test succeeded.", message: `(${result.code}): ${summary}` });
      else if (!result.succeeded) setError(`Test failed (${result.code}): ${summary}`);
    } catch (e) {
      if (isCurrent.isOwned()) setError(e instanceof Error ? e.message : "Secret test failed.");
    } finally {
      if (isCurrent.isOwned()) setBusyName(null);
    }
  }

  async function revoke(secret: SecretMetadata) {
    const isCurrent = captureOperation();
    if (secret.status === "revoked" || secret.status === "deleted") return;
    if (!(await dialogs.confirm({ message: `Revoke secret "${secret.name}"? Existing references keep the name, but the secret can no longer be used as active material.`, confirmLabel: "Revoke", tone: "danger" })) || !isCurrent.isOwned()) return;
    setBusyName(secret.name);
    setError(null);
    try {
      await revokeSecret(context, secret.name);
      if (isCurrent.isOwned()) applyRevoke(secret.name);
      await refreshWithConfirmation("Secret revoked.", isCurrent);
    } catch (e) {
      if (isCurrent.isOwned()) setError(e instanceof Error ? e.message : "Secret could not be revoked.");
    } finally {
      if (isCurrent.isOwned()) setBusyName(null);
    }
  }

  async function remove(secret: SecretMetadata) {
    const isCurrent = captureOperation();
    if (!(await dialogs.confirm({ message: `Delete secret "${secret.name}"? This removes the metadata record and cannot reveal or recover its value.`, confirmLabel: "Delete", tone: "danger" })) || !isCurrent.isOwned()) return;
    setBusyName(secret.name);
    setError(null);
    try {
      await deleteSecret(context, secret.name);
      if (isCurrent.isOwned()) applyDelete(secret.name);
      await refreshWithConfirmation("Secret deleted.", isCurrent);
    } catch (e) {
      if (isCurrent.isOwned()) setError(e instanceof Error ? e.message : "Secret could not be deleted.");
    } finally {
      if (isCurrent.isOwned()) setBusyName(null);
    }
  }

  const narrow = (key: keyof SecretBrowse) => (value: string) => setBrowse(previous => ({ ...previous, [key]: value }));
  const editPath = (name: string) => secretPath(browse, { edit: name, locationHref: location.href });
  const openEditor = (name = "") => {
    if (tab?.isActive() !== false) window.history.replaceState(window.history.state, "", secretPath(browse, { focus: name, locationHref: location.href }));
    if (navigate) navigate(editPath(name)); else window.location.assign(editPath(name));
  };
  const focused = useRef<string | null>(null);
  const root = useRef<HTMLDivElement>(null);
  const searchInput = useRef<HTMLInputElement>(null);
  const focusName = new URLSearchParams(location.search).get("focusSecret");
  const focusCreate = new URLSearchParams(location.search).get("focusCreate") === "1";
  const focusKey = focusName ? `secret:${focusName}` : focusCreate ? "create" : null;
  useEffect(() => {
    if (loading || !focusKey || focused.current === focusKey || tab?.isActive() === false || (focusCreate && descriptorsLoading)) return;
    const target = focusCreate
      ? root.current?.querySelector<HTMLElement>(".studio-page-header button[data-variant=primary]")
      : [...root.current?.querySelectorAll<HTMLElement>("[data-secret-open]") ?? []].find(element => element.dataset.secretOpen === focusName);
    if (!target) return;
    target.focus({ preventScroll: true });
    target.scrollIntoView?.({ block: "nearest", inline: "start" });
    focused.current = focusKey;
  }, [loading, descriptorsLoading, focusName, focusCreate, focusKey, secrets.items, tab]);

  const openLink = (event: React.MouseEvent, name: string) => {
    if (isStudioWorkspaceTabClick(event) && openStudioWorkspaceTab(editPath(name))) { event.preventDefault(); return; }
    if (event.button !== 0 || event.metaKey || event.ctrlKey || event.shiftKey || event.altKey || !navigate) return;
    event.preventDefault();
    openEditor(name);
  };

  const rowActions = (secret: SecretMetadata): OverflowMenuItem[] => {
    const disabled = busyName === secret.name || secret.status === "deleted";
    return [
      { id: "rotate", label: "Rotate", disabled, onSelect: () => setRotatingName(secret.name) },
      { id: "test", label: "Test", disabled, onSelect: () => void runTest(secret) },
      { id: "revoke", label: "Revoke", disabled: disabled || secret.status === "revoked", destructive: true, onSelect: () => void revoke(secret) },
      { id: "delete", label: "Delete", disabled, destructive: true, onSelect: () => void remove(secret) }
    ];
  };

  const notice = descriptorError || error ? <>
    {descriptorError ? <StudioAlert tone="danger">
      Secret options could not be refreshed.{descriptors ? " Previously loaded options remain available." : " Create a secret after retrying."}
      {" "}<StudioButton onClick={() => void loadDescriptors()} disabled={descriptorsLoading}>Retry secret options</StudioButton>
    </StudioAlert> : null}
    {error ? <StudioAlert tone="danger" dismiss={{ label: "Dismiss error", onDismiss: () => { setError(null); searchInput.current?.focus(); } }}>{error}</StudioAlert> : null}
  </> : null;

  return <div ref={root} className="secrets-list">
    <StudioCollectionPage title="Secrets" description="Store passwords and keys once. Their values stay hidden."
      resource={{ singular: "secret", plural: "secrets" }} items={secrets.items} getKey={secret => secret.name}
      loading={loading === "list"} error={loadError} onRefresh={async () => { await Promise.all([loadSecrets(), loadDescriptors()]); }}
      create={{ onCreate: () => openEditor(), disabled: !descriptors }}
      search={{ value: browse.search, onChange: narrow("search"), inputRef: searchInput }}
      filters={[
        { label: "Type", value: browse.type, onChange: narrow("type"), options: toOptions(descriptors?.types) },
        { label: "Store", value: browse.store, onChange: narrow("store"), options: toOptions(descriptors?.stores) },
        { label: "Scope", value: browse.scope, onChange: narrow("scope"), options: scopes.map(scope => ({ value: scope, label: scope })) },
        { label: "Status", value: browse.status, onChange: narrow("status"), options: secretStatuses.map(status => ({ value: status, label: statusLabel(status) })) }
      ]}
      paging={{ totalCount: secrets.totalCount, loadingMore: loading === "more", onLoadMore: secrets.items.length < secrets.totalCount ? () => void loadSecrets(true) : undefined }}
      onOpen={secret => openEditor(secret.name)} rowActions={{ getLabel: secret => secret.name, getItems: rowActions }}
      notice={notice} empty={{ icon: <KeyRound size={20} />, description: "Create a secret to use it in your workflows." }}
      columns={[
        { id: "name", header: "Name", render: secret => {
          const displayName = secret.displayName || secret.name;
          return <span className="secrets-name">
            <a className="studio-row-link" data-secret-open={secret.name} href={editPath(secret.name)} onClick={event => openLink(event, secret.name)}>{displayName}</a>
            <CopySecretNameButton externalValue={displayName === secret.name} name={secret.name} notifications={notifications} scope={context} />
          </span>;
        } },
        { id: "type", header: "Type", render: secret => labelType(descriptors, secret.typeName) },
        { id: "store", header: "Store", render: secret => labelStore(descriptors, secret.storeName) },
        { id: "scope", header: "Scope", priority: "low", render: secret => secret.scope || "None" },
        { id: "status", header: "Status", kind: "status", render: secret => <StatusChip tone={statusTones[secret.status]}>{statusLabel(secret.status)}</StatusChip> },
        { id: "updated", header: "Updated", priority: "low", render: secret => <StudioTimestamp value={secret.updatedAt ?? secret.createdAt} format="date-time" fallback="Unavailable" invalidFallback="Unavailable" /> }
      ]} />
    {rotating ? <RotateSecretDialog key={rotating.id} secret={rotating} descriptors={descriptors}
      onCancel={() => setRotatingName(null)} onSave={request => saveRotation(rotating.name, request)} /> : null}
  </div>;
}

const statusTones = { active: "success", retired: "warning", expired: "warning", revoked: "danger", deleted: "danger" } as const;

function labelType(descriptors: SecretDescriptorsResponse | null, typeName: string) {
  return descriptors?.types.find(type => type.name === typeName)?.displayName ?? typeName;
}

function labelStore(descriptors: SecretDescriptorsResponse | null, storeName: string) {
  return descriptors?.stores.find(store => store.name === storeName)?.displayName ?? storeName;
}

