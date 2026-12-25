import React, { useEffect, useLayoutEffect, useRef, useState } from "react";
import { useQueryClient } from "@tanstack/react-query";
import { useStudioRouteLocation, useStudioUnsavedChanges, useStudioWorkspaceTab, useStudioWorkspaceTitle, useStudioWorkspaceWhenActive, type ElsaStudioModuleApi } from "@elsa-workflows/studio-sdk";
import { StudioShellBreadcrumbs, StudioAlert, StudioButton, StudioDialog, StudioDialogFooter, SkeletonRows, StudioDetailPage } from "@elsa-workflows/studio-ui";
import { CreateSecretDialog } from "./SecretDialogs";
import { SecretDetail } from "./SecretDetail";
import { createSecret, getSecret, getSecretDescriptors, secretListKey, updateSecret } from "./secretsApi";
import type { SecretDescriptorsResponse, SecretMetadata } from "./secretTypes";
import type { SecretEditorState } from "./SecretEditorTabs";
import { readSecretBrowse, secretPath } from "./secretNavigation";

export function SecretEditorPage({ api, name, navigate }: { api: ElsaStudioModuleApi; name?: string; navigate(path: string): void }) {
  const location = useStudioRouteLocation();
  const browse = readSecretBrowse(location.search);
  const scope = api.backendSession ?? api.backend;
  const workspace = useStudioWorkspaceTab();
  const currentScope = useRef(scope); currentScope.current = scope;
  const mounted = useRef(true);
  const [loaded, setLoaded] = useState<{ scope: typeof scope; descriptors: SecretDescriptorsResponse; secret?: SecretMetadata }>();
  const [error, setError] = useState("");
  const [revision, setRevision] = useState(0);
  const [loading, setLoading] = useState(true);
  const [formState, setFormState] = useState<SecretEditorState>({ dirty: false, busy: false });
  const lifetime = useRef(0);
  const whenActive = useStudioWorkspaceWhenActive();
  const data = loaded?.scope === scope ? loaded : undefined;
  const endProtection = useStudioUnsavedChanges({ dirty: Boolean(data) && formState.dirty, saving: Boolean(data) && formState.busy, dialogs: api.dialogs, subject: "secret" });
  const title = name ? data?.secret?.displayName || name : "New secret";
  useStudioWorkspaceTitle(title);
  useLayoutEffect(() => { const generation = lifetime; mounted.current = true; return () => { mounted.current = false; generation.current++; }; }, []);
  const current = () => currentScope.current === scope && (mounted.current || workspace?.isActive() === false);
  const route = (path: string) => whenActive(() => { if (mounted.current && currentScope.current === scope) navigate(path); });
  useEffect(() => {
    let current = true;
    setLoading(true);
    void Promise.all([getSecretDescriptors(api.backend), name ? getSecret(api.backend, name) : Promise.resolve(undefined)]).then(([descriptors, secret]) => {
      if (!current) return;
      if (name && !secret) { setLoaded(undefined); setError("Secret not found."); return; }
      setLoaded({ scope, descriptors, secret }); setError("");
    }, failure => {
      if (!current) return;
      const status = typeof failure === "object" && failure && "status" in failure ? Number(failure.status) : 0;
      if ([401, 403, 404].includes(status)) setLoaded(undefined);
      setError(status === 404 ? "Secret not found." : status === 403 ? `You do not have permission to ${name ? "open this secret" : "create a secret"}.` : name ? "Check your connection to the server." : "Secret options could not be loaded. Try again.");
    }).finally(() => { if (current) setLoading(false); });
    return () => { current = false; };
  }, [api.backend, name, scope, revision]);
  const leave = () => {
    if (current()) route(secretPath(browse, { focus: data?.secret?.name ?? name, focusCreate: !name, locationHref: location.href }));
  };
  const client = useQueryClient();
  // The lists load again before they show, because what they kept is from before this change.
  const forgetLists = () => void client.resetQueries({ queryKey: secretListKey(api.backend) });
  const confirmSaved = (title: string, origin: number) => { if (origin === lifetime.current) api.notifications?.notify({ level: "success", title }); };
  if (!name) {
    if (!data) return <StudioDialog open title="New secret" onClose={leave} dismissOnOutsideClick={false}
      footer={<StudioDialogFooter onCancel={leave} />}>
      {loading ? <SkeletonRows rows={3} label="Loading secret editor" /> : <StudioAlert tone="danger">{error}<StudioButton onClick={() => setRevision(value => value + 1)}>Retry secret options</StudioButton></StudioAlert>}
    </StudioDialog>;
    return <CreateSecretDialog notice={error ? <StudioAlert tone="danger">{error}</StudioAlert> : undefined} descriptors={data.descriptors} scopeCatalogLoading={loading} scopeCatalogError={Boolean(error)} onRetryScopeCatalog={() => setRevision(value => value + 1)} onStateChange={setFormState}
      onSave={async request => {
        const origin = lifetime.current;
        const created = await createSecret(api.backend, request);
        forgetLists();
        if (!current()) return;
        confirmSaved("Secret created.", origin);
        endProtection();
        route(secretPath(browse, { focus: created.name, locationHref: location.href }));
      }} onCancel={leave} />;
  }
  const page = {
    breadcrumbs: <StudioShellBreadcrumbs items={[{ label: "Secrets", onClick: leave }]} current={title} />,
    loading, error, onRefresh: () => setRevision(value => value + 1)
  };
  if (!data?.secret) return <StudioDetailPage {...page} title={title} subject="secret" />;
  return <SecretDetail {...page} key={data.secret.id} secret={data.secret} descriptors={data.descriptors} notifications={api.notifications}
    copyScope={scope} dialogs={api.dialogs} onSave={async request => {
      const origin = lifetime.current;
      const secret = await updateSecret(api.backend, name, request);
      forgetLists();
      if (!current()) return;
      setLoaded({ ...data, secret });
      confirmSaved("Secret saved.", origin);
    }} />;
}
