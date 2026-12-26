import React, { useId, useImperativeHandle, useRef, useState } from "react";
import { ChevronDown, CircleX, Columns3, Plus, RefreshCw, Search } from "lucide-react";
import { AdvancedSection } from "../disclosure/AdvancedSection";
import { OverflowMenu } from "../disclosure/OverflowMenu";
import { PeerViewSwitch } from "../disclosure/PeerViewSwitch";
import type { OverflowMenuItem } from "../disclosure/types";
import { StudioAlert } from "../feedback/FeedbackStates";
import { StudioButton } from "../forms/Button";
import { StudioField } from "../forms/Field";
import { StudioSearchInput } from "../forms/SearchInput";
import { StudioCollectionEmptyState, StudioCollectionFooter, StudioCollectionToolbar, StudioPage, StudioPageHeader, StudioResultState, StudioTableContainer } from "../layout/Page";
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
  /** Puts a filter that few users need under "More filters". */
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
  create?: { onCreate(): void; disabled?: boolean };
  /** Searches as the user types. */
  search?: { value: string; onChange(value: string): void; inputRef?: React.Ref<HTMLInputElement> };
  filters?: readonly StudioCollectionPageFilter[];
  /** Named parts of the list, such as "Mine" and "All". The first is the one the page starts with. A search and filters keep their values in another view. `empty` says what it means that a view has no items. */
  views?: { value: string; options: { id: string; label: string; empty?: string }[]; onChange(id: string): void };
  /** A panel beside the list that narrows it, such as a folder tree. `value` names the chosen part. On a small screen a button with that name opens the panel, and `content` closes it with `close` once the user has chosen. */
  aside?: { label: string; value: string; content(close: () => void): React.ReactNode };
  onOpen?(item: T): void;
  /** A menu at the end of each row, left out of a row without actions. The label names the item. */
  rowActions?: { getLabel(item: T): string; getItems(item: T): OverflowMenuItem[] };
  selection?: StudioCollectionPageSelection<T>;
  /** The title defaults to "No … yet". */
  empty: { icon: React.ReactNode; title?: string; description: string };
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

/**
 * A page that lists one kind of resource. The caller supplies data and actions; the page owns the layout, the
 * loading, empty, no-match and error states, and the phone layout.
 */
