import React, { useEffect, useLayoutEffect, useRef, useState } from "react";
import { useQuery } from "@tanstack/react-query";
import { KeyRound } from "lucide-react";
import { StudioHttpError, isStudioWorkspaceTabClick, openStudioWorkspaceTab, useMay, useStudioPagedCollection, useStudioRouteLocation, useStudioWorkspaceTab, type StudioDialogApi, type StudioNotificationApi, type StudioEndpointContext } from "@elsa-workflows/studio-sdk";
import { StatusChip, StudioAlert, StudioCollectionPage, StudioTimestamp, type OverflowMenuItem } from "@elsa-workflows/studio-ui";
import { deleteSecret, getSecretDescriptors, listSecrets, revokeSecret, rotateSecret, secretPageSize, testSecret } from "./secretsApi";
import { statusLabel, statusTone, type RotateSecretRequest, type SecretDescriptorsResponse, type SecretMetadata, type SecretStatus } from "./secretTypes";
import { CopySecretNameButton } from "./CopySecretNameButton";
import { RotateSecretDialog } from "./SecretDialogs";
import { secretPermissions } from "./secretPermissions";
import { secretListKey, useSecretLists } from "./secretLists";
import { readSecretBrowse, secretPath, type SecretBrowse } from "./secretNavigation";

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
  const lists = useSecretLists(context);
  const may = useMay();
  const mayDelete = may(secretPermissions.delete);
  const mayCreate = may(secretPermissions.write);

  const { pages, paging, ...secrets } = useStudioPagedCollection([...secretListKey(context), JSON.stringify(browse)], async cursor => {
    const page = Number(cursor ?? 0);
    const list = await listSecrets(context, browse, page).catch(cause => {
      if (!isDenied(cause)) throw new Error("Check your connection and try again.");
      setSeenScopes([]);
      throw cause;
    });
    setSeenScopes(previous => [...new Set([...previous, ...list.items.flatMap(secret => secret.scope || [])])]);
    return { ...list, next: (page + 1) * secretPageSize < list.totalCount ? String(page + 1) : null };
  });
  const descriptorQuery = useQuery({ queryKey: ["secret-descriptors", context.baseUrl], queryFn: () => getSecretDescriptors(context) });
  const descriptors = descriptorQuery.data ?? null;
  // Also while the first options are requested again: the message holds the button that did so.
  const descriptorsFailed = descriptorQuery.isError || descriptorQuery.isFetched && !descriptors;

  const rotating = secrets.items.find(secret => secret.name === rotatingName);
  const scopes = [...new Set([...seenScopes, ...secrets.items.map(secret => secret.scope), browse.scope].flatMap(scope => scope || []))].sort();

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

  async function saveRotation(name: string, request: RotateSecretRequest) {
    const announce = announceInThisVisit();
    setBusyName(name);
    setError(null);
    try {
      lists.replace(await rotateSecret(context, name, request));
      announce("Secret rotated.");
      await lists.refresh();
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
      setError(`${secret.displayName || secret.name}: ${e instanceof Error ? e.message : failure}`);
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
      else setError(`${secret.displayName || secret.name}: test failed (${result.code}): ${summary}`);
    });
  }

  async function revoke(secret: SecretMetadata) {
    const announce = announceInThisVisit();
    if (!await dialogs.confirm({ message: `Revoke secret "${secret.name}"? Existing references keep the name, but the secret can no longer be used as active material.`, confirmLabel: "Revoke", tone: "danger" })) return;
    await run(secret, "Secret could not be revoked.", async () => {
      lists.replace(await revokeSecret(context, secret.name));
      announce("Secret revoked.");
      await lists.refresh();
    });
  }

  async function remove(secret: SecretMetadata) {
    const announce = announceInThisVisit();
    if (!await dialogs.confirm({ message: `Delete secret "${secret.name}"? This removes the metadata record and cannot reveal or recover its value.`, confirmLabel: "Delete", tone: "danger" })) return;
    await run(secret, "Secret could not be deleted.", async () => {
      await deleteSecret(context, secret.name);
      lists.remove(secret.name);
      announce("Secret deleted.");
      await lists.refresh();
    });
  }

  const narrow = (key: keyof SecretBrowse) => (value: string) => {
    setError(null);
    setBrowse(previous => ({ ...previous, [key]: value }));
  };
  const editPath = (name: string) => secretPath(browse, { edit: name, locationHref: location.href });
  const openEditor = (name = "") => {
    if (tab?.isActive() !== false) window.history.replaceState(window.history.state, "", secretPath(browse, { locationHref: location.href }));
    if (navigate) navigate(editPath(name)); else window.location.assign(editPath(name));
  };
  const focused = useRef<string | null>(null);
  const root = useRef<HTMLDivElement>(null);
  const searchInput = useRef<HTMLInputElement>(null);
  const createButtonRef = useRef<HTMLButtonElement>(null);
  const focusName = new URLSearchParams(location.search).get("focusSecret");
  const focusCreate = new URLSearchParams(location.search).get("focusCreate") === "1";
  const focusKey = focusName ? `secret:${focusName}` : focusCreate ? "create" : null;
  useEffect(() => {
    if (!focusKey || focused.current === focusKey || tab?.isActive() === false || (focusCreate && !descriptors)) return;
    const target = focusCreate
      ? createButtonRef.current
      : [...root.current?.querySelectorAll<HTMLElement>("[data-secret-open]") ?? []].find(element => element.dataset.secretOpen === focusName);
    if (!target) return;
    focused.current = focusKey;
    // The user has already moved on, for example to the search field.
    if (!document.activeElement?.contains(target)) return;
    target.focus({ preventScroll: true });
    target.scrollIntoView?.({ block: "nearest", inline: "start" });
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
      ...(may(secretPermissions.rotate) ? [{ id: "rotate", label: "Rotate", disabled, onSelect: () => setRotatingName(secret.name) }] : []),
      ...(may(secretPermissions.test) ? [{ id: "test", label: "Test", disabled, onSelect: () => void runTest(secret) }] : []),
      ...(mayDelete ? [
        { id: "revoke", label: "Revoke", disabled: disabled || secret.status === "revoked", destructive: true, onSelect: () => void revoke(secret) },
        { id: "delete", label: "Delete", disabled, destructive: true, onSelect: () => void remove(secret) }
      ] : [])
    ];
  };

  const hasBrowseQuery = Boolean(browse.search || browse.type || browse.store || browse.scope || browse.status);
  const showFilters = secrets.items.length > 0 || hasBrowseQuery;

  return <div ref={root} className="secrets-list">
    <StudioCollectionPage title="Secrets" description="Store passwords and keys once. Their values stay hidden."
      resource={{ singular: "secret", plural: "secrets" }} {...secrets} getKey={secret => secret.name}
      onRefresh={async () => { setError(null); await Promise.all([secrets.onRefresh(), descriptorQuery.refetch()]); }}
      create={mayCreate ? { onCreate: () => openEditor(), disabled: !descriptors, buttonRef: createButtonRef } : undefined}
      search={{ value: browse.search, onChange: narrow("search"), inputRef: searchInput }}
      filters={showFilters ? [
        { label: "Type", value: browse.type, onChange: narrow("type"), options: toOptions(descriptors?.types) },
        { label: "Store", value: browse.store, onChange: narrow("store"), options: toOptions(descriptors?.stores) },
        { label: "Scope", value: browse.scope, onChange: narrow("scope"), options: scopes.map(scope => ({ value: scope, label: scope })) },
        { label: "Status", value: browse.status, onChange: narrow("status"), options: secretStatuses.map(status => ({ value: status, label: statusLabel(status) })) }
      ] : []}
      paging={{ ...paging, totalCount: pages[0]?.totalCount ?? 0 }}
      onOpen={secret => openEditor(secret.name)} rowActions={{ getLabel: secret => secret.name, getItems: rowActions }}
      incomplete={descriptorsFailed ? {
        message: `Secret options could not be refreshed.${descriptors ? " Previously loaded options remain available." : mayCreate ? " Create a secret after retrying." : ""}`,
        onRetry: () => void descriptorQuery.refetch()
      } : undefined}
      notice={error ? <StudioAlert tone="danger" dismiss={{ label: "Dismiss error", onDismiss: () => { setError(null); searchInput.current?.focus(); } }}>{error}</StudioAlert> : null}
      empty={{ icon: <KeyRound size={20} />, description: mayCreate ? "Create a secret to use it in your workflows." : "Creating a secret requires permission to write secrets." }}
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

