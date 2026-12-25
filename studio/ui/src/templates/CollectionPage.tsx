import React, { useEffect, useId, useImperativeHandle, useRef } from "react";
import { CircleX, Plus, RefreshCw, Search } from "lucide-react";
import { OverflowMenu } from "../disclosure/OverflowMenu";
import { PeerViewSwitch } from "../disclosure/PeerViewSwitch";
import type { OverflowMenuItem } from "../disclosure/types";
import { studioRowInteraction } from "../data-grid/rowInteraction";
import { StudioAlert } from "../feedback/FeedbackStates";
import { StudioButton } from "../forms/Button";
import { StudioField } from "../forms/Field";
import { StudioSearchInput } from "../forms/SearchInput";
import { StudioCollectionEmptyState, StudioCollectionFooter, StudioCollectionToolbar, StudioPage, StudioPageHeader, StudioResultState, StudioTableContainer } from "../layout/Page";
import "./CollectionPage.css";

export interface StudioCollectionPageColumn<T> {
  id: string;
  header: string;
  render(item: T): React.ReactNode;
  /** A status stays beside the name on a phone. Numbers align right. */
  kind?: "status" | "number";
  /** Low-priority columns are left out where space is short. */
  priority?: "low";
}

/** Narrows the list to one value of a property. An empty value shows all items. */
export interface StudioCollectionPageFilter {
  label: string;
  value: string;
  options: readonly { value: string; label: string }[];
  onChange(value: string): void;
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
  /** Named parts of the list, such as "Mine" and "All". The first is the one the page starts with. A search and filters keep their values in another view. */
  views?: { value: string; options: { id: string; label: string }[]; onChange(id: string): void };
  onOpen?(item: T): void;
  /** A menu at the end of each row. The label names the item. */
  rowActions?: { getLabel(item: T): string; getItems(item: T): OverflowMenuItem[] };
  empty: { icon: React.ReactNode; description: string };
  /** The server returned only the first items and has no next part, so the count is not the total. */
  truncated?: boolean;
  /** For a list the server returns in parts. Leave out `totalCount` when the server doesn't tell it, and `onLoadMore` when every item is loaded. */
  paging?: { totalCount?: number; loadingMore?: boolean; onLoadMore?(): void };
  /** Feedback about the last action on an item, such as a failed test. Leave it out while there is none: the page scrolls to it when it appears. */
  notice?: React.ReactNode;
}

const placeholderRows = 5;
const capitalize = (text: string) => text.charAt(0).toUpperCase() + text.slice(1);

/**
 * A page that lists one kind of resource. The caller supplies data and actions; the page owns the layout, the
 * loading, empty, no-match and error states, and the phone layout.
 */
export function StudioCollectionPage<T>({
  title, description, resource, items, getKey, columns, loading, error, onRefresh, create, search, filters = [], views, onOpen, rowActions, empty, truncated, paging, notice
}: StudioCollectionPageProps<T>) {
  const titleId = useId();
  const { singular, plural } = resource;
  const createButton = create ? <StudioButton variant="primary" onClick={create.onCreate} disabled={create.disabled}>
    <Plus size={16} aria-hidden="true" />New {singular}
  </StudioButton> : null;
  const { retryRef, resultsRef, keepFocus } = useFocusAfterLoad(loading || paging?.loadingMore === true, items.length);
  const searchRef = useRef<HTMLInputElement>(null);
  const noticeRef = useRef<HTMLDivElement>(null);
  const hasNotice = Boolean(notice);
  // The action can come from a row far below the notice.
  useEffect(() => { if (hasNotice) noticeRef.current?.scrollIntoView?.({ block: "nearest" }); }, [hasNotice]);
  useImperativeHandle(search?.inputRef, () => searchRef.current!);
  const retryButton = <StudioButton ref={retryRef} onClick={() => { keepFocus(); void onRefresh(); }} disabled={loading}><RefreshCw size={16} aria-hidden="true" />Try again</StudioButton>;
  const failure = `${capitalize(plural)} could not be loaded`;
  const hasItems = items.length > 0;
  const count = (value: number) => `${value.toLocaleString()} ${value === 1 ? singular : plural}`;
  const filtered = filters.some(filter => filter.value);
  const clear = () => {
    (searchRef.current ?? resultsRef.current)?.focus();
    search?.onChange("");
    for (const filter of filters) filter.onChange("");
  };
  const summary = truncated ? `First ${items.length} ${plural}.${search ? " Search to find others." : ""}`
    : paging?.onLoadMore ? paging.totalCount === undefined ? `${count(items.length)} loaded` : `${items.length.toLocaleString()} of ${count(paging.totalCount)}`
    : count(items.length);

  return <StudioPage aria-labelledby={titleId}>
    <StudioPageHeader title={title} titleId={titleId} headingLevel={2} description={description} actions={createButton}
      refresh={{ id: title, label: `Refresh ${plural}`, onRefresh, refreshing: loading, autoRefresh: true }} />
    {views ? <div className="studio-collection-views">
      <PeerViewSwitch ariaLabel={`${capitalize(plural)} views`} value={views.value} onChange={views.onChange} views={views.options} />
    </div> : null}
    {search || filters.length > 0 ? <StudioCollectionToolbar role="search" aria-label={capitalize(plural)}>
      {search ? <StudioSearchInput ref={searchRef} aria-label={`Search ${plural}`} placeholder={`Search ${plural}`}
        value={search.value} onChange={event => search.onChange(event.currentTarget.value)} /> : null}
      {filters.map(filter => <StudioField key={filter.label} label={filter.label}>
        <select value={filter.value} onChange={event => filter.onChange(event.currentTarget.value)}>
          <option value="">All</option>
          {filter.options.map(option => <option key={option.value} value={option.value}>{option.label}</option>)}
        </select>
      </StudioField>)}
    </StudioCollectionToolbar> : null}
    {notice ? <div ref={noticeRef}>{notice}</div> : null}
    {error && hasItems ? <StudioAlert tone="danger"><div className="studio-collection-failure"><span>{failure}. {error}</span>{retryButton}</div></StudioAlert> : null}
    <div ref={resultsRef} role="group" aria-labelledby={titleId} tabIndex={-1}>
      {hasItems || loading ? <CollectionTable {...{ title, items, getKey, columns, onOpen, rowActions }} loadingLabel={`Loading ${plural}`} />
        : error ? <StudioTableContainer>
            <StudioResultState headingLevel={3} tone="danger" icon={<CircleX size={20} />} title={failure} description={error} actions={retryButton} />
          </StudioTableContainer>
        : filtered || search?.value.trim() ? <StudioCollectionEmptyState headingLevel={3} icon={<Search size={20} />} title={`No ${plural} match your ${filtered ? "filters" : "search"}`}
            description={filtered ? "Change or clear the filters." : "Try a different name."}
            actions={<StudioButton onClick={clear}>{filtered ? "Clear filters" : "Clear search"}</StudioButton>} />
        : views && views.value !== views.options[0].id ? <StudioCollectionEmptyState headingLevel={3} icon={empty.icon} title={`No ${plural} in this view`} description="Choose another view to see the rest." />
        : <StudioCollectionEmptyState headingLevel={3} icon={empty.icon} title={`No ${plural} yet`} description={empty.description} actions={createButton} />}
    </div>
    {hasItems ? <StudioCollectionFooter summary={<span role="status">{summary}</span>}
      loadMore={paging?.onLoadMore ? { hasMore: !loading, busy: paging.loadingMore, onLoadMore: () => { keepFocus(items.length); paging.onLoadMore?.(); } } : undefined} /> : null}
  </StudioPage>;
}

