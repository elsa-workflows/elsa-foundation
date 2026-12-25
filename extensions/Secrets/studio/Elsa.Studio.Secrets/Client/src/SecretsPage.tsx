import React, { useEffect, useLayoutEffect, useRef, useState } from "react";
import { useQuery, useQueryClient, type InfiniteData } from "@tanstack/react-query";
import { KeyRound } from "lucide-react";
import { StudioHttpError, isStudioWorkspaceTabClick, openStudioWorkspaceTab, useStudioPagedCollection, useStudioRouteLocation, useStudioWorkspaceTab, type StudioDialogApi, type StudioNotificationApi, type StudioEndpointContext } from "@elsa-workflows/studio-sdk";
import { StatusChip, StudioAlert, StudioButton, StudioCollectionPage, StudioTimestamp, type OverflowMenuItem } from "@elsa-workflows/studio-ui";
import { deleteSecret, getSecretDescriptors, listSecrets, revokeSecret, rotateSecret, secretListKey, secretPageSize, testSecret } from "./secretsApi";
import { statusLabel, statusTone, type ListSecretsResponse, type RotateSecretRequest, type SecretDescriptorsResponse, type SecretMetadata, type SecretStatus } from "./secretTypes";
import { CopySecretNameButton } from "./CopySecretNameButton";
import { RotateSecretDialog } from "./SecretDialogs";
import { readSecretBrowse, secretBrowseKeys, secretPath, type SecretBrowse } from "./secretNavigation";

const secretStatuses: SecretStatus[] = ["active", "retired", "expired", "revoked", "deleted"];
const isDenied = (cause: unknown) => cause instanceof StudioHttpError && (cause.status === 401 || cause.status === 403);
const toOptions = (descriptors: { name: string; displayName: string }[] = []) => descriptors.map(({ name, displayName }) => ({ value: name, label: displayName || name }));

