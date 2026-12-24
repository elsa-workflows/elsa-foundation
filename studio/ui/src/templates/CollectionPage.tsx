import React, { useEffect, useId, useImperativeHandle, useRef } from "react";
import { CircleX, Plus, RefreshCw, Search } from "lucide-react";
import { studioRowInteraction } from "../data-grid/rowInteraction";
import { StudioAlert } from "../feedback/FeedbackStates";
import { StudioButton } from "../forms/Button";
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
  onOpen?(item: T): void;
  empty: { icon: React.ReactNode; description: string };
  /** The server returned only the first items, so the count is not the total. */
  truncated?: boolean;
  /** Feedback about the last action on an item, such as a failed test. */
  notice?: React.ReactNode;
}

const placeholderRows = 5;
const capitalize = (text: string) => text.charAt(0).toUpperCase() + text.slice(1);

/**
 * A page that lists one kind of resource. The caller supplies data and actions; the page owns the layout, the
 * loading, empty, no-match and error states, and the phone layout.
 */
export function StudioCollectionPage<T>({
  title, description, resource, items, getKey, columns, loading, error, onRefresh, create, search, onOpen, empty, truncated, notice
}: StudioCollectionPageProps<T>) {
  const titleId = useId();
  const { singular, plural } = resource;
  const createButton = create ? <StudioButton variant="primary" onClick={create.onCreate} disabled={create.disabled}>
    <Plus size={16} aria-hidden="true" />New {singular}
  </StudioButton> : null;
  const { retryRef, resultsRef, keepFocus } = useFocusAfterLoad(loading);
  const searchRef = useRef<HTMLInputElement>(null);
  useImperativeHandle(search?.inputRef, () => searchRef.current!);
  const retryButton = <StudioButton ref={retryRef} onClick={() => { keepFocus(); void onRefresh(); }} disabled={loading}><RefreshCw size={16} aria-hidden="true" />Try again</StudioButton>;
  const failure = `${capitalize(plural)} could not be loaded`;
  const hasItems = items.length > 0;

  return <StudioPage aria-labelledby={titleId}>
    <StudioPageHeader title={title} titleId={titleId} headingLevel={2} description={description} actions={createButton}
      refresh={{ id: title, label: `Refresh ${plural}`, onRefresh, refreshing: loading, autoRefresh: true }} />
    {search ? <StudioCollectionToolbar role="search" aria-label={capitalize(plural)}>
      <StudioSearchInput ref={searchRef} aria-label={`Search ${plural}`} placeholder={`Search ${plural}`}
        value={search.value} onChange={event => search.onChange(event.currentTarget.value)} />
    </StudioCollectionToolbar> : null}
    {notice}
    {error && hasItems ? <StudioAlert tone="danger"><div className="studio-collection-failure"><span>{failure}. {error}</span>{retryButton}</div></StudioAlert> : null}
    <div ref={resultsRef} role="group" aria-labelledby={titleId} tabIndex={-1}>
      {hasItems || loading ? <CollectionTable {...{ title, items, getKey, columns, onOpen }} loadingLabel={`Loading ${plural}`} />
        : error ? <StudioTableContainer>
            <StudioResultState headingLevel={3} tone="danger" icon={<CircleX size={20} />} title={failure} description={error} actions={retryButton} />
          </StudioTableContainer>
        : search?.value ? <StudioCollectionEmptyState headingLevel={3} icon={<Search size={20} />} title={`No ${plural} match your search`}
            description="Try a different name." actions={<StudioButton onClick={() => { searchRef.current?.focus(); search.onChange(""); }}>Clear search</StudioButton>} />
        : <StudioCollectionEmptyState headingLevel={3} icon={empty.icon} title={`No ${plural} yet`} description={empty.description} actions={createButton} />}
    </div>
    {hasItems ? <StudioCollectionFooter summary={truncated
      ? `First ${items.length} ${plural}.${search ? " Search to find others." : ""}`
      : `${items.length} ${items.length === 1 ? singular : plural}`} /> : null}
  </StudioPage>;
}

/** "Try again" disappears once its load ends. Focus then goes to the next retry, or to the results. */
function useFocusAfterLoad(busy: boolean) {
  const retryRef = useRef<HTMLButtonElement>(null);
  const resultsRef = useRef<HTMLDivElement>(null);
  const requested = useRef(false);
  useEffect(() => {
    if (busy || !requested.current) return;
    requested.current = false;
    if (!document.activeElement || document.activeElement === document.body) (retryRef.current ?? resultsRef.current)?.focus();
  }, [busy]);
  return { retryRef, resultsRef, keepFocus: () => { requested.current = true; } };
}

/** Without items, the table shows placeholder rows. Roles are explicit because the phone layout replaces the table display. */
function CollectionTable<T>({ title, items, getKey, columns, onOpen, loadingLabel }:
  Pick<StudioCollectionPageProps<T>, "title" | "items" | "getKey" | "columns" | "onOpen"> & { loadingLabel: string }) {
  const cells = (render: (column: StudioCollectionPageColumn<T>) => React.ReactNode) => columns.map(column =>
    <td key={column.id} role="cell" data-kind={column.kind} data-priority={column.priority}>{render(column)}</td>);
  // Rows that open take the focus and scroll into view. Other tables need a stop of their own to scroll by keyboard.
  const scrollStop = onOpen ? {} : { role: "region", "aria-label": `${title} table`, tabIndex: 0 };
  return <StudioTableContainer className="studio-collection-results" {...scrollStop}>
    {items.length === 0 ? <span className="studio-collection-loading" role="status">{loadingLabel}</span> : null}
    <table className="studio-table" role="table" aria-label={title}>
      <thead role="rowgroup"><tr role="row">{columns.map(column =>
        <th key={column.id} role="columnheader" scope="col" data-kind={column.kind} data-priority={column.priority}>{column.header}</th>)}</tr></thead>
      <tbody role="rowgroup">
        {items.length === 0
          ? Array.from({ length: placeholderRows }, (_, index) => <tr key={index} aria-hidden="true">{cells(() => <span className="studio-skeleton" />)}</tr>)
          : items.map(item => <tr key={getKey(item)} role="row" {...studioRowInteraction<HTMLTableRowElement>(onOpen && (() => onOpen(item)))}>
              {cells(column => column.render(item))}
            </tr>)}
      </tbody>
    </table>
  </StudioTableContainer>;
}
