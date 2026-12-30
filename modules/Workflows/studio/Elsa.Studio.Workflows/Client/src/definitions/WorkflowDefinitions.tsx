import { Suspense, useEffect, useRef, useState } from "react";
import { useQuery, useQueryClient } from "@tanstack/react-query";
import { Settings, Star, Workflow } from "lucide-react";
import { lazyComponent, preloadWhenIdle, qualifyStudioBackendPath, useMay, useStudioPagedCollection, useStudioRouteLocation, useStudioTimeZone, useStudioWorkspaceWhenActive, type StudioEndpointContext, type StudioAssistantRegistry, type StudioWorkflowRunInputEditorContribution } from "@elsa-workflows/studio-sdk";
import { CopyableIdentifier, StatusChip, StudioButton, StudioCollectionPage, StudioIconButton, StudioOrganizeSection, StudioOrganizeSidebar, StudioTimestamp, StudioToolbarSelect, type OverflowMenuItem, type StudioActiveFilterChip, type StudioCollectionPageColumn, type StudioCollectionPageFilter, type StudioOrganizeItem } from "@elsa-workflows/studio-ui";
import { capabilityIds, hasCapabilityLink } from "../shared/capabilities";
import { dispatchAiAction, useAiAction } from "../shared/editorListHelpers";
import { getNotifications, notifySuccess } from "../shared/notifications";
import { StudioLink } from "../shared/StudioLink";
import { workflowPermissions } from "../shared/workflowPermissions";
import { WorkflowTagFilters } from "../tags/WorkflowTagFilters";
import { useWorkflowPageAssistant } from "../assistant/useWorkflowLibraryAssistant";
import { applyListStateChange, libraryAttachment, libraryKind } from "../assistant/workflowLibraryAssistant";
import type { WorkflowAssistantController } from "../assistant/workflowAssistant";
import { getWorkflowFolder, listDefinitions } from "../workflow-model/workflowDesignApi";
import type { WorkflowDefinitionSummary } from "../workflow-model/workflowTypes";
import { useCreateWorkflow } from "./create/useCreateWorkflow";
import { WorkflowFolderPanel } from "./folders/WorkflowFolderPanel";
import { definitionListKey, useDefinitionLists, type DefinitionListPage } from "./definitionLists";
import { SavedViewPicker, useWorkflowViews } from "./SavedViewPicker";
import { useDefinitionActions } from "./useDefinitionActions";
import { comparesTagValues, parseWorkflowDefinitionBrowseLocation, updateWorkflowDefinitionBrowseUrl, withoutOrganization, workflowBrowseQuery, type WorkflowDefinitionBrowseLocation } from "./workflowDefinitionBrowseLocation";
import { updateWorkflowDefinitionIdInUrl } from "./workflowDefinitionUrl";
import { listWorkflowTags, type WorkflowLibraryQuery, type WorkflowTag, type WorkflowTagFilter, type WorkflowTagPage } from "./workflowOrganizationApi";
import "./workflowDefinitions.css";

const WorkflowDefinitionRunAction = lazyComponent(() => import("./WorkflowDefinitionRunAction").then(module => ({ default: module.WorkflowDefinitionRunAction })));
const MoveWorkflowDefinitionsDialog = lazyComponent(() => import("./folders/MoveWorkflowDefinitionsDialog").then(module => ({ default: module.MoveWorkflowDefinitionsDialog })));
const WorkflowTagsDialog = lazyComponent(() => import("../tags/WorkflowTagsDialog").then(module => ({ default: module.WorkflowTagsDialog })));
const WorkflowBulkTagsDialog = lazyComponent(() => import("../tags/WorkflowTagsDialog").then(module => ({ default: module.WorkflowBulkTagsDialog })));

const partSize = 50;
/** The server moves or tags at most this many workflows at once. */
const bulkLimit = 100;
const noTags: readonly WorkflowTag[] = [];
const noKeys: ReadonlySet<string> = new Set();
const views = [{ id: "all", label: "All" }, { id: "favorites", label: "Favorites" }, { id: "deleted", label: "Recycle bin" }];

type Dialog = { kind: "move" | "tags"; definitions: WorkflowDefinitionSummary[] };