export function SecretsPage({ context, dialogs, navigate, notifications }: { context: StudioEndpointContext; dialogs: StudioDialogApi; navigate?(path: string): void; notifications?: StudioNotificationApi }) {
  const location = useStudioRouteLocation();
  const tab = useStudioWorkspaceTab();
  const [browse, setBrowse] = useState(() => readSecretBrowse(location.search));
  // The server has no list of the scopes in use, so the filter offers those seen so far.
  const [seenScopes, setSeenScopes] = useState<string[]>([]);
  const [rotatingName, setRotatingName] = useState<string | null>(null);
  const [busyName, setBusyName] = useState<string | null>(null);
  const [error, setError] = useState<string | null>(null);
  const client = useQueryClient();

  const listKey = secretListKey(context);
  const { pages, paging, ...secrets } = useStudioPagedCollection([...listKey, ...secretBrowseKeys.map(key => browse[key])], async cursor => {
    const page = Number(cursor ?? 0);
    const list = await listSecrets(context, browse, page).catch(cause => {
      throw isDenied(cause) ? cause : new Error("Check your connection and try again.");
    });
    setSeenScopes(previous => [...new Set([...previous, ...list.items.flatMap(secret => secret.scope || [])])].sort());
    return { ...list, next: (page + 1) * secretPageSize < list.totalCount ? String(page + 1) : null };
  });
  const descriptorQuery = useQuery({ queryKey: ["secret-descriptors", context.baseUrl], queryFn: () => getSecretDescriptors(context) });
  const descriptors = descriptorQuery.data ?? null;
  // Also while the first options are requested again: the message holds the button that did so.
  const descriptorsFailed = descriptorQuery.isError || descriptorQuery.isFetched && !descriptors;

  const rotating = secrets.items.find(secret => secret.name === rotatingName);
  const scopes = browse.scope && !seenScopes.includes(browse.scope) ? [...seenScopes, browse.scope] : seenScopes;

  // The list shows a result that arrives after the user left this tab; a message would then be out of place.
  const visit = useRef(0);
  useLayoutEffect(() => {
    const current = visit;
    return () => { current.current++; };
  }, []);
  const announceInThisVisit = () => {
    const started = visit.current;
    return (title: string, message?: string) => {
      if (visit.current === started) notifications?.notify({ level: "success", title, message });
    };
  };

  const refreshLists = () => client.invalidateQueries({ queryKey: listKey });
  // The refresh after a change can fail, and must not leave the old state on screen.
  const applyToLists = (name: string, change: (secret: SecretMetadata) => SecretMetadata[]) =>
    client.setQueriesData<InfiniteData<ListSecretsResponse>>({ queryKey: listKey }, data => {
      if (!data) return data;
      const items = data.pages.map(page => page.items.flatMap(item => item.name === name ? change(item) : item));
      const removed = data.pages.flatMap(page => page.items).length - items.flat().length;
      return { ...data, pages: data.pages.map((page, index) => ({ ...page, items: items[index], totalCount: page.totalCount - removed })) };
    });

  async function saveRotation(name: string, request: RotateSecretRequest) {
    const announce = announceInThisVisit();
    setBusyName(name);
    setError(null);
    try {
      await rotateSecret(context, name, request);
      announce("Secret rotated.");
      await refreshLists();
    } finally {
      setBusyName(null);
    }
  }

  async function run(secret: SecretMetadata, failure: string, operation: () => Promise<void>) {
    setBusyName(secret.name);
    setError(null);
    try {
      await operation();
    } catch (e) {
      setError(e instanceof Error ? e.message : failure);
    } finally {
      setBusyName(null);
    }
  }

  async function runTest(secret: SecretMetadata) {
    const announce = announceInThisVisit();
    await run(secret, "Secret test failed.", async () => {
      const result = await testSecret(context, secret.name);
      const summary = result.message?.trim() || (result.succeeded ? "Secret resolved successfully." : "Secret test failed.");
      if (result.succeeded) announce("Secret test succeeded.", `(${result.code}): ${summary}`);
      else setError(`Test failed (${result.code}): ${summary}`);
    });
  }

  async function revoke(secret: SecretMetadata) {
    const announce = announceInThisVisit();
    if (!await dialogs.confirm({ message: `Revoke secret "${secret.name}"? Existing references keep the name, but the secret can no longer be used as active material.`, confirmLabel: "Revoke", tone: "danger" })) return;
    await run(secret, "Secret could not be revoked.", async () => {
      await revokeSecret(context, secret.name);
      applyToLists(secret.name, item => [{ ...item, status: "revoked" }]);
      announce("Secret revoked.");
      await refreshLists();
    });
  }

  async function remove(secret: SecretMetadata) {
    const announce = announceInThisVisit();
    if (!await dialogs.confirm({ message: `Delete secret "${secret.name}"? This removes the metadata record and cannot reveal or recover its value.`, confirmLabel: "Delete", tone: "danger" })) return;
    await run(secret, "Secret could not be deleted.", async () => {
      await deleteSecret(context, secret.name);
      applyToLists(secret.name, () => []);
      announce("Secret deleted.");
      await refreshLists();
    });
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
    if (!focusKey || focused.current === focusKey || tab?.isActive() === false || (focusCreate && !descriptors)) return;
    const target = focusCreate
      ? root.current?.querySelector<HTMLElement>(".studio-page-header button[data-variant=primary]")
      : [...root.current?.querySelectorAll<HTMLElement>("[data-secret-open]") ?? []].find(element => element.dataset.secretOpen === focusName);
    if (!target) return;
    target.focus({ preventScroll: true });
    target.scrollIntoView?.({ block: "nearest", inline: "start" });
    focused.current = focusKey;
  }, [descriptors, focusName, focusCreate, focusKey, secrets.items, tab]);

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

  const notice = descriptorsFailed || error ? <>
    {descriptorsFailed ? <StudioAlert tone="danger">
      Secret options could not be refreshed.{descriptors ? " Previously loaded options remain available." : " Create a secret after retrying."}
      {" "}<StudioButton onClick={() => void descriptorQuery.refetch()} disabled={descriptorQuery.isFetching}>Retry secret options</StudioButton>
    </StudioAlert> : null}
    {error ? <StudioAlert tone="danger" dismiss={{ label: "Dismiss error", onDismiss: () => { setError(null); searchInput.current?.focus(); } }}>{error}</StudioAlert> : null}
  </> : null;

  return <div ref={root} className="secrets-list">
    <StudioCollectionPage title="Secrets" description="Store passwords and keys once. Their values stay hidden."
      resource={{ singular: "secret", plural: "secrets" }} {...secrets} getKey={secret => secret.name}
      onRefresh={async () => { setError(null); await Promise.all([secrets.onRefresh(), descriptorQuery.refetch()]); }}
      create={{ onCreate: () => openEditor(), disabled: !descriptors }}
      search={{ value: browse.search, onChange: narrow("search"), inputRef: searchInput }}
      filters={[
        { label: "Type", value: browse.type, onChange: narrow("type"), options: toOptions(descriptors?.types) },
        { label: "Store", value: browse.store, onChange: narrow("store"), options: toOptions(descriptors?.stores) },
        { label: "Scope", value: browse.scope, onChange: narrow("scope"), options: scopes.map(scope => ({ value: scope, label: scope })) },
        { label: "Status", value: browse.status, onChange: narrow("status"), options: secretStatuses.map(status => ({ value: status, label: statusLabel(status) })) }
      ]}
      paging={{ ...paging, totalCount: pages[0]?.totalCount ?? 0 }}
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
        { id: "status", header: "Status", kind: "status", render: secret => <StatusChip tone={statusTone(secret.status)}>{statusLabel(secret.status)}</StatusChip> },
        { id: "updated", header: "Updated", priority: "low", render: secret => <StudioTimestamp value={secret.updatedAt ?? secret.createdAt} format="date-time" fallback="Unavailable" invalidFallback="Unavailable" /> }
      ]} />
    {rotating ? <RotateSecretDialog key={rotating.id} secret={rotating} descriptors={descriptors}
      onCancel={() => setRotatingName(null)} onSave={request => saveRotation(rotating.name, request)} /> : null}
  </div>;
}

function labelType(descriptors: SecretDescriptorsResponse | null, typeName: string) {
  return descriptors?.types.find(type => type.name === typeName)?.displayName ?? typeName;
}

function labelStore(descriptors: SecretDescriptorsResponse | null, storeName: string) {
  return descriptors?.stores.find(store => store.name === storeName)?.displayName ?? storeName;
}

