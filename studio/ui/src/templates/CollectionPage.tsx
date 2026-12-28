import React, { useId, useImperativeHandle, useRef, useState } from "react";
import { ChevronDown, CircleX, Columns3, Plus, RefreshCw, Search, SlidersHorizontal } from "lucide-react";
import { PeerViewSwitch } from "../disclosure/PeerViewSwitch";
import type { OverflowMenuItem } from "../disclosure/types";
import { StudioAlert } from "../feedback/FeedbackStates";
import { StudioButton } from "../forms/Button";
import { StudioField } from "../forms/Field";
import { StudioSearchInput } from "../forms/SearchInput";
import { StudioActiveFiltersBar, type StudioActiveFilterChip } from "../layout/ActiveFiltersBar";
import { StudioCollectionEmptyState, StudioCollectionFooter, StudioCollectionToolbar, StudioPage, StudioPageHeader, StudioResultState, StudioTableContainer } from "../layout/Page";
import { tabElementIds, type StudioTabsVariant } from "../layout/Tabs";
import { StudioToolbarMenu, StudioToolbarSelect } from "../layout/ToolbarControls";
import { canSelect, CollectionTable } from "./CollectionTable";
import { useFocusAfterLoad } from "./useFocusAfterLoad";
import { useFocusOnOpen } from "./useFocusOnOpen";
import { useNoticeInView } from "./useNoticeInView";
import { useReturnToRow } from "./useReturnToRow";
import "./CollectionPage.css";

export interface StudioCollectionPageColumn<T> {
  id: string;
  header: string;
  render(item: T): React.ReactNode;
  /** A status stays beside the name on a phone. Numbers align right. */
  kind?: "status" | "number";
  /** Low-priority columns are left out where space is short. */
  priority?: "low";
  /** A quieter second line under the name. Only the first column shows it. */
  detail?(item: T): React.ReactNode;
  /** The user chooses whether to see this column, in a "Columns" menu beside the filters. Not for the first column. */
  optional?: { shown: boolean; onChange(shown: boolean): void };
}

/** Narrows the list to one value of a property. An empty value shows all items. */
export type StudioCollectionPageFilter = {
  label: string;
  value: string;
  onChange(value: string): void;
  /** Puts a filter that few users need inside the on-demand Filters panel. */
  advanced?: boolean;
} & (
  | { options: readonly { value: string; label: string }[] }
  /** A value that the user types, for a property without a fixed set of choices. Applies on Enter and on leaving the field. */
  | { input: "text" | "datetime-local" }
  /** The module's own control, such as a picker that searches the server. It reports through its own handlers. */
  | { control: React.ReactNode }
);

/** Lets the user choose several items and act on them together. The keys are those of `getKey`. */
export interface StudioCollectionPageSelection<T> {
  selected: ReadonlySet<string>;
  onChange(selected: ReadonlySet<string>): void;
  getLabel(item: T): string;
  /** Leave out items that none of the actions apply to. */
  canSelect?(item: T): boolean;
  /** The buttons that act on the selected items, shown while there are any. An item that a refresh took away is no longer among them. */
  actions(selected: T[]): React.ReactNode;
}