export function StudioCollectionPage<T>({
  title, description, resource, items, getKey, columns, loading, error, onRefresh, create, search, filters = [], views, aside, onOpen, rowActions, selection, empty, truncated, paging, incomplete, notice
}: StudioCollectionPageProps<T>) {
  const titleId = useId();
  const pageRef = useFocusOnOpen();
  const { singular, plural } = resource;
  const createButton = create ? <StudioButton variant="primary" onClick={create.onCreate} disabled={create.disabled}>
    <Plus size={16} aria-hidden="true" />New {singular}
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
  const noticeRef = useNoticeInView(notice);
  useImperativeHandle(search?.inputRef, () => searchRef.current!);
  const retryButton = <StudioButton ref={retryRef} onClick={() => { keepFocus(); void onRefresh(); }} disabled={loading}><RefreshCw size={16} aria-hidden="true" />Try again</StudioButton>;
  const failure = `${capitalize(plural)} could not be loaded`;
  const hasItems = items.length > 0;
  const count = (value: number) => `${value.toLocaleString()} ${value === 1 ? singular : plural}`;
  const filtered = filters.some(filter => filter.value);
  const advanced = filters.filter(filter => filter.advanced);
  const optionalColumns = columns.filter(column => column.optional);
  const clear = () => {
    (searchRef.current ?? resultsRef.current)?.focus();
    search?.onChange("");
    for (const filter of filters) filter.onChange("");
  };
  const summary = truncated ? `First ${items.length} ${plural}.${search ? " Search to find others." : ""}`
    : paging?.totalCount !== undefined && paging.totalCount > items.length ? `${items.length.toLocaleString()} of ${count(paging.totalCount)}`
    : paging?.onLoadMore ? `${count(items.length)} loaded`
    : count(items.length);

  const chosen = selection ? items.filter(item => selection.selected.has(getKey(item)) && canSelect(selection, item)) : [];

  return <StudioPage ref={pageRef} tabIndex={-1} aria-labelledby={titleId} onFocus={onFocus}>
    <StudioPageHeader title={title} titleId={titleId} headingLevel={2} description={description} actions={createButton}
      refresh={{ id: title, label: `Refresh ${plural}`, onRefresh, refreshing: loading, autoRefresh: true }} />
    {views ? <div className="studio-collection-views">
      <PeerViewSwitch ariaLabel={`${capitalize(plural)} views`} value={views.value} onChange={views.onChange} views={views.options} />
    </div> : null}
    {search || filters.length > 0 || optionalColumns.length > 0 ? <StudioCollectionToolbar role="search" aria-label={capitalize(plural)}>
      {search ? <StudioSearchInput ref={searchRef} aria-label={`Search ${plural}`} placeholder={`Search ${plural}`}
        value={search.value} onChange={event => search.onChange(event.currentTarget.value)} /> : null}
      {filters.filter(filter => !filter.advanced).map(filter => <CollectionFilter key={filter.label} filter={filter} />)}
      {filtered && hasItems ? <StudioButton onClick={clear}>Clear filters</StudioButton> : null}
      {optionalColumns.length > 0 ? <div className="studio-collection-columns">
        <OverflowMenu ariaLabel="Columns" triggerText="Columns" triggerIcon={<Columns3 size={16} aria-hidden="true" />} items={optionalColumns.map(({ id, header, optional }) => ({
          id, label: header, selection: { type: "checkbox", checked: optional!.shown }, onSelect: () => optional!.onChange(!optional!.shown)
        }))} />
      </div> : null}
    </StudioCollectionToolbar> : null}
    {advanced.length > 0 ? <AdvancedSection label="More filters" setCount={advanced.filter(filter => filter.value).length}
      defaultOpen={advanced.some(filter => filter.value)} allowCollapseWhenSet>
      <StudioCollectionToolbar>{advanced.map(filter => <CollectionFilter key={filter.label} filter={filter} />)}</StudioCollectionToolbar>
    </AdvancedSection> : null}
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
        <div ref={resultsRef} role="group" aria-labelledby={titleId} tabIndex={-1} onClickCapture={rememberClicked}>
          {hasItems || loading ? <CollectionTable {...{ title, items, getKey, columns: columns.filter(column => column.optional?.shown !== false), onOpen: open, rowActions, selection }} loadingLabel={`Loading ${plural}`} />
            : error ? <StudioTableContainer>
                <StudioResultState headingLevel={3} tone="danger" icon={<CircleX size={20} />} title={failure} description={error} actions={retryButton} />
              </StudioTableContainer>
            : filtered || search?.value.trim() ? <StudioCollectionEmptyState headingLevel={3} icon={<Search size={20} />} title={`No ${plural} match your ${filtered ? "filters" : "search"}`}
                description={filtered ? "Change or clear the filters." : "Try a different name."}
                actions={<StudioButton onClick={clear}>{filtered ? "Clear filters" : "Clear search"}</StudioButton>} />
            : views && views.value !== views.options[0].id ? <StudioCollectionEmptyState headingLevel={3} icon={empty.icon} title={`No ${plural} in this view`} description={views.options.find(view => view.id === views.value)?.empty ?? "Choose another view to see the rest."} />
            : <StudioCollectionEmptyState headingLevel={3} icon={empty.icon} title={empty.title ?? `No ${plural} yet`} description={empty.description} actions={createButton} />}
        </div>
        {hasItems ? <StudioCollectionFooter summary={<span role="status">{summary}</span>}
          loadMore={paging?.onLoadMore ? { hasMore: !loading, busy: paging.loadingMore, onLoadMore: () => { keepFocus(items.length); paging.onLoadMore?.(); } } : undefined} /> : null}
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
  return <StudioField label={filter.label}>
    <select value={filter.value} onChange={event => filter.onChange(event.currentTarget.value)}>
      <option value="">All</option>
      {filter.options.map(option => <option key={option.value} value={option.value}>{option.label}</option>)}
    </select>
  </StudioField>;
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
