import React, { useCallback, useEffect, useId, useRef, useState } from "react";
import { Bot } from "lucide-react";
import { StudioHttpError, useOptionalAuthContext, type StudioEndpointContext } from "@elsa-workflows/studio-sdk";
import { StatusChip, StudioAlert, StudioCollectionPage, StudioDialog, StudioDialogFooter, StudioField, StudioTimestamp } from "@elsa-workflows/studio-ui";
import {
  createAgent, getAgentAuthoring, listAgents, agentProviderKey, type AgentPage, type AgentRow, type AgentAuthoring
} from "./agentsApi";
import { agentRowPath, agentWorkspaceDraftPath, publishedVersion } from "./agentWorkspaceRoutes";
export { activityDefinitionPath, activityDefinitionVersionPath, agentRowPath, agentWorkspaceDraftPath } from "./agentWorkspaceRoutes";
import { continuitySchemaVersion, initialAgentManifest } from "./agentManifest";

const pageSize = 25;

/** The activity design API writes enum values in camelCase; compare them without regard to case, as the generic client does. */
const isEnumValue = (value: string | null | undefined, expected: string) => value?.toLowerCase() === expected.toLowerCase();

// Creating a definition needs the Activities Design manage permission; the server stays authoritative.
const createPermissions = ["*", "activities/design:manage"];

const isDenied = (error: unknown) => error instanceof StudioHttpError && (error.status === 401 || error.status === 403);

function loadProblem(error: unknown) {
  if (isDenied(error)) return "You don't have permission to view agents.";
  // The server answers an expired list with 410, and a cursor from another search or authorization with 400.
  if (error instanceof StudioHttpError && (error.status === 410 || error.status === 400)) return "The list has changed since it was loaded.";
  return "The server could not list agents.";
}

/**
 * Lists the activity definitions of the agent provider. The server filters, searches, counts and pages.
 * Editing, publication and history open the Agent workspace.
 */
export function AgentsPage({ context, navigate }: { context: StudioEndpointContext; navigate(path: string): void }) {
  const [search, setSearch] = useState("");
  const [query, setQuery] = useState("");
  const [page, setPage] = useState<Pick<AgentPage, "items" | "totalCount" | "continuation"> & { query?: string }>({ items: [], totalCount: 0 });
  const [loading, setLoading] = useState<"list" | "more" | null>("list");
  const [error, setError] = useState<string | null>(null);
  const [authoring, setAuthoring] = useState<AgentAuthoring | null>(null);
  const [creating, setCreating] = useState(false);
  const request = useRef(0);
  const session = useOptionalAuthContext()?.session;
  const mayCreate = session?.status !== "authenticated" || createPermissions.some(permission => session.permissions.includes(permission));

  useEffect(() => {
    const handle = window.setTimeout(() => setQuery(search.trim()), 250);
    return () => window.clearTimeout(handle);
  }, [search]);

  const load = useCallback(async (cursor?: string) => {
    const current = ++request.current;
    setLoading(cursor ? "more" : "list");
    setError(null);
    try {
      const next = await listAgents(context, { limit: pageSize, search: query, cursor });
      if (current !== request.current) return;
      setPage(previous => ({ ...next, query, items: cursor ? [...previous.items, ...next.items] : next.items }));
    } catch (cause) {
      if (current !== request.current) return;
      if (isDenied(cause)) setPage({ items: [], totalCount: 0 });
      setError(loadProblem(cause));
    }
    setLoading(null);
  }, [context, query]);

  useEffect(() => { void load(); }, [load]);

  useEffect(() => {
    const abort = new AbortController();
    getAgentAuthoring(context, abort.signal)
      .then(setAuthoring)
      .catch(() => { if (!abort.signal.aborted) setAuthoring(null); });
    return () => abort.abort();
  }, [context]);

  // The server accepts a cursor only with the search it came from.
  const continuation = page.query === query ? page.continuation : undefined;
  return <>
    <StudioCollectionPage title="Agents"
      description="Each agent is a reusable activity with typed inputs and results. Define agents here or in configuration."
      resource={{ singular: "agent", plural: "agents" }} items={page.items} getKey={row => row.definition.definitionId}
      loading={loading === "list" || search.trim() !== query} error={error} onRefresh={() => load()}
      create={mayCreate && authoring ? { onCreate: () => setCreating(true) } : undefined}
      search={{ value: search, onChange: setSearch }}
      onOpen={row => navigate(agentRowPath(row))}
      paging={{ totalCount: page.totalCount, loadingMore: loading === "more", onLoadMore: continuation ? () => void load(continuation) : undefined }}
      empty={{ icon: <Bot size={20} />, description: "An agent uses a model to do one task in your workflows." }}
      columns={[
        { id: "name", header: "Name", render: row => row.definition.displayName },
        { id: "status", header: "Status", kind: "status", render: row => <AgentStatus row={row} /> },
        { id: "latest", header: "Latest version", render: latestVersion },
        { id: "source", header: "Defined in", render: definedIn },
        { id: "updated", header: "Updated", priority: "low", render: row => <StudioTimestamp value={row.updatedAt} format="date-time" fallback="Unavailable" invalidFallback="Unavailable" /> }
      ]} />
    {creating && authoring ? <CreateAgentForm context={context} authoring={authoring} onCancel={() => setCreating(false)}
      onCreated={(definitionId, draftId) => { setCreating(false); navigate(agentWorkspaceDraftPath(definitionId, draftId)); }} /> : null}
  </>;
}