export interface StudioCollectionPageProps<T> {
  title: string;
  description?: string;
  /** Optional inline breadcrumb trail rendered inside `StudioPageHeader`. */
  breadcrumbs?: React.ReactNode;
  /** Lower-case names of one and several items. The template words its buttons, states and counts with them. */
  resource: { singular: string; plural: string };
  items: readonly T[];
  getKey(item: T): string;
  /** The first column names the item. */
  columns: readonly StudioCollectionPageColumn<T>[];
  loading: boolean;
  /** Why the last load failed, in words for the user. */
  error?: string | null;
  /** Reloads with the current search. Used by the refresh control and by Try again. */
  onRefresh(): void | Promise<void>;
  /** Shows the page's primary action, "New" plus the resource name. */
  create?: { onCreate(): void; disabled?: boolean; label?: string; buttonRef?: React.Ref<HTMLButtonElement> };
  /** Secondary actions placed to the left of the rightmost primary CTA. */
  secondaryActions?: React.ReactNode;
  /** Management menu items rendered as a `Manage` menu to the left of the rightmost primary CTA. */
  manageItems?: readonly OverflowMenuItem[];
  /** Accessible and visible label for the `manageItems` menu trigger (default: "Manage"). */
  manageLabel?: string;
  /** Searches as the user types. */
  search?: { value: string; onChange(value: string): void; inputRef?: React.Ref<HTMLInputElement>; placeholder?: string; ariaLabel?: string };
  filters?: readonly StudioCollectionPageFilter[];
  /** Presentation and persistence controls (such as Sort or Saved views) placed at the trailing end of the toolbar. */
  toolbarEnd?: React.ReactNode;
  /** Additional active filter chips rendered alongside auto-derived filter chips in `StudioActiveFiltersBar`. */
  activeChips?: readonly StudioActiveFilterChip[];
  /** Label for the inline advanced filters trigger button (default: "Filters"). */
  advancedFilterLabel?: string;
  /** Controlled open state of the on-demand advanced filters panel. */
  advancedOpen?: boolean;
  onAdvancedOpenChange?(open: boolean): void;
  /** Named parts of the list, such as "Mine" and "All". The first is the one the page starts with. A search and filters keep their values in another view. `empty` and `emptyTitle` say what it means that a view has no items. */
  views?: { value: string; options: { id: string; label: string; empty?: React.ReactNode; emptyTitle?: string }[]; onChange(id: string): void; variant?: StudioTabsVariant };
  /** A panel beside the list that narrows it, such as a folder tree. `value` names the chosen part. On a small screen a button with that name opens the panel, and `content` closes it with `close` once the user has chosen. */
  aside?: { label: string; value: string; content(close: () => void): React.ReactNode };
  onOpen?(item: T): void;
  /** Accessible label for an interactive row, when tests or assistive tech expect an explicit row name. */
  getRowLabel?(item: T): string;
  /** Optional native tooltip summary for a table row. */
  getRowTitle?(item: T): string;
  /** A menu at the end of each row, left out of a row without actions. The label names the item. */
  rowActions?: { getLabel(item: T): string; getItems(item: T): OverflowMenuItem[] };
  selection?: StudioCollectionPageSelection<T>;
  /** The title defaults to "No … yet". */
  empty: { icon: React.ReactNode; title?: string; description: React.ReactNode; actions?: React.ReactNode };
  /** Custom full-page error state when no items are shown (e.g. expired continuation or access boundary). */
  errorState?: { title: string; description: React.ReactNode; retryLabel?: string; onRetry(): void };
  /** Optional custom footer rendered only when items are present (e.g. cursor pagination with page size). */
  footer?: React.ReactNode;
  /** The server returned only the first items and has no next part, so the count is not the total. */
  truncated?: boolean;
  /** For a list the server returns in parts. Leave out `totalCount` when the server doesn't tell it, and `onLoadMore` when every item is loaded. */
  paging?: { totalCount?: number; loadingMore?: boolean; onLoadMore?(): void };
  /** Something beside the items could not be loaded, such as the tags to filter by. The list still works. */
  incomplete?: { message: string; onRetry(): void };
  /** Feedback about the last action on an item, such as a failed test. Leave it out while there is none: the page scrolls to it when it appears. */
  notice?: React.ReactNode;
}

const capitalize = (text: string) => text.charAt(0).toUpperCase() + text.slice(1);

function isEmptyOptionsFilter(filter: StudioCollectionPageFilter): boolean {
  if (!("options" in filter) || filter.value) return false;
  return filter.options.filter(option => option.value !== "").length === 0;
}

/**
 * A page that lists one kind of resource. The caller supplies data and actions; the page owns the layout, the
 * loading, empty, no-match and error states, and the phone layout.
 */
