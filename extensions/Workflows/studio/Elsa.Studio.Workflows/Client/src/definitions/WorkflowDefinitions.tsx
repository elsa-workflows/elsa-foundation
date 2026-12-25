import { lazy, Suspense, useEffect, useRef, useState } from "react";
import { useQuery, useQueryClient } from "@tanstack/react-query";
import { Star, Workflow } from "lucide-react";
import { qualifyStudioBackendPath, useStudioPagedCollection, useStudioRouteLocation, useStudioTimeZone, useStudioWorkspaceWhenActive, type StudioEndpointContext, type StudioWeaverRegistry, type StudioWorkflowRunInputEditorContribution } from "@elsa-workflows/studio-sdk";
import { CopyableIdentifier, StatusChip, StudioAlert, StudioButton, StudioCheckboxField, StudioCollectionPage, StudioField, StudioTimestamp, type OverflowMenuItem, type StudioCollectionPageColumn, type StudioCollectionPageFilter } from "@elsa-workflows/studio-ui";
import { capabilityIds, hasCapabilityLink } from "../shared/capabilities";
import { dispatchAiAction, findAiAction } from "../shared/editorListHelpers";
import { getNotifications, notifySuccess } from "../shared/notifications";
import { StudioLink } from "../shared/StudioLink";
import { WorkflowTagFilters } from "../tags/WorkflowTagFilters";
import { useWorkflowPageWeaver } from "../weaver/useWorkflowLibraryWeaver";
import { applyListStateChange, libraryAttachment, libraryKind } from "../weaver/workflowLibraryWeaver";
import type { WorkflowWeaverController } from "../weaver/workflowWeaver";
import { getWorkflowFolder, listDefinitions } from "../workflow-model/workflowDesignApi";
import type { WorkflowDefinitionSummary } from "../workflow-model/workflowTypes";
import { useCreateWorkflow } from "./create/useCreateWorkflow";
import { WorkflowFolderPanel } from "./folders/WorkflowFolderPanel";
import { definitionListKey, useDefinitionLists, type DefinitionListPage } from "./definitionLists";
import { SavedViewPicker, useWorkflowViews } from "./SavedViewPicker";
import { useDefinitionActions } from "./useDefinitionActions";
import { parseWorkflowDefinitionBrowseLocation, updateWorkflowDefinitionBrowseUrl, withoutOrganization, workflowBrowseKey, workflowBrowseQuery, type WorkflowDefinitionBrowseLocation } from "./workflowDefinitionBrowseLocation";
import { updateWorkflowDefinitionIdInUrl } from "./workflowDefinitionUrl";
import { listWorkflowTags, type WorkflowLibraryQuery, type WorkflowTag, type WorkflowTagPage } from "./workflowOrganizationApi";
import "./workflowDefinitions.css";

const WorkflowDefinitionRunAction = lazy(() => import("./WorkflowDefinitionRunAction").then(module => ({ default: module.WorkflowDefinitionRunAction })));
const MoveWorkflowDefinitionsDialog = lazy(() => import("./folders/MoveWorkflowDefinitionsDialog").then(module => ({ default: module.MoveWorkflowDefinitionsDialog })));
const WorkflowTagsDialog = lazy(() => import("../tags/WorkflowTagsDialog").then(module => ({ default: module.WorkflowTagsDialog })));
const WorkflowBulkTagsDialog = lazy(() => import("../tags/WorkflowTagsDialog").then(module => ({ default: module.WorkflowBulkTagsDialog })));

const partSize = 50;
/** The server moves or tags at most this many workflows at once. */
const bulkLimit = 100;
const noTags: readonly WorkflowTag[] = [];
const noKeys: ReadonlySet<string> = new Set();
const views = [{ id: "all", label: "All" }, { id: "favorites", label: "Favorites" }, { id: "deleted", label: "Recycle bin" }];

type Dialog = { kind: "move" | "tags"; definitions: WorkflowDefinitionSummary[] };