function AgentStatus({ row }: { row: AgentRow }) {
  const published = publishedVersion(row);
  if (!published) return <StatusChip tone="warning">Not published</StatusChip>;
  return isEnumValue(published.lifecycle, "Active")
    ? <StatusChip tone="success">Published {published.version}</StatusChip>
    : <StatusChip tone="warning">{published.version} {published.lifecycle.toLowerCase()}</StatusChip>;
}

/** A definition can also hold versions of another kind of activity. Only Agent versions count here. */
function latestVersion({ lifecycle: { head, recommendation, draftCount } }: AgentRow) {
  const latest = [head, recommendation].find(version => version?.providerKey === agentProviderKey);
  const drafts = draftCount === 0 ? "" : draftCount === 1 ? "1 draft" : `${draftCount} drafts`;
  return [latest?.version, drafts].filter(Boolean).join(", ") || "None";
}

function definedIn(row: AgentRow) {
  const place = isEnumValue(row.definition.contentAuthority.kind, "ProviderSource") ? "Configuration" : "Studio";
  return row.actions.some(action => action.action === "edit-definition" && action.allowed) ? place : `${place}, read-only`;
}

function CreateAgentForm({ context, authoring, onCancel, onCreated }: {
  context: StudioEndpointContext;
  authoring: AgentAuthoring;
  onCancel(): void;
  onCreated(definitionId: string, draftId: string): void;
}) {

  const nameId = useId();
  const [name, setName] = useState("");
  const [purpose, setPurpose] = useState("");
  const [submitting, setSubmitting] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const nameRef = useRef<HTMLInputElement>(null);
  const errorRef = useRef<HTMLDivElement>(null);
  useEffect(() => { if (error) errorRef.current?.focus(); }, [error]);

  const submit = async (event: React.FormEvent) => {
    event.preventDefault();
    if (!name.trim() || submitting) return;
    setSubmitting(true);
    setError(null);
    // The newest authorable manifest schema; continuity stays off until the author turns it on.
    const schemaVersion = [...authoring.schemaVersions].sort((a, b) => Number(b) - Number(a))[0];
    const payload = { ...initialAgentManifest(), ...(schemaVersion === continuitySchemaVersion ? { allowContinuity: false } : {}) };
    try {
      const created = await createAgent(context, { displayName: name.trim(), description: purpose.trim() || null, schemaVersion, payload, authoring });
      onCreated(created.definition.definitionId, created.draft.draftId);
    } catch (cause) {
      setError(cause instanceof StudioHttpError && cause.status === 403 ? "You don't have permission to create agents." : "The agent could not be created. Nothing was saved.");
      setSubmitting(false);
    }
  };

  return (
    <StudioDialog open title="New agent" description="Give it a name and a purpose. Choose its model, instructions, inputs and results in the editor next."
      initialFocusRef={nameRef} dismissDisabled={submitting} onClose={onCancel} onSubmit={submit}
      footer={<StudioDialogFooter onCancel={onCancel} cancelDisabled={submitting}
        confirmLabel={submitting ? "Creating…" : "Create"} confirmDisabled={!name.trim() || submitting} />}>
      <StudioField label="Name">
        <input ref={nameRef} id={nameId} value={name} required maxLength={200} disabled={submitting} onChange={event => setName(event.target.value)} />
      </StudioField>
      <StudioField label="Purpose" description="Shown wherever the agent is picked.">
        <textarea value={purpose} rows={2} maxLength={2000} disabled={submitting} onChange={event => setPurpose(event.target.value)} />
      </StudioField>
      {error ? <div ref={errorRef} tabIndex={-1}><StudioAlert tone="danger">{error}</StudioAlert></div> : null}
    </StudioDialog>
  );
}