export function StudioCollectionPage<T>({
  title,
  description,
  breadcrumbs,
  resource,
  items,
  getKey,
  columns,
  loading,
  error,
  onRefresh,
  create,
  secondaryActions,
  manageItems,
  manageLabel,
  search,
  filters = [],
  toolbarEnd,
  activeChips,
  advancedFilterLabel = "Filters",
  advancedOpen,
  onAdvancedOpenChange,
  views,
  aside,
  onOpen,
  getRowLabel,
  getRowTitle,
  rowActions,
  selection,
  empty,
  errorState,
  footer,
  truncated,
  paging,
  incomplete,
  notice
}: StudioCollectionPageProps<T>) {
  const titleId = useId();
  const advancedPanelId = useId();
  const viewsId = useId();
  const pageRef = useFocusOnOpen();
  const { singular, plural } = resource;
  const createLabel = create?.label ?? `New ${singular}`;
  const createButton = create ? <StudioButton ref={create.buttonRef} variant="primary" onClick={create.onCreate} disabled={create.disabled}>
    <Plus size={16} aria-hidden="true" />{createLabel}
  </StudioButton> : null;
  const emptyCreateButton = create ? <StudioButton variant="primary" size="lg" onClick={create.onCreate} disabled={create.disabled}>
    <Plus size={16} aria-hidden="true" />{createLabel}
  </StudioButton> : null;
  const { retryRef, resultsRef, keepFocus, onFocus } = useFocusAfterLoad(loading || paging?.loadingMore === true, items.length);
  const rememberOpened = useReturnToRow(resultsRef, items.map(getKey), loading);
  const open = onOpen && ((item: T) => { rememberOpened(getKey(item)); onOpen(item); });
  // A link or a menu of the module in the row can open the item without `onOpen`.
  const rememberClicked = (event: React.MouseEvent) => {
    const row = event.target instanceof Element ? event.target.closest<HTMLTableRowElement>("tbody tr") : null;
    const item = row && items[row.sectionRowIndex];
    if (item) rememberOpened(getKey(item));
  };
  const searchRef = useRef<HTMLInputElement>(null);
  const toolbarRef = useRef<HTMLDivElement>(null);
  const filtersTriggerRef = useRef<HTMLButtonElement>(null);
  const noticeRef = useNoticeInView(notice);
  useImperativeHandle(search?.inputRef, () => searchRef.current!);
  const retryButton = <StudioButton ref={retryRef} onClick={() => { keepFocus(); void onRefresh(); }} disabled={loading}><RefreshCw size={16} aria-hidden="true" />Try again</StudioButton>;
  const failure = `${capitalize(plural)} could not be loaded`;
  const hasItems = items.length > 0;
  const count = (value: number) => `${value.toLocaleString()} ${value === 1 ? singular : plural}`;

  const visibleFilters = filters.filter(filter => !isEmptyOptionsFilter(filter));
  const primaryFilters = visibleFilters.filter(filter => !filter.advanced);
  const advancedFilters = visibleFilters.filter(filter => filter.advanced);
  const activeAdvancedCount = advancedFilters.filter(filter => Boolean(filter.value)).length;
  const hasAdvancedFilters = advancedFilters.length > 0;
  const [hadAdvancedFilters, setHadAdvancedFilters] = useState(hasAdvancedFilters);
  const [uncontrolledAdvancedOpen, setUncontrolledAdvancedOpen] = useState(() => activeAdvancedCount > 0);
  if (hasAdvancedFilters !== hadAdvancedFilters) {
    setHadAdvancedFilters(hasAdvancedFilters);
    if (hasAdvancedFilters && activeAdvancedCount > 0) {
      setUncontrolledAdvancedOpen(true);
    }
  }
  const isAdvancedOpen = advancedOpen ?? uncontrolledAdvancedOpen;
  const setAdvancedOpen = (next: boolean) => {
    if (advancedOpen === undefined) setUncontrolledAdvancedOpen(next);
    onAdvancedOpenChange?.(next);
  };

  const customChipIds = new Set(activeChips?.map(chip => chip.id) ?? []);
  const filterChips: StudioActiveFilterChip[] = filters.flatMap(filter => {
    if (!filter.value) return [];
    const id = `filter:${filter.label}`;
    if (customChipIds.has(id)) return [];
    if ("options" in filter) {
      const optionLabel = filter.options.find(option => option.value === filter.value)?.label ?? filter.value;
      return [{ id, label: `${filter.label}: ${optionLabel}`, onRemove: () => filter.onChange("") }];
    }
    if ("input" in filter) {
      return [{ id, label: `${filter.label}: ${filter.value}`, onRemove: () => filter.onChange("") }];
    }
    return [];
  });
  const resolvedActiveChips: readonly StudioActiveFilterChip[] = [...filterChips, ...(activeChips ?? [])];
  const filtered = filters.some(filter => Boolean(filter.value)) || (activeChips !== undefined && activeChips.length > 0);

  const optionalColumns = columns.filter(column => column.optional);
  const showToolbarStart = Boolean(search || primaryFilters.length > 0 || advancedFilters.length > 0);
  const showToolbarEnd = Boolean(toolbarEnd || optionalColumns.length > 0);
  const showToolbar = showToolbarStart || showToolbarEnd;

  const restoreFilterFocus = () =>
    searchRef.current
    ?? filtersTriggerRef.current
    ?? toolbarRef.current?.querySelector<HTMLElement>("select:not(:disabled), input:not(:disabled), button:not(:disabled)")
    ?? resultsRef.current;

  const clearFilters = () => {
    for (const filter of filters) filter.onChange("");
    for (const chip of activeChips ?? []) chip.onRemove();
  };
  const clearAll = () => {
    (searchRef.current ?? resultsRef.current)?.focus();
    search?.onChange("");
    clearFilters();
  };
  const summary = truncated ? `First ${items.length} ${plural}.${search ? " Search to find others." : ""}`
    : paging?.totalCount !== undefined && paging.totalCount > items.length ? `${items.length.toLocaleString()} of ${count(paging.totalCount)}`
    : paging?.onLoadMore ? `${count(items.length)} loaded`
    : count(items.length);

  // The address can name a view that this user isn't offered, so that no tab names the results.
  const viewIndex = views?.options.findIndex(view => view.id === views.value) ?? -1;
  const viewPanel = viewIndex >= 0 ? tabElementIds(viewsId, viewIndex) : undefined;

  const chosen = selection ? items.filter(item => selection.selected.has(getKey(item)) && canSelect(selection, item)) : [];
  const footerTotalCount = hasItems ? Math.max(items.length, paging?.totalCount ?? items.length) : 0;

  return <StudioPage ref={pageRef} tabIndex={-1} aria-labelledby={titleId} onFocus={onFocus}>
    <StudioPageHeader
      title={title}
      titleId={titleId}
      headingLevel={2}
      breadcrumbs={breadcrumbs}
      description={description}
      secondaryActions={secondaryActions}
      manageItems={manageItems}
      manageLabel={manageLabel}
      actions={createButton}
      refresh={{ id: title, label: `Refresh ${plural}`, onRefresh, refreshing: loading, autoRefresh: true }}
    />
    {views ? <div className="studio-collection-views">
      <PeerViewSwitch
        baseId={viewsId}
        ariaLabel={`${capitalize(plural)} views`}
        variant={views.variant ?? "underline"}
        value={views.value}
        onChange={views.onChange}
        views={views.options}
      />
    </div> : null}
    {showToolbar ? <StudioCollectionToolbar ref={toolbarRef} role="search" aria-label={capitalize(plural)}>
      {showToolbarStart ? <div className="studio-collection-toolbar-start">
        {search ? <StudioSearchInput ref={searchRef} aria-label={search.ariaLabel ?? `Search ${plural}`} placeholder={search.placeholder ?? `Search ${plural}`}
          value={search.value} onChange={event => search.onChange(event.currentTarget.value)} /> : null}
        {primaryFilters.map(filter => <CollectionFilter key={filter.label} filter={filter} />)}
        {advancedFilters.length > 0 ? <StudioButton
          ref={filtersTriggerRef}
          className="studio-collection-filters-trigger"
          aria-expanded={isAdvancedOpen}
          aria-controls={advancedPanelId}
          aria-label={activeAdvancedCount > 0 ? `${advancedFilterLabel} (${activeAdvancedCount})` : advancedFilterLabel}
          data-active={activeAdvancedCount > 0 ? "true" : undefined}
          onClick={() => setAdvancedOpen(!isAdvancedOpen)}
        >
          <SlidersHorizontal size={14} aria-hidden="true" />
          <span>{advancedFilterLabel}</span>
          {activeAdvancedCount > 0 ? <span className="studio-collection-filters-count" aria-hidden="true">{activeAdvancedCount}</span> : null}
        </StudioButton> : null}
      </div> : null}
      {showToolbarEnd ? <div className="studio-collection-toolbar-end">
        {toolbarEnd}
        {optionalColumns.length > 0 ? <div className="studio-collection-columns">
          <StudioToolbarMenu
            label="Columns"
            icon={<Columns3 size={15} aria-hidden="true" />}
            align="end"
            items={optionalColumns.map(({ id, header, optional }) => ({
              id, label: header, selection: { type: "checkbox", checked: optional!.shown }, onSelect: () => optional!.onChange(!optional!.shown)
            }))}
          />
        </div> : null}
      </div> : null}
    </StudioCollectionToolbar> : null}
    {advancedFilters.length > 0 && isAdvancedOpen ? <div id={advancedPanelId} className="studio-collection-advanced-panel" role="region" aria-label={advancedFilterLabel}>
      <StudioCollectionToolbar className="studio-collection-advanced-toolbar">
        {advancedFilters.map(filter => <CollectionFilter key={filter.label} filter={filter} />)}
      </StudioCollectionToolbar>
    </div> : null}
    <StudioActiveFiltersBar
      chips={resolvedActiveChips}
      onClearAll={clearFilters}
      clearAllLabel="Clear filters"
      restoreFocusTo={restoreFilterFocus}
    />
    {selection && chosen.length > 0 ? <div className="studio-collection-selection" role="group" aria-label={`Selected ${plural}`}>
      <span role="status">{count(chosen.length)} selected</span>
      {selection.actions(chosen)}
      <StudioButton variant="ghost" onClick={() => selection.onChange(new Set())}>Clear selection</StudioButton>
    </div> : null}
    {incomplete ? <StudioAlert tone="danger"><div className="studio-page-alert">
      <span>{incomplete.message}</span><StudioButton onClick={incomplete.onRetry}>Try again</StudioButton>
    </div></StudioAlert> : null}
    {notice ? <div ref={noticeRef} className="studio-page-notice" tabIndex={-1}>{notice}</div> : null}
    {error && hasItems ? <StudioAlert tone="danger"><div className="studio-page-alert"><span>{failure}. {error}</span>{retryButton}</div></StudioAlert> : null}
    <div className="studio-collection-body" data-aside={aside ? "" : undefined}>
      {aside ? <CollectionAside {...aside} /> : null}
      <div className="studio-collection-main">
        <div ref={resultsRef} {...(viewPanel ? { role: "tabpanel", id: viewPanel.panelId, "aria-labelledby": viewPanel.tabId } : { role: "group", "aria-labelledby": titleId })}
          tabIndex={-1} onClickCapture={rememberClicked}>
          {hasItems || loading ? <CollectionTable {...{ title, items, getKey, columns: columns.filter(column => column.optional?.shown !== false), onOpen: open, getRowLabel, getRowTitle, rowActions, selection }} loadingLabel={`Loading ${plural}`} />
            : errorState ? <StudioTableContainer>
                <StudioResultState headingLevel={3} tone="danger" icon={<CircleX size={20} />} title={errorState.title} description={errorState.description}
                  actions={<StudioButton ref={retryRef} onClick={() => { keepFocus(); errorState.onRetry(); }} disabled={loading}><RefreshCw size={16} aria-hidden="true" />{errorState.retryLabel ?? "Try again"}</StudioButton>} />
              </StudioTableContainer>
            : error ? <StudioTableContainer>
                <StudioResultState headingLevel={3} tone="danger" icon={<CircleX size={20} />} title={failure} description={error} actions={retryButton} />
              </StudioTableContainer>
            : filtered || search?.value.trim() ? <StudioCollectionEmptyState headingLevel={3} icon={<Search size={20} />} title={`No ${plural} match your ${filtered ? "filters" : "search"}`}
                description={filtered ? "Change or clear the filters." : "Try a different name."}
                actions={<StudioButton onClick={clearAll}>{filtered ? "Clear filters" : "Clear search"}</StudioButton>} />
            : views && views.value !== views.options[0].id ? (() => {
                const activeView = views.options.find(view => view.id === views.value);
                return <StudioCollectionEmptyState headingLevel={3} icon={empty.icon} title={activeView?.emptyTitle ?? `No ${plural} in this view`} description={activeView?.empty ?? "Choose another view to see the rest."} />;
              })()
            : <StudioCollectionEmptyState headingLevel={3} icon={empty.icon} title={empty.title ?? `No ${plural} yet`} description={empty.description}
                actions={emptyCreateButton || empty.actions ? <>{emptyCreateButton}{empty.actions}</> : undefined} />}
        </div>
        {footer !== undefined ? (hasItems ? footer : null) : <StudioCollectionFooter
          totalCount={footerTotalCount}
          summary={<span role="status">{summary}</span>}
          loadMore={paging?.onLoadMore ? { hasMore: !loading, busy: paging.loadingMore, onLoadMore: () => { keepFocus(items.length); paging.onLoadMore?.(); } } : undefined}
        />}
      </div>
    </div>
  </StudioPage>;
}