export function WorkflowDefinitions({ context, ai, weaver, onOpen, createRequested = false, onCreateRequestHandled, runInputEditors = [] }: {
  context: StudioEndpointContext;
  ai: StudioWeaverRegistry;
  weaver?: WorkflowWeaverController;
  onOpen(id: string): void;
  /** The user asked for a new workflow on another page, such as Home. */
  createRequested?: boolean;
  onCreateRequestHandled?(): void;
  runInputEditors?: StudioWorkflowRunInputEditorContribution[];
}) {
  useStudioTimeZone();
  const client = useQueryClient();
  const address = useStudioRouteLocation();
  const whenActive = useStudioWorkspaceWhenActive();
  const [requested, setRequested] = useState(() => parseWorkflowDefinitionBrowseLocation(address.search));
  const latest = useRef(requested);
  latest.current = requested;
  const [selected, setSelected] = useState(noKeys);
  const [dialog, setDialog] = useState<Dialog | null>(null);
  const [run, setRun] = useState<{ id: number; definition: WorkflowDefinitionSummary } | null>(null);

  const follow = (next: WorkflowDefinitionBrowseLocation) => { setRequested(next); setSelected(noKeys); };
  useEffect(() => {
    const update = () => follow(parseWorkflowDefinitionBrowseLocation(window.location.search));
    // The address can have changed while another workspace tab was in front.
    const current = parseWorkflowDefinitionBrowseLocation(window.location.search);
    if (JSON.stringify(latest.current) !== JSON.stringify(current)) follow(current);
    window.addEventListener("popstate", update);
    return () => window.removeEventListener("popstate", update);
  }, []);
  // Reads the address when it runs: until then it can belong to another workspace tab, or miss a change made just before.
  const change = (values: Partial<WorkflowDefinitionBrowseLocation>, history: "push" | "replace" = "replace") => whenActive(() => {
    const next = { ...parseWorkflowDefinitionBrowseLocation(window.location.search), ...values };
    const url = updateWorkflowDefinitionBrowseUrl(new URL(window.location.href), next);
    // Choosing what the list already shows is not a step to go back over.
    if (url.href === window.location.href) return;
    window.history[`${history}State`](window.history.state, "", `${url.pathname}${url.search}`);
    // The shell takes a new entry for the address of this workspace tab only when it hears of it. The page follows it too.
    if (history === "push") window.dispatchEvent(new PopStateEvent("popstate"));
    else follow(next);
  });

  const hasOrganization = useQuery({
    queryKey: ["workflow-organization", context.baseUrl], retry: false, queryFn: () => hasCapabilityLink(context, capabilityIds.workflowDesign, "workflow-organization")
  }).data;
  const organized = hasOrganization === true;
  const location = hasOrganization === false ? withoutOrganization(requested) : requested;
  const tagCatalog = useQuery({ queryKey: ["workflow-tag-catalog", context.baseUrl], enabled: organized, staleTime: 0, retry: false, queryFn: () => loadTags(context) });
  const tags = tagCatalog.data?.items ?? noTags;
  const permissions = tagCatalog.data?.permissions ?? {};
  const savedViews = useWorkflowViews(context, organized);
  const folderId = typeof location.folderSelection === "object" ? location.folderSelection.id : null;
  const folderKey = ["workflow-folder", context.baseUrl];
  const folder = useQuery({
    queryKey: [...folderKey, folderId], enabled: organized && folderId !== null, staleTime: 0, retry: false, queryFn: () => getWorkflowFolder(context, folderId!)
  });

  const inRecycleBin = location.listState === "deleted";
  const view = inRecycleBin ? "deleted" : location.favoritesOnly ? "favorites" : "all";
  const query = workflowBrowseQuery(location);
  const { pages, ...list } = useStudioPagedCollection<DefinitionListPage>([...definitionListKey(context), view, JSON.stringify(location.folderSelection), JSON.stringify(query)], async (cursor, signal) => {
    const page = await listDefinitions(context, { ...query, search: query.searchTerm ?? "", page: 1, pageSize: partSize, continuationToken: cursor }, signal);
    return { items: page.definitions, next: page.nextContinuationToken, totalCount: page.totalCount };
  });
  const { items } = list;
  const totalCount = pages[0]?.totalCount;

  const lists = useDefinitionLists(context);
  const actions = useDefinitionActions(context, {
    onRemoved: ids => { lists.remove(ids); void lists.refresh(); },
    onChanged: () => void lists.refresh()
  });
  const create = useCreateWorkflow({ context, ai, weaver, folderId, onOpen });
  const { open: openCreate } = create;
  useEffect(() => {
    if (!createRequested) return;
    onCreateRequestHandled?.();
    openCreate();
  }, [createRequested, onCreateRequestHandled, openCreate]);

  // Weaver sees the list only once everything it is told about it is known, so that a change it proposes doesn't go stale by itself.
  const settled = !list.loading && !list.error && !tagCatalog.isLoading && !savedViews.isLoading;
  const appliedView = savedViews.data?.items.find(view => view.id === location.viewId);
  useWorkflowPageWeaver<WorkflowDefinitionBrowseLocation>({
    controller: weaver, clientId: ai.clientId, kind: libraryKind, toolId: "workflow_library_set_list_state", resultType: "workflows.list-state",
    describe: "Changed the visible workflow list on this page; nothing was saved.",
    build: (value, client) => settled ? libraryAttachment({
      location: value, view: appliedView && value.viewId === appliedView.id ? { ...appliedView, canEdit: appliedView.canEdit === true } : null,
      rows: items, selection: items.map(definition => definition.id).filter(id => selected.has(id)), totalCount: totalCount ?? items.length, permissions, organizationEnabled: organized
    }, client) : null,
    apply: value => applyListStateChange(location, value),
    current: () => location,
    restore: change
  });

  const canMove = organized && permissions.canManageFolders === true;
  const canTag = organized && permissions.canAssignTags === true;
  const explain = findAiAction(ai, "weaver.workflows.explain-definition");
  const menu = (definition: WorkflowDefinitionSummary): OverflowMenuItem[] => definition.deletedAt ? [
    { id: "restore", label: "Restore", onSelect: () => void actions.restore(definition) },
    { id: "delete-permanently", label: "Delete permanently", destructive: true, onSelect: () => void actions.removePermanently(definition) }
  ] : [
    ...(definition.publishedVersionId ? [{ id: "run", label: "Run", onSelect: () => setRun(current => ({ id: (current?.id ?? 0) + 1, definition })) }] : []),
    { id: "executables", label: "Show executables", onSelect: () => openPath(`/workflows/executables?definition=${encodeURIComponent(definition.id)}`) },
    ...(canMove ? [{ id: "move", label: "Move to folder", onSelect: () => setDialog({ kind: "move", definitions: [definition] }) }] : []),
    ...(organized ? [
      { id: "tags", label: "Edit tags", onSelect: () => setDialog({ kind: "tags", definitions: [definition] }) },
      { id: "favorite", label: definition.favorite ? "Remove from favorites" : "Add to favorites", onSelect: () => void actions.setFavorite(definition, !definition.favorite) }
    ] : []),
    ...(explain ? [{ id: "explain", label: "Explain", onSelect: () => dispatchAiAction(ai, explain, definition) }] : []),
    { id: "delete", label: "Delete", destructive: true, onSelect: () => void actions.remove([definition]) }
  ];

  const unavailable = [tagCatalog, savedViews].filter(item => item.isError);
  const organizationNotice = unavailable.length > 0 ? <StudioAlert tone="danger"><div className="studio-page-alert">
    <span>{unavailable.length > 1 ? "Tags, permissions and saved views" : tagCatalog.isError ? "Tags and permissions" : "Saved views"} could not be loaded.</span>
    <StudioButton onClick={() => { for (const item of unavailable) void item.refetch(); }}>Try again</StudioButton>
  </div></StudioAlert> : undefined;

  const closeDialog = () => setDialog(null);
  const moved = (target: string | null) => {
    const count = dialog!.definitions.length;
    getNotifications().notify({
      level: "success", title: `Moved ${count === 1 ? dialog!.definitions[0].name : `${count} workflows`}`,
      link: { label: "Open folder", path: `/workflows/definitions?${target ? `folderId=${encodeURIComponent(target)}` : "unfiled=true"}` }
    });
    void lists.refresh();
  };
  // The dialog can also create tags.
  const tagged = () => { notifySuccess("Tags saved"); void tagCatalog.refetch(); void lists.refresh(); };

  return <>
    <StudioCollectionPage title="Workflow definitions" description="The workflows you design. Open one to edit it."
      resource={{ singular: "workflow", plural: "workflows" }} getKey={definition => definition.id}
      {...list} paging={{ ...list.paging, totalCount }} notice={actions.notice ?? organizationNotice}
      create={inRecycleBin ? undefined : { onCreate: openCreate }}
      search={{ value: location.search, onChange: search => change({ search }) }}
      views={{
        options: organized ? views : views.filter(view => view.id !== "favorites"),
        value: view,
        onChange: next => change({ listState: next === "deleted" ? "deleted" : "active", favoritesOnly: next === "favorites" }, "push")
      }}
      filters={[
        { label: "Status", value: location.publicationState ?? "", onChange: value => change({ publicationState: value || undefined }), options: [{ value: "published", label: "Published" }] },
        { label: "Sort", value: "", onChange: () => {}, control: <SortField value={location.sort} onChange={sort => change({ sort })} /> },
        ...(organized ? organizationFilters() : [])
      ]}
      aside={organized ? {
        label: "Folders",
        value: location.folderSelection === "all" ? "All workflows" : location.folderSelection === "unfiled" ? "Unfiled" : folder.data?.folder.name ?? (folder.isFetching ? "Loading…" : "Unavailable folder"),
        content: close => <WorkflowFolderPanel key={context.baseUrl} context={context} selection={location.folderSelection} selected={folder.data ?? null}
          canManage={permissions.canManageFolders === true} includeDescendants={location.includeDescendants === true}
          onSelect={folderSelection => { change({ folderSelection }, "push"); close(); }} onIncludeDescendants={includeDescendants => change({ includeDescendants })}
          onChanged={() => { void client.invalidateQueries({ queryKey: folderKey }); void lists.refresh(); }} />
      } : undefined}
      onOpen={definition => onOpen(definition.id)}
      rowActions={{ getLabel: definition => definition.name, getItems: menu }}
      selection={inRecycleBin ? undefined : {
        selected, onChange: setSelected, getLabel: definition => definition.name,
        actions: chosen => <>
          {(canMove || canTag) && chosen.length > bulkLimit ? <span>Select at most {bulkLimit} workflows to move or tag them.</span> : null}
          {canMove ? <StudioButton disabled={actions.busy || chosen.length > bulkLimit} onClick={() => setDialog({ kind: "move", definitions: chosen })}>Move to folder</StudioButton> : null}
          {canTag ? <StudioButton disabled={actions.busy || chosen.length > bulkLimit} onClick={() => setDialog({ kind: "tags", definitions: chosen })}>Edit tags</StudioButton> : null}
          <StudioButton variant="danger" disabled={actions.busy} onClick={() => void actions.remove(chosen)}>{actions.busy ? "Deleting…" : "Delete"}</StudioButton>
        </>
      }}
      empty={{ icon: <Workflow size={20} />, description: folderId ? "Create a workflow here, or move workflows to this folder." : "Create a workflow to automate a process." }}
      columns={columns()} />
    {create.dialog}
    <Suspense fallback={null}>
      {dialog?.kind === "move" ? <MoveWorkflowDefinitionsDialog context={context} definitionIds={dialog.definitions.map(definition => definition.id)} onClose={closeDialog} onMoved={moved} /> : null}
      {dialog?.kind === "tags" ? dialog.definitions.length === 1
        ? <WorkflowTagsDialog context={context} definitionId={dialog.definitions[0].id} name={dialog.definitions[0].name} onClose={closeDialog} onSaved={tagged} />
        : <WorkflowBulkTagsDialog context={context} definitions={dialog.definitions} onClose={closeDialog} onSaved={tagged} /> : null}
      {run ? <WorkflowDefinitionRunAction key={run.id} context={context} definition={run.definition} requestId={run.id} runInputEditors={runInputEditors} /> : null}
    </Suspense>
  </>;

  function organizationFilters(): StudioCollectionPageFilter[] {
    const { columns = [], tagFilters = [] } = location;
    const showColumn = (column: string, shown: boolean) => change({ columns: shown ? [...columns, column] : columns.filter(item => item !== column) });
    return [
      { label: "Saved view", value: location.viewId ?? "", onChange: () => change({ viewId: undefined }), control: <SavedViewPicker context={context} location={location}
        views={savedViews.data?.items ?? []} loading={savedViews.isLoading} canShare={savedViews.data?.permissions?.canShareViews === true} onApply={next => change(next, "push")} onSaveFailed={() => void savedViews.refetch()}
        onSaved={async view => { await savedViews.refetch(); change({ viewId: view.id }); }} /> },
      { label: "Tags", advanced: true, value: tagFilters.length ? "set" : "", onChange: () => change({ tagFilters: [] }), control: <>
        <WorkflowTagFilters tags={tags} filters={tagFilters} onChange={next => change({ tagFilters: next })} />
        {permissions.canManageTags ? <StudioLink className="studio-button" data-variant="ghost" href="/workflows/tags">Manage tags</StudioLink> : null}
      </> },
      { label: "Columns", advanced: true, value: "", onChange: () => {}, control: <div className="wf-definition-columns" role="group" aria-label="Extra columns">
        <StudioCheckboxField label="Show tags" checked={columns.includes("tags")} onChange={shown => showColumn("tags", shown)} />
        <StudioCheckboxField label="Show folder" checked={columns.includes("location")} onChange={shown => showColumn("location", shown)} />
      </div> }
    ];
  }

  function columns(): StudioCollectionPageColumn<WorkflowDefinitionSummary>[] {
    return [
      { id: "name", header: "Name", render: definition => <>
        <StudioLink className="studio-row-link" href={definitionPath(definition.id)} navigateToStudioPath={() => onOpen(definition.id)}>{definition.name}</StudioLink>
        {definition.favorite ? <Star className="wf-definition-favorite" size={14} fill="currentColor" role="img" aria-label="Favorite" /> : null}
        {definition.description ? <small className="wf-definition-description">{definition.description}</small> : null}
      </> },
      { id: "version", header: "Version", render: versionText },
      ...(location.columns?.includes("tags") ? [{ id: "tags", header: "Tags", render: (definition: WorkflowDefinitionSummary) => tagNames(definition, tags) || "No tags" }] : []),
      ...(location.columns?.includes("location") ? [{ id: "location", header: "Folder", render: (definition: WorkflowDefinitionSummary) => definition.folderBreadcrumb?.map(item => item.name).join(" / ") || "Unfiled" }] : []),
      inRecycleBin ? { id: "deleted", header: "Deleted", render: definition => <StudioTimestamp value={definition.deletedAt} format="date-time" /> }
        : { id: "modified", header: "Modified", render: definition => <StudioTimestamp value={definition.lastModifiedAt} format="date-time" /> },
      { id: "id", header: "Definition ID", priority: "low", render: definition => <CopyableIdentifier label="Definition ID" labelPlacement="external" value={definition.id} /> },
      { id: "status", header: "Status", kind: "status", render: definition => <DefinitionStatus definition={definition} /> }
    ];
  }
}