export function WorkflowDefinitions({ context, ai, assistant, onOpen, createRequested = false, onCreateRequestHandled, runInputEditors = [] }: {
  context: StudioEndpointContext;
  ai: StudioAssistantRegistry;
  assistant?: WorkflowAssistantController;
  onOpen(id: string): void;
  /** The user asked for a new workflow on another page, such as Home. */
  createRequested?: boolean;
  onCreateRequestHandled?(): void;
  runInputEditors?: StudioWorkflowRunInputEditorContribution[];
}) {
  useStudioTimeZone();
  const client = useQueryClient();
  const may = useMay();
  const mayManage = may(workflowPermissions.manage);
  const address = useStudioRouteLocation();
  const whenActive = useStudioWorkspaceWhenActive();
  const [requested, setRequested] = useState(() => parseWorkflowDefinitionBrowseLocation(address.search));
  const latest = useRef(requested);
  latest.current = requested;
  const [selected, setSelected] = useState(noKeys);
  const [dialog, setDialog] = useState<Dialog | null>(null);
  const [run, setRun] = useState<{ id: number; definition: WorkflowDefinitionSummary } | null>(null);
  const [advancedOpen, setAdvancedOpen] = useState(() => (requested.tagFilters?.length ?? 0) > 0);

  const follow = (next: WorkflowDefinitionBrowseLocation) => { setRequested(next); setSelected(noKeys); actions.clearNotice(); };
  useEffect(() => {
    const update = () => follow(parseWorkflowDefinitionBrowseLocation(window.location.search));
    // The address can have changed while another workspace tab was in front.
    const current = parseWorkflowDefinitionBrowseLocation(window.location.search);
    if (JSON.stringify(latest.current) !== JSON.stringify(current)) follow(current);
    window.addEventListener("popstate", update);
    return () => window.removeEventListener("popstate", update);
  }, []);
  // Reads the address when it runs: until then it can belong to another workspace tab, or miss a change made just before.
  const change = (
    values: Partial<WorkflowDefinitionBrowseLocation> | ((current: WorkflowDefinitionBrowseLocation) => Partial<WorkflowDefinitionBrowseLocation>),
    history: "push" | "replace" = "replace"
  ) => whenActive(() => {
    const current = parseWorkflowDefinitionBrowseLocation(window.location.search);
    const patch = typeof values === "function" ? values(current) : values;
    const next = { ...current, ...patch };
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
  const create = useCreateWorkflow({ context, ai, assistant, folderId, onOpen });
  const { open: openCreate } = create;
  useEffect(() => preloadWhenIdle(WorkflowDefinitionRunAction, MoveWorkflowDefinitionsDialog, WorkflowTagsDialog, WorkflowBulkTagsDialog), []);
  useEffect(() => {
    if (!createRequested) return;
    onCreateRequestHandled?.();
    if (mayManage) openCreate();
  }, [createRequested, mayManage, onCreateRequestHandled, openCreate]);

  // The assistant sees the list only once everything it is told about it is known, so that a change it proposes doesn't go stale by itself.
  const settled = !list.loading && !list.error && !tagCatalog.isLoading && !savedViews.isLoading;
  const appliedView = savedViews.data?.items.find(view => view.id === location.viewId);
  useWorkflowPageAssistant<WorkflowDefinitionBrowseLocation>({
    controller: assistant, clientId: ai.clientId, kind: libraryKind, toolId: "workflow_library_set_list_state", resultType: "workflows.list-state",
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
  const explain = useAiAction(ai, "assistant.workflows.explain-definition");
  const menu = (definition: WorkflowDefinitionSummary): OverflowMenuItem[] => definition.deletedAt ? mayManage ? [
    { id: "restore", label: "Restore", onSelect: () => void actions.restore(definition) },
    { id: "delete-permanently", label: "Delete permanently", destructive: true, onSelect: () => void actions.removePermanently(definition) }
  ] : [] : [
    ...(definition.publishedVersionId && may(workflowPermissions.run) ? [{ id: "run", label: "Run", onSelect: () => setRun(current => ({ id: (current?.id ?? 0) + 1, definition })) }] : []),
    ...(may(workflowPermissions.readRuntime) ? [{ id: "executables", label: "Show executables", onSelect: () => openPath(`/workflows/executables?definition=${encodeURIComponent(definition.id)}`) }] : []),
    ...(canMove ? [{ id: "move", label: "Move to folder", onSelect: () => setDialog({ kind: "move", definitions: [definition] }) }] : []),
    ...(canTag ? [{ id: "tags", label: "Edit tags", onSelect: () => setDialog({ kind: "tags", definitions: [definition] }) }] : []),
    ...(organized ? [
      { id: "favorite", label: definition.favorite ? "Remove from favorites" : "Add to favorites", onSelect: () => void actions.setFavorite(definition, !definition.favorite) }
    ] : []),
    ...(explain ? [{ id: "explain", label: "Explain", onSelect: () => dispatchAiAction(ai, explain, definition) }] : []),
    ...(mayManage ? [{ id: "delete", label: "Delete", destructive: true, onSelect: () => void actions.remove([definition]) }] : [])
  ];

  const unavailable = [tagCatalog, savedViews].filter(item => item.isError);
  const incomplete = unavailable.length > 0 ? {
    message: `${unavailable.length > 1 ? "Tags, permissions and saved views" : tagCatalog.isError ? "Tags and permissions" : "Saved views"} could not be loaded.`,
    onRetry: () => { for (const item of unavailable) void item.refetch(); }
  } : undefined;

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

  const tagFilters = location.tagFilters ?? [];
  const toggleSidebarTag = (tagId: string) => change(current => {
    const existing = current.tagFilters ?? [];
    const active = existing.some(filter => isQuickTagFilter(filter, tagId));
    return {
      tagFilters: active
        ? existing.filter(filter => !isQuickTagFilter(filter, tagId))
        : [...existing, { tagId, operator: "exists" as const }]
    };
  });

  const removeTagFilter = (target: WorkflowTagFilter) => change(current => {
    const existing = current.tagFilters ?? [];
    const matchIndex = existing.findIndex(item => sameTagFilter(item, target));
    if (matchIndex < 0) return {};
    return { tagFilters: existing.filter((_, currentIndex) => currentIndex !== matchIndex) };
  });

  const tagChips: StudioActiveFilterChip[] = organized
    ? tagFilters.map((filter, index) => ({
      id: `tag-${index}-${filter.tagId}-${filter.operator}`,
      label: formatTagFilterChip(filter, tags),
      onRemove: () => removeTagFilter(filter)
    }))
    : [];

  const manageItems: OverflowMenuItem[] | undefined = organized ? [
    ...(permissions.canManageTags ? [{ id: "manage-tags", label: "Manage tags", onSelect: () => openPath("/workflows/tags") }] : []),
    { id: "manage-views", label: "Manage saved views", onSelect: () => openPath("/workflows/views") }
  ] : undefined;

  const folderLabel = location.folderSelection === "all"
    ? "All workflows"
    : location.folderSelection === "unfiled"
      ? "Unfiled"
      : folder.data?.folder.name ?? (folder.isFetching ? "Loading…" : "Unavailable folder");
  const organizeValue = tagFilters.length > 0
    ? `${folderLabel} · ${tagFilters.length} ${tagFilters.length === 1 ? "tag" : "tags"}`
    : folderLabel;

  const sortOptions = [
    { value: "name", label: "Name A–Z" },
    { value: "name-desc", label: "Name Z–A" },
    { value: "modified", label: "Recently modified" }
  ];

  const toolbarEnd = <>
    <StudioToolbarSelect
      label="Sort"
      value={location.sort ?? "name"}
      options={sortOptions}
      onChange={sort => change({ sort: sort as WorkflowLibraryQuery["sort"] })}
    />
    {organized ? (
      <SavedViewPicker
        context={context}
        location={location}
        views={savedViews.data?.items ?? []}
        loading={savedViews.isLoading}
        canShare={savedViews.data?.permissions?.canShareViews === true}
        onApply={next => change(next, "push")}
        onSaveFailed={() => void savedViews.refetch()}
        onSaved={async view => { await savedViews.refetch(); change({ viewId: view.id }); }}
      />
    ) : null}
  </>;

  const filters: StudioCollectionPageFilter[] = [
    { label: "Status", value: location.publicationState ?? "", onChange: value => change({ publicationState: value || undefined }), options: [{ value: "published", label: "Published" }] },
    ...(organized && (tags.length > 0 || tagFilters.length > 0) ? [{
      label: "Tags",
      advanced: true,
      value: tagFilters.length ? "set" : "",
      onChange: () => change({ tagFilters: [] }),
      control: <WorkflowTagFilters tags={tags} filters={tagFilters} onChange={next => change({ tagFilters: next })} />
    }] : [])
  ];

  const tagSidebarItems = (close: () => void): StudioOrganizeItem[] => tags.map(tag => ({
    id: tag.id,
    label: tag.deprecated ? `${tag.name} (retired)` : tag.name,
    selected: tagFilters.some(filter => isQuickTagFilter(filter, tag.id)),
    onSelect: () => {
      toggleSidebarTag(tag.id);
      close();
    }
  }));

  return <>
    <StudioCollectionPage title="Workflow definitions" description="The workflows you design. Open one to edit it."
      resource={{ singular: "workflow", plural: "workflows" }} getKey={definition => definition.id}
      {...list} paging={{ ...list.paging, totalCount }} incomplete={incomplete} notice={actions.notice}
      create={mayManage && !inRecycleBin ? { onCreate: openCreate } : undefined}
      manageItems={manageItems}
      search={{ value: location.search, onChange: search => change({ search }) }}
      views={{
        options: organized ? views : views.filter(view => view.id !== "favorites"),
        value: view,
        onChange: next => change({ listState: next === "deleted" ? "deleted" : "active", favoritesOnly: next === "favorites" }, "push")
      }}
      filters={filters}
      toolbarEnd={toolbarEnd}
      activeChips={tagChips}
      advancedOpen={advancedOpen}
      onAdvancedOpenChange={setAdvancedOpen}
      aside={organized ? {
        label: "Organize",
        value: organizeValue,
        content: close => (
          <StudioOrganizeSidebar label="Organize workflows">
            <WorkflowFolderPanel key={context.baseUrl} context={context} selection={location.folderSelection} selected={folder.data ?? null}
              canManage={permissions.canManageFolders === true} includeDescendants={location.includeDescendants === true}
              onSelect={folderSelection => { change({ folderSelection }, "push"); close(); }} onIncludeDescendants={includeDescendants => change({ includeDescendants })}
              onChanged={() => { void client.invalidateQueries({ queryKey: folderKey }); void lists.refresh(); }} />
            <StudioOrganizeSection
              title="Tags"
              multiSelect
              actions={tags.length > 0 || permissions.canManageTags ? <>
                {tags.length > 0 ? (
                  <StudioButton variant="ghost" size="sm" aria-pressed={advancedOpen} onClick={() => setAdvancedOpen(open => !open)}>
                    Rules
                  </StudioButton>
                ) : null}
                {permissions.canManageTags ? (
                  <StudioIconButton variant="ghost" size="sm" aria-label="Manage tags" onClick={() => openPath("/workflows/tags")}>
                    <Settings size={14} aria-hidden="true" />
                  </StudioIconButton>
                ) : null}
              </> : undefined}
              items={tagSidebarItems(close)}
              empty={
                tagCatalog.isPending
                  ? { label: "Loading tags…" }
                  : tagCatalog.isError
                    ? { label: "Tags unavailable" }
                    : {
                      label: "No tags yet",
                      action: permissions.canManageTags ? { label: "Create", onClick: () => openPath("/workflows/tags") } : undefined
                    }
              }
            />
          </StudioOrganizeSidebar>
        )
      } : undefined}
      onOpen={definition => onOpen(definition.id)}
      rowActions={{ getLabel: definition => definition.name, getItems: menu }}
      selection={!inRecycleBin && (mayManage || canMove || canTag) ? {
        selected, onChange: setSelected, getLabel: definition => definition.name,
        actions: chosen => <>
          {(canMove || canTag) && chosen.length > bulkLimit ? <span>Select at most {bulkLimit} workflows to move or tag them.</span> : null}
          {canMove ? <StudioButton disabled={actions.busy || chosen.length > bulkLimit} onClick={() => setDialog({ kind: "move", definitions: chosen })}>Move to folder</StudioButton> : null}
          {canTag ? <StudioButton disabled={actions.busy || chosen.length > bulkLimit} onClick={() => setDialog({ kind: "tags", definitions: chosen })}>Edit tags</StudioButton> : null}
          {mayManage ? <StudioButton variant="danger" disabled={actions.busy} onClick={() => void actions.remove(chosen)}>{actions.busy ? "Deleting…" : "Delete"}</StudioButton> : null}
        </>
      } : undefined}
      empty={{ icon: <Workflow size={20} />, description: !mayManage ? "Creating a workflow requires workflow design access." : folderId ? "Create a workflow here, or move workflows to this folder." : "Create a workflow to automate a process." }}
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

  function columns(): StudioCollectionPageColumn<WorkflowDefinitionSummary>[] {
    const shown = location.columns ?? [];
    const optional = (column: string) => ({ shown: shown.includes(column), onChange: (show: boolean) => change({ columns: show ? [...shown, column] : shown.filter(item => item !== column) }) });
    return [
      { id: "name", header: "Name", render: definition => <>
        <StudioLink className="studio-row-link" href={definitionPath(definition.id)} navigateToStudioPath={() => onOpen(definition.id)}>{definition.name}</StudioLink>
        {definition.favorite ? <Star className="wf-definition-favorite" size={14} fill="currentColor" role="img" aria-label="Favorite" /> : null}
      </>, detail: definition => definition.description ? <span className="wf-definition-description">{definition.description}</span> : null },
      { id: "version", header: "Version", render: versionText },
      ...(organized ? [
        { id: "tags", header: "Tags", optional: optional("tags"), render: (definition: WorkflowDefinitionSummary) => tagNames(definition, tags) || "No tags" },
        { id: "location", header: "Folder", optional: optional("location"), render: (definition: WorkflowDefinitionSummary) => definition.folderBreadcrumb?.map(item => item.name).join(" / ") || "Unfiled" }
      ] : []),
      inRecycleBin ? { id: "deleted", header: "Deleted", render: definition => <StudioTimestamp value={definition.deletedAt} format="short" /> }
        : { id: "modified", header: "Modified", render: definition => <StudioTimestamp value={definition.lastModifiedAt} format="short" /> },
      { id: "id", header: "Definition ID", priority: "low", render: definition => <CopyableIdentifier label="Definition ID" labelPlacement="external" value={definition.id} /> },
      { id: "status", header: "Status", kind: "status", render: definition => <DefinitionStatus definition={definition} /> }
    ];
  }
}

function isQuickTagFilter(filter: WorkflowTagFilter, tagId: string): boolean {
  return filter.tagId === tagId && filter.operator === "exists";
}

function sameTagFilter(left: WorkflowTagFilter, right: WorkflowTagFilter): boolean {
  if (left.tagId !== right.tagId || left.operator !== right.operator) return false;
  const leftValues = left.valueIds ?? [];
  const rightValues = right.valueIds ?? [];
  return leftValues.length === rightValues.length && leftValues.every((value, index) => value === rightValues[index]);
}

function formatTagFilterChip(filter: WorkflowTagFilter, tags: readonly WorkflowTag[]): string {
  const tag = tags.find(item => item.id === filter.tagId);
  const tagName = tag?.name ?? "Unavailable tag";
  if (filter.operator === "exists") return `Tag: ${tagName}`;
  if (filter.operator === "missing") return `Tag: Without ${tagName}`;
  if (comparesTagValues(filter.operator)) {
    const valueLabels = (filter.valueIds ?? []).map(valueId => tag?.values.find(item => item.id === valueId)?.name ?? valueId);
    const valuesText = valueLabels.length > 0 ? valueLabels.join(", ") : "pending";
    if (filter.operator === "none") return `Tag: ${tagName} ≠ ${valuesText}`;
    if (filter.operator === "all") return `Tag: ${tagName} = all (${valuesText})`;
    return `Tag: ${tagName} = ${valuesText}`;
  }
  return `Tag: ${tagName}`;
}

/** What runs decides the status. A published workflow keeps its draft, which only counts once it differs. */
function DefinitionStatus({ definition }: { definition: WorkflowDefinitionSummary }) {
  if (definition.deletedAt) return <StatusChip tone="neutral">Deleted</StatusChip>;
  return <span className="wf-definition-status">
    {definition.publicationState === "published" ? <StatusChip tone="success">Published</StatusChip>
      : definition.publicationState === "retracted" ? <StatusChip tone="warning">Retracted</StatusChip>
      : definition.publicationState === "retired" ? <StatusChip tone="neutral">Retired</StatusChip> : null}
    {definition.draftId && (definition.publicationState !== "published" || definition.hasUnpublishedChanges) ? <StatusChip tone="info">Draft</StatusChip> : null}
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