function CollectionAside({ label, value, content }: NonNullable<StudioCollectionPageProps<unknown>["aside"]>) {
  const contentId = useId();
  const toggleRef = useRef<HTMLButtonElement>(null);
  const [open, setOpen] = useState(false);
  const close = () => {
    if (!open) return;
    setOpen(false);
    toggleRef.current?.focus();
  };
  return <aside className="studio-collection-aside" aria-label={label}>
    <StudioButton ref={toggleRef} className="studio-collection-aside-toggle" aria-expanded={open} aria-controls={contentId} onClick={() => setOpen(!open)}>
      {label}: {value}<ChevronDown size={16} aria-hidden="true" />
    </StudioButton>
    <div id={contentId} className="studio-collection-aside-content" data-open={open || undefined}>{content(close)}</div>
  </aside>;
}

function CollectionFilter({ filter }: { filter: StudioCollectionPageFilter }) {
  if ("control" in filter) return <>{filter.control}</>;
  if ("input" in filter) return <TypedFilter label={filter.label} type={filter.input} value={filter.value} onApply={filter.onChange} />;
  return <StudioToolbarSelect
    label={filter.label}
    value={filter.value}
    options={filter.options}
    allLabel="All"
    onChange={filter.onChange}
  />;
}

/** Half an ID or date selects nothing, so this waits until the user is done. */
function TypedFilter({ label, type, value, onApply }: { label: string; type: string; value: string; onApply(value: string): void }) {
  const [draft, setDraft] = useState(value);
  const [applied, setApplied] = useState(value);
  if (applied !== value) { setApplied(value); setDraft(value); }
  const apply = () => { if (draft.trim() !== value) onApply(draft.trim()); };
  return <StudioField label={label}>
    <input type={type} value={draft} onChange={event => setDraft(event.currentTarget.value)} onBlur={apply}
      onKeyDown={event => { if (event.key === "Enter") apply(); }} />
  </StudioField>;
}