/** "Try again" and "Load more" can disappear once their load ends. Focus then goes to the first new row if rows take focus, the next retry, the button that is still there or the results. */
function useFocusAfterLoad(busy: boolean, itemCount: number) {
  const retryRef = useRef<HTMLButtonElement>(null);
  const resultsRef = useRef<HTMLDivElement>(null);
  const requested = useRef<{ row: number; button: HTMLElement | null } | null>(null);
  useEffect(() => {
    if (busy || !requested.current) return;
    const { row, button } = requested.current;
    requested.current = null;
    // The user moved on. A quick load can end before the browser takes the focus from its disabled button.
    if (!([null, document.body, button] as (Element | null)[]).includes(document.activeElement)) return;
    const added = row > 0 ? resultsRef.current?.querySelector<HTMLElement>(`tbody tr[tabindex]:nth-child(${row + 1})`) : null;
    (added ?? retryRef.current ?? (button?.isConnected ? button : resultsRef.current))?.focus();
    // A page that already has the next items adds them without becoming busy.
  }, [busy, itemCount]);
  return { retryRef, resultsRef, keepFocus: (row = 0) => { requested.current = { row, button: document.activeElement as HTMLElement | null }; } };
}

/** Without items, the table shows placeholder rows. Roles are explicit because the phone layout replaces the table display. */
function CollectionTable<T>({ title, items, getKey, columns, onOpen, rowActions, loadingLabel }:
  Pick<StudioCollectionPageProps<T>, "title" | "items" | "getKey" | "columns" | "onOpen" | "rowActions"> & { loadingLabel: string }) {
  const cells = (render: (column: StudioCollectionPageColumn<T>) => React.ReactNode) => columns.map(column =>
    <td key={column.id} role="cell" data-kind={column.kind} data-priority={column.priority}>{render(column)}</td>);
  // Rows that open take the focus and scroll into view. Other tables need a stop of their own to scroll by keyboard.
  const scrollStop = onOpen ? {} : { role: "region", "aria-label": `${title} table`, tabIndex: 0 };
  return <StudioTableContainer className="studio-collection-results" {...scrollStop}>
    {items.length === 0 ? <span className="studio-collection-loading" role="status">{loadingLabel}</span> : null}
    <table className="studio-table" role="table" aria-label={title}>
      <thead role="rowgroup"><tr role="row">{columns.map(column =>
        <th key={column.id} role="columnheader" scope="col" data-kind={column.kind} data-priority={column.priority}>{column.header}</th>)}
        {rowActions ? <th role="columnheader" scope="col" data-kind="actions">Actions</th> : null}</tr></thead>
      <tbody role="rowgroup">
        {items.length === 0
          ? Array.from({ length: placeholderRows }, (_, index) => <tr key={index} aria-hidden="true">{cells(() => <span className="studio-skeleton" />)}</tr>)
          : items.map(item => <tr key={getKey(item)} role="row" {...studioRowInteraction<HTMLTableRowElement>(onOpen && (() => onOpen(item)))}>
              {cells(column => column.render(item))}
              {rowActions ? <td role="cell" data-kind="actions"><OverflowMenu ariaLabel={`Actions for ${rowActions.getLabel(item)}`} items={rowActions.getItems(item)} /></td> : null}
            </tr>)}
      </tbody>
    </table>
  </StudioTableContainer>;
}