function SortField({ value = "name", onChange }: { value: WorkflowLibraryQuery["sort"]; onChange(value: WorkflowLibraryQuery["sort"]): void }) {
  return <StudioField label="Sort">
    <select value={value} onChange={event => onChange(event.target.value as WorkflowLibraryQuery["sort"])}>
      <option value="name">Name A–Z</option>
      <option value="name-desc">Name Z–A</option>
      <option value="modified">Recently modified</option>
    </select>
  </StudioField>;
}

/** What runs decides the status. A draft beside it is work that the published version doesn't have. */
function DefinitionStatus({ definition }: { definition: WorkflowDefinitionSummary }) {
  if (definition.deletedAt) return <StatusChip tone="neutral">Deleted</StatusChip>;
  return <span className="wf-definition-status">
    {definition.publicationState === "published" ? <StatusChip tone="success">Published</StatusChip>
      : definition.publicationState === "retracted" ? <StatusChip tone="warning">Retracted</StatusChip>
      : definition.publicationState === "retired" ? <StatusChip tone="neutral">Retired</StatusChip> : null}
    {definition.draftId ? <StatusChip tone="accent">Draft</StatusChip> : null}
  </span>;
}

/** The column has no header on a phone, so the text says which version it is. */
function versionText({ publishedVersion: published, latestVersion: latest }: WorkflowDefinitionSummary) {
  if (published) return latest && latest !== published ? `${published}, latest ${latest}` : published;
  return latest ? `${latest}, not published` : "No version";
}

function tagNames(definition: WorkflowDefinitionSummary, tags: readonly WorkflowTag[]) {
  return definition.tags?.map(({ tagId, valueId }) => {
    const tag = tags.find(item => item.id === tagId);
    const value = tag?.values.find(item => item.id === valueId);
    return tag ? value ? `${tag.name}: ${value.name}` : tag.name : "Unavailable tag";
  }).join(", ");
}

async function loadTags(context: StudioEndpointContext): Promise<WorkflowTagPage> {
  let page = await listWorkflowTags(context);
  const { permissions } = page;
  const items = [...page.items];
  while (page.nextContinuationToken) {
    page = await listWorkflowTags(context, "", page.nextContinuationToken);
    items.push(...page.items);
  }
  return { items, permissions };
}

function definitionPath(id: string) {
  const url = updateWorkflowDefinitionIdInUrl(new URL(window.location.href), id);
  return `${url.pathname}${url.search}`;
}

function openPath(path: string) {
  window.history.pushState({}, "", qualifyStudioBackendPath(path));
  window.dispatchEvent(new PopStateEvent("popstate"));
}
